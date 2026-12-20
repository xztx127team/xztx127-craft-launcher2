using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using XCL2.App.Models;

namespace XCL2.App.Services.Plugins;

public sealed partial class PluginManager
{
    private sealed class ProcessRuntime
    {
        internal Process? Process;
        internal PluginSandboxProcess? Sandbox;
        internal PluginSandboxWorkspace? Workspace;
        internal bool Stopped;
    }
    private readonly Dictionary<string, ProcessRuntime> _processRuntimes = new(StringComparer.OrdinalIgnoreCase);

    private string PersistentPluginData(string identity)
    {
        var root = Path.Combine(_pluginsRoot, "sandbox");
        var key = PluginSandboxNative.ProfileName(root, identity)["XCL2.Plugin.".Length..];
        var path = Path.Combine(root, "state", key, "data");
        PluginSandboxWorkspace.RequireNoLinks(path);
        if (!Directory.Exists(path))
        {
            var previous = Path.Combine(_dataDir, SafeFileName(identity));
            var stage = Path.Combine(Path.GetDirectoryName(path)!, "data-migration-" + Guid.NewGuid().ToString("N"));
            try
            {
                if (Directory.Exists(previous)) CopyDirectory(previous, stage);
                else Directory.CreateDirectory(stage);
                Directory.Move(stage, path);
            }
            finally { TryDelete(stage); }
        }
        return path;
    }

    private void MigrateBrokerData(string dataDirectory, string brokerDirectory)
    {
        var marker = Path.Combine(brokerDirectory, "storage-v1");
        if (File.Exists(marker)) return;
        // The old plugin has stopped and the replacement has not started. Freeze
        // its existing tasks, backups and projects into host-owned storage once.
        foreach (var name in new[] { ".xcl2", "projects" })
        {
            var source = Path.Combine(dataDirectory, name);
            var target = Path.Combine(brokerDirectory, name);
            if (!Directory.Exists(source) || Directory.Exists(target)) continue;
            var stage = Path.Combine(brokerDirectory, "migration-" + Guid.NewGuid().ToString("N"));
            try { CopyDirectory(source, stage); Directory.Move(stage, target); }
            finally { TryDelete(stage); }
        }
        // Re-apply protection to migrated children, without granting the package SID.
        PluginSandboxWorkspace.PrepareBrokerDirectory(brokerDirectory);
        File.WriteAllText(marker, "1");
    }

