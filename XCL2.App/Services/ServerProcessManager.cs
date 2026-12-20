using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using XCL2.App.Models;

namespace XCL2.App.Services;

public class ServerProcessManager
{
    public ObservableCollection<ServerProcessInfo> Processes { get; } = new();
    public event Action? Changed;
    public Func<IEnumerable<ServerInstance>>? InstanceProvider { get; set; }
    private static readonly object LaunchGate = new();

    /// <summary>
    /// 一键开服：拼装 java 命令行（或直接跑 run.bat/run.sh 脚本）并启动进程。
    /// 同一个实例不允许重复启动——先检查 Processes 里是否已有该实例且仍在运行。
    /// </summary>
    public ServerProcessInfo Start(ServerInstance instance)
    {
        lock (LaunchGate) return StartCore(instance);
    }

    private ServerProcessInfo StartCore(ServerInstance instance)
    {
        if (Processes.Any(p => p.InstanceId == instance.Id && !p.HasExited))
            throw new InvalidOperationException($"服务器「{instance.DisplayName}」已经在运行中，不能重复启动。");

        if (!Directory.Exists(instance.Directory))
            throw new DirectoryNotFoundException($"服务器目录不存在：{instance.Directory}");

        // Imported settings must not redirect a launch outside the selected instance.
        var launchTargetPath = ArchiveImportSafety.Resolve(instance.Directory, instance.LaunchTarget);
        if (!File.Exists(launchTargetPath))
            throw new FileNotFoundException($"找不到启动文件：{launchTargetPath}\n可能核心还没有下载完成，或者文件被移动/删除了。");
        var extraJvmArguments = WindowsArgumentCodec.Split(instance.ExtraJvmArgs ?? "");
        var selectedJava = ConfigService.Active?.ResolveJavaPath(instance.JavaId) ?? instance.JavaPath;
        var javaPath = JavaEnvironmentPaths.ResolveExecutable(selectedJava, preferConsole: true);
        if (javaPath == null && instance.LaunchTargetIsScript)
            javaPath = JavaEnvironmentPaths.FindExecutables(JavaEnvironmentPaths.ReadSearchPath())
                .Select(path => JavaEnvironmentPaths.ResolveExecutable(path, preferConsole: true)).FirstOrDefault(path => path != null);
        if (javaPath != null) javaPath = Path.GetFullPath(javaPath);
        var jvmArguments = new List<string>
        {
            $"-Xms{instance.MinMemoryMb}M", $"-Xmx{instance.MaxMemoryMb}M"
        };
        jvmArguments.AddRange(extraJvmArguments);
        MemoryLaunchPreviewPolicy.ValidateJavaHeap(jvmArguments, JavaService.TryGetJavaBitness(javaPath));

        ProcessStartInfo psi;
        if (instance.LaunchTargetIsScript)
        {
            // Forge/NeoForge 生成的 run.bat/run.sh：脚本内部已经包含了正确的 JVM 参数（含内存设置的
            // user_jvm_args.txt 机制），直接执行脚本，不再额外拼 -Xmx 等参数，避免和脚本内部设置冲突。
            // Batch files need CMD when using redirected streams. Keep the selected
            // path in an environment value, never inside interpreted command text.
            psi = WindowsCommandLaunch.BatchFile(launchTargetPath, instance.Directory);
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.RedirectStandardInput = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            psi.StandardInputEncoding = Encoding.UTF8;

            // 标准 Forge/NeoForge 脚本调用 PATH 中的 java。确保实际执行的 Java 与
            // 界面选择、架构和内存检查使用的是同一安装，避免启动时换成系统的另一版本。
            if (javaPath != null)
            {
                var javaBin = Path.GetDirectoryName(javaPath)!;
                psi.Environment["PATH"] = javaBin + ";" + (psi.Environment.TryGetValue("PATH", out var pathValue) ? pathValue : "");
                psi.Environment["JAVA_HOME"] = string.Equals(Path.GetFileName(javaBin), "bin", StringComparison.OrdinalIgnoreCase)
                    ? Path.GetDirectoryName(javaBin)! : javaBin;
            }
            // 仅更新实际引用了参数文件的脚本。任意导入脚本不一定使用该文件。
            if (File.ReadAllText(launchTargetPath).Contains("user_jvm_args.txt", StringComparison.OrdinalIgnoreCase))
                WriteUserJvmArgsFile(instance, jvmArguments);
        }
        else
        {
            // 注意：instance.JavaId(Java 列表选择) 在"编辑服务器 Java"保存时已经同步写回了
            // instance.JavaPath(见 ServerManagerPage.SaveServerJava_Click)，这里只需要用
            // JavaPath 就是当时选中列表条目的实际路径，不需要在这里再解析一次 JavaId。
            if (javaPath == null)
                throw new FileNotFoundException("没有配置有效的 Java 路径，无法启动服务端。请先在创建/编辑服务器时指定 Java。");
            javaPath = Path.GetFullPath(javaPath);

            psi = new ProcessStartInfo
            {
                FileName = javaPath,
                WorkingDirectory = instance.Directory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                StandardInputEncoding = Encoding.UTF8
            };

            foreach (var arg in jvmArguments) psi.ArgumentList.Add(arg);

            psi.ArgumentList.Add("-jar");
            psi.ArgumentList.Add(launchTargetPath);
            psi.ArgumentList.Add("nogui"); // 控制台面板本身就是图形界面的替代，不需要服务端再弹一层自己的伪GUI
        }

        // 首次开服时如果 eula.txt 不存在或未同意，Mojang 服务端会直接打印提示后退出。
        // 提前处理好，避免用户第一次点"一键开服"就迷惑于"为什么点了立刻自己退出了"。
        EnsureEulaAccepted(instance.Directory);

        var previousPort = ServerPortService.ReadPort(instance);
        var assignment = ServerPortService.PrepareForStart(instance,
            InstanceProvider?.Invoke() ?? new[] { instance }, Processes);
        if (previousPort != assignment.GamePort)
            LauncherLogService.AppendLine($"[服务器] 「{instance.DisplayName}」端口 {previousPort} 已占用或被其他服务器配置，改用 {assignment.GamePort}。");

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        try
        {
            if (!process.Start()) throw new InvalidOperationException("服务器进程未能创建。");
        }
        catch { process.Dispose(); throw; }

        // Each run owns its handle. A late exit from the previous run must never
        // remove/release the replacement run's CPU job through an instance-ID map.
        var jobHandle = IntPtr.Zero;
        if (instance.CpuLimitPercent is { } cpuPercent)
        {
            jobHandle = JobObjectCpuLimiter.TryLimitCpu(process, cpuPercent);
            if (jobHandle == IntPtr.Zero) LauncherLogService.AppendLine(WindowsCompatibilityService.Current.SupportsCpuRateControl
                ? "[服务器] CPU 使用率限制未生效，服务器继续运行；请检查进程权限或系统作业限制。"
                : "[服务器] 当前 Windows 不支持 CPU 使用率硬上限（需要 Windows 8 或更新版本）；服务器继续运行。");
        }

        var info = new ServerProcessInfo(process, instance.Id, instance.DisplayName, assignment.GamePort, assignment.Ports);
        var exitReported = 0;
        void OnExited(object? sender, EventArgs args)
        {
            if (Interlocked.Exchange(ref exitReported, 1) != 0) return;
            process.Exited -= OnExited;
            var job = Interlocked.Exchange(ref jobHandle, IntPtr.Zero);
            if (job != IntPtr.Zero) JobObjectCpuLimiter.Release(job);
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.HasShutdownStarted)
                _ = dispatcher.BeginInvoke(new Action(() => Changed?.Invoke()));
        }
        process.Exited += OnExited;