    private static string TrustedLauncherExecutable()
    {
        var path = Environment.ProcessPath;
        if (path == null || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new InvalidOperationException("插件工作进程需要完整的启动器 EXE 发布目录。");
        return path;
    }

    private LoadedPluginInfo LoadIsolated(string path, PluginState saved, PluginMetadata? metadata)
    {
        var mode = PluginExecutionMode.Sandbox;
        PluginAuthorizationSnapshot? snapshot = null;
        PluginContext? context = null;
        PluginPipeSession? session = null;
        ProcessRuntime? runtime = null;
        string? reservedIdentity = null;
        var executablePlugin = Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase);
        try
        {
            snapshot = InspectAuthorization(path, saved);
            metadata = snapshot.Metadata; mode = snapshot.ExecutionMode;
            PluginExecutionPolicy.DemandSupportedMode(mode);
            if (!saved.Enabled || (StartPolicy == PluginLaunchMode.OnceOnImport && saved.StartedOnce))
                return new LoadedPluginInfo { FilePath = path, Metadata = metadata, Enabled = saved.Enabled,
                    IsExecutable = executablePlugin, StartedOnce = saved.StartedOnce, ExecutionMode = mode,
                    GrantedPermissions = snapshot.Review.Retained, AuthorizationFingerprint = snapshot.Fingerprint,
                    RuntimeStatus = saved.Enabled ? "本次导入已运行" : "已禁用" };
            if (snapshot.NeedsReview) throw new InvalidOperationException("插件内容或权限已改变，请先审核权限与运行方式。");
            if (_host == null) throw new InvalidOperationException("插件宿主尚未就绪。");
            var parent = Path.GetDirectoryName(path)!;
            var looseEntry = parent.Equals(_installedDir, StringComparison.OrdinalIgnoreCase) ? path : null;
            reservedIdentity = SafeFileName(metadata.InstanceId);
            if (!_activePluginIds.Add(reservedIdentity))
            { reservedIdentity = null; throw new InvalidOperationException("已有相同运行身份的插件，请停止旧实例。"); }

            var data = PersistentPluginData(metadata.InstanceId);
            runtime = new ProcessRuntime();
            // Track ownership before starting anything, including cleanup failures.
            _processRuntimes.Add(path, runtime);
            string payload, program;
            var arguments = executablePlugin ? Array.Empty<string>() : new[] { PluginWorker.Argument };
            var trusted = executablePlugin ? null : TrustedLauncherExecutable();
            var deviceMode = mode == PluginExecutionMode.DeviceUserProcess;
            runtime.Workspace = PluginSandboxWorkspace.Prepare(Path.Combine(_pluginsRoot, "sandbox"), metadata.InstanceId,
                parent, trusted == null ? null : Path.GetDirectoryName(trusted), deviceMode, looseEntry);
            payload = Path.Combine(runtime.Workspace.PayloadDirectory, Path.GetFileName(path));
            program = executablePlugin ? payload : Path.Combine(runtime.Workspace.HostDirectory!, Path.GetFileName(trusted!));
            data = runtime.Workspace.DataDirectory;
            if (PluginAuthorizationPolicy.ComputePayloadFingerprint(payload) != snapshot.PayloadFingerprint)
                throw new InvalidOperationException("复制期间插件文件发生变化，未执行插件，请重新审核。");
            context = new PluginContext(metadata.InstanceId,
                new PluginConfigService(Path.Combine(_configDir, reservedIdentity + ".json")), data,
                line => _logSink("[Plugin:" + metadata.InstanceId + "] " + line));
            var brokerDirectory = Path.Combine(_pluginsRoot, "broker", PluginSandboxNative.ProfileName(
                Path.Combine(_pluginsRoot, "sandbox"), metadata.InstanceId)["XCL2.Plugin.".Length..]);
            PluginSandboxWorkspace.PrepareBrokerDirectory(brokerDirectory);
            MigrateBrokerData(data, brokerDirectory);
            context.BindBrokerDirectory(brokerDirectory);
            context.ExecutionMode = mode;
            context.BindMetadata(metadata, snapshot.Review.Retained.Where(p => PluginExecutionPolicy.IsPermissionAvailable(p, mode)));
            context.BindHost(_host);
            context.AuthorizationChanged += NotifyChanged;
            session = new PluginPipeSession(context,
                () => ProcessDisconnected(path, session!), deviceMode ? null : runtime.Workspace?.AppContainerSid, worker: !executablePlugin,
                initialized: error => ProcessInitialized(path, session!, error));
            _exeSessions.Add(path, session);
            var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["XCL2_PLUGIN_PIPE"] = session.PipeName,
                ["XCL2_PLUGIN_SESSION_TOKEN"] = session.SessionToken,
                ["XCL2_PLUGIN_PROTOCOL_VERSION"] = "1",
                ["XCL2_PLUGIN_PARENT_PID"] = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["XCL2_PLUGIN_ENTRY"] = payload,
                ["XCL2_PLUGIN_METADATA"] = JsonSerializer.Serialize(metadata, PluginPipeSession.Json),
                ["XCL2_PLUGIN_EXECUTION_MODE"] = mode.ToString()
            };
            runtime.Sandbox = PluginSandboxNative.Start(runtime.Workspace!, program, arguments, environment, deviceMode);
            runtime.Process = runtime.Sandbox.Process;
            session.SetProcess(runtime.Process.Id);
            _logSink($"[启动] {metadata.InstanceId} · {mode} · PID {runtime.Process.Id}");
            return new LoadedPluginInfo { FilePath = path, Metadata = metadata, Enabled = saved.Enabled,
                IsExecutable = executablePlugin, RunningProcess = runtime.Process, Context = context,
                ExecutionMode = mode, RuntimeStatus = "正在初始化", StartedOnce = false,
                GrantedPermissions = snapshot.Review.Retained, AuthorizationFingerprint = snapshot.Fingerprint };
        }
        catch (Exception error)
        {
            _exeSessions.Remove(path); session?.Dispose();
            string? cleanupError = null;
            try { StopProcessRuntime(path); ReleaseProcessRuntime(path); }
            catch (Exception cleanup) { cleanupError = "\n进程尚未确认停止，禁止替换插件：" + cleanup.Message; }
            if (context != null) { context.AuthorizationChanged -= NotifyChanged; try { context.Dispose(); } catch { } }
            if (reservedIdentity != null && cleanupError == null) _activePluginIds.Remove(reservedIdentity);
            return new LoadedPluginInfo { FilePath = path, Metadata = metadata, Enabled = saved.Enabled,
                IsExecutable = executablePlugin, ExecutionMode = mode, RuntimeStatus = "启动失败",
                RunningProcess = cleanupError == null ? null : runtime?.Process,
                GrantedPermissions = snapshot?.Review.Retained ?? ImmutableArray<string>.Empty,
                AuthorizationFingerprint = snapshot?.Fingerprint, LoadError = error.Message + cleanupError };
        }
    }

    private void StopProcessRuntime(string path)
    {
        if (!_processRuntimes.TryGetValue(path, out var runtime) || runtime.Stopped) return;
        var stopped = runtime.Sandbox != null ? runtime.Sandbox.Stop(TimeSpan.FromSeconds(5)) : runtime.Process == null;
        if (!stopped) throw new IOException("未能确认插件进程树已退出，请关闭插件进程后重试。");
        runtime.Stopped = true;
    }

    private void ReleaseProcessRuntime(string path)
    {
        if (!_processRuntimes.TryGetValue(path, out var runtime)) return;
        StopProcessRuntime(path);
        _processRuntimes.Remove(path);
        runtime.Sandbox?.Dispose();
        runtime.Process?.Dispose();
        runtime.Workspace?.Dispose();
    }

    private void PostProcessEvent(Action callback)
    {
        if (_host == null || _host.Owner.Dispatcher.HasShutdownStarted) return;
        _ = _host.Owner.Dispatcher.BeginInvoke(new Action(() =>
        {
            try { callback(); }
            catch (Exception error) { _logSink("[PluginManager] 处理插件进程状态失败：" + error.Message); }
        }));
    }

    private void ProcessInitialized(string path, PluginPipeSession session, string? error) => PostProcessEvent(() =>
    {
        if (!_exeSessions.TryGetValue(path, out var current) || !ReferenceEquals(session, current)) return;
        var info = Plugins.FirstOrDefault(p => p.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (info == null) return;
        if (error != null) { FinishFailedProcess(path, info, error); return; }
        if (session.IsDisposed) return;
        try
        {
            var state = LoadState();
            if (!state.TryGetValue(StateKey(path), out var saved) || saved.PermissionFingerprint != info.AuthorizationFingerprint)
                throw new InvalidOperationException("初始化期间授权状态发生变化，请重新审核。");
            saved.StartedOnce = true; WriteState(state);
            info.RuntimeStatus = "运行中"; info.StartedOnce = true;
        }
        catch (Exception stateError) { FinishFailedProcess(path, info, "无法保存插件初始化状态：" + stateError.Message); return; }
        NotifyChanged();
        ResumeWaitingDependencies();
    });

    private void ProcessDisconnected(string path, PluginPipeSession session) => PostProcessEvent(() =>
    {
        if (!_exeSessions.TryGetValue(path, out var current) || !ReferenceEquals(session, current)) return;
        var info = Plugins.FirstOrDefault(p => p.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (info != null) FinishFailedProcess(path, info, "插件通信断开或进程已退出，请重新加载插件。");
    });

    private void FinishFailedProcess(string path, LoadedPluginInfo old, string message)
    {
        try { StopOne(path); }
        catch (Exception error) { old.LoadError = message + "\n" + error.Message; old.RuntimeStatus = "停止失败"; NotifyChanged(); return; }
        Plugins = Plugins.Append(new LoadedPluginInfo { FilePath = path, IsExecutable = old.IsExecutable,
            Enabled = old.Enabled, Metadata = old.Metadata, StartedOnce = old.StartedOnce,
            GrantedPermissions = old.GrantedPermissions, ExecutionMode = old.ExecutionMode,
            AuthorizationFingerprint = old.AuthorizationFingerprint, RuntimeStatus = "已停止", LoadError = message,
            RequiredDependencyPaths = old.RequiredDependencyPaths }).ToArray();
        FailWaitingDependencies(path);
        NotifyChanged();
    }

    private void ResumeWaitingDependencies()
    {
        foreach (var pending in Plugins.Where(p => p.Enabled && p.RuntimeStatus == "等待依赖初始化").ToArray())
        {
            if (!pending.RequiredDependencyPaths.All(path => Plugins.Any(p =>
                p.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase) && p.RuntimeStatus == "运行中" && p.LoadError == null))) continue;
            try { Reload(pending.FilePath); }
            catch (Exception error) { pending.LoadError = error.Message; pending.RuntimeStatus = "启动失败"; NotifyChanged(); }
        }
    }

    private void FailWaitingDependencies(string failed)
    {
        foreach (var pending in Plugins.Where(p => p.RuntimeStatus == "等待依赖初始化" &&
            p.RequiredDependencyPaths.Contains(failed, StringComparer.OrdinalIgnoreCase)).ToArray())
        {
            pending.LoadError = "必需依赖未成功初始化，请先修复依赖再重新加载。";
            pending.RuntimeStatus = "启动失败";
            FailWaitingDependencies(pending.FilePath);
        }
    }
}