        Processes.Add(info);
        info.BeginReadOutput();
        _ = NativeCrashDiagnosticsService.ObserveServerAsync(info, instance.Directory);
        if (info.HasExited) OnExited(process, EventArgs.Empty);
        Changed?.Invoke();
        return info;
    }

    /// <summary>一键关服：正常方式（发送 stop 命令等待优雅退出），超时后强制结束。</summary>
    public async Task StopAsync(string instanceId, TimeSpan? timeout = null)
    {
        var info = Processes.FirstOrDefault(p => p.InstanceId == instanceId && !p.HasExited);
        if (info == null) return;

        var stoppedGracefully = await info.StopGracefullyAsync(timeout);
        if (!stoppedGracefully)
        {
            // stop 命令超时未响应：可能是服务端卡死或世界过大保存较慢，强制结束作为最后手段。
            // 这里选择强杀而不是无限等待，因为用户点了"关服"就是明确的停止意图，
            // 界面上应该给出确定性的结果，而不是无限期挂起等待一个可能永远不会退出的进程。
            info.ForceKill();
        }
    }

    /// <summary>发送任意控制台命令到指定运行中的服务器（对应"服务端控制台交互"功能）。</summary>
    public Task SendCommandAsync(string instanceId, string command)
    {
        var info = Processes.FirstOrDefault(p => p.InstanceId == instanceId && !p.HasExited);
        if (info == null) throw new InvalidOperationException("该服务器当前没有在运行。");
        return info.SendCommandAsync(command);
    }

    public ServerProcessInfo? GetRunning(string instanceId)
        => Processes.FirstOrDefault(p => p.InstanceId == instanceId && !p.HasExited);

    public bool IsRunning(string instanceId) => GetRunning(instanceId) != null;

    public void PruneExited()
    {
        var dead = Processes.Where(p => p.HasExited).ToList();
        foreach (var d in dead) Processes.Remove(d);
        if (dead.Count > 0) Changed?.Invoke();
    }

    private static void EnsureEulaAccepted(string serverDir)
    {
        var eulaPath = Path.Combine(serverDir, "eula.txt");
        ArchiveImportSafety.CheckLinks(eulaPath);
        var content = File.Exists(eulaPath) ? File.ReadAllText(eulaPath) : "";
        if (content.Contains("eula=true")) return;

        // 静默写入同意——用户点击"一键开服"本身就是明确希望该服务端跑起来的意图表达，
        // 这里不重复弹一次法律条款确认框；如果产品后续需要更严格的合规展示，
        // 应该在"创建服务器"向导的那一步展示一次 EULA 链接并要求勾选，而不是每次开服都问。
        File.WriteAllText(eulaPath, "eula=true\n");
    }

    private static void WriteUserJvmArgsFile(ServerInstance instance, IReadOnlyList<string> arguments)
    {
        var path = Path.Combine(instance.Directory, "user_jvm_args.txt");
        ArchiveImportSafety.CheckLinks(path);
        var sb = new StringBuilder();
        sb.AppendLine("# 由 XCL2 自动写入，内存和附加参数请在服务器设置中修改");
        // Java @参数文件与 Windows 命令行的反斜杠规则不同，逐项转义以保留路径。
        foreach (var argument in arguments)
            sb.AppendLine("\"" + argument.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, sb.ToString(), new UTF8Encoding(false));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
