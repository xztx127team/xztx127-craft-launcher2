using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace XCL2.App.Services.Plugins;

/// <summary>A job-owned plugin process. Closing its job terminates the complete plugin lifetime.</summary>
internal sealed class PluginSandboxProcess : IDisposable
{
    private SafeFileHandle? _job;
    private readonly object _gate = new();
    internal Process Process { get; }
    internal string AppContainerSid { get; }
    internal PluginSandboxProcess(Process process, SafeFileHandle job, string sid)
    { Process = process; _job = job; AppContainerSid = sid; }
    internal bool Stop(TimeSpan timeout)
    {
        lock (_gate)
        {
            if (_job == null || _job.IsClosed)
            { try { return Process.HasExited; } catch { return false; } }
            if (!TerminateJobObject(_job, 0) && !IsEmpty(_job)) return false;
            var limit = timeout > TimeSpan.Zero && timeout <= TimeSpan.FromSeconds(30) ? timeout : TimeSpan.FromSeconds(5);
            var wait = Stopwatch.StartNew();
            while (wait.Elapsed < limit)
            {
                if (IsEmpty(_job)) return true;
                Thread.Sleep(20);
            }
            return IsEmpty(_job);
        }
    }
    public void Dispose()
    {
        // Closing the non-inheritable job handle, even after a launcher crash, prevents
        // plugins surviving revocation or silently escaping into an unmanaged child.
        lock (_gate) Interlocked.Exchange(ref _job, null)?.Dispose();
    }

    private static bool IsEmpty(SafeFileHandle job) => QueryInformationJobObject(job, 1, out var information,
        (uint)Marshal.SizeOf<JobBasicAccounting>(), out _) && information.ActiveProcesses == 0;
    [StructLayout(LayoutKind.Sequential)] private struct JobBasicAccounting
    {
        internal long TotalUserTime, TotalKernelTime, ThisPeriodUserTime, ThisPeriodKernelTime;
        internal uint PageFaultCount, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses;
    }
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool QueryInformationJobObject(SafeFileHandle job, int informationClass, out JobBasicAccounting information, uint bytes, out uint returnedBytes);
}

/// <summary>
/// AppContainer token (restricted mode) + explicit file ACLs + a one-process kill-on-close job.
/// No branch falls back to a normal process when isolation cannot be established.
/// </summary>
internal static class PluginSandboxNative
{
    internal const uint ChildProcessRestricted = 1;
    internal const uint JobLimitFlags = 0x00000008 | 0x00002000; // ACTIVE_PROCESS | KILL_ON_JOB_CLOSE
    private const uint CreateSuspended = 0x00000004, CreateUnicodeEnvironment = 0x00000400,
        ExtendedStartupInfoPresent = 0x00080000, CreateNoWindow = 0x08000000;
    private static readonly nint SecurityCapabilitiesAttribute = (nint)0x00020009;
    private static readonly nint ChildProcessPolicyAttribute = (nint)0x0002000e;

    internal static bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763);

    internal static string ProfileName(string sandboxRoot, string pluginIdentity)
    {
        if (string.IsNullOrWhiteSpace(pluginIdentity) || pluginIdentity.Length > 4096 || pluginIdentity.Any(char.IsControl))
            throw new InvalidDataException("插件沙盒身份无效。");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sandboxRoot));
        if (OperatingSystem.IsWindows()) root = root.ToUpperInvariant();
        return "XCL2.Plugin." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root + "\n" + pluginIdentity)))[..48];
    }

    internal static string EnsureProfile(string profileName)
    {
        RequireSupported();
        nint sid = 0;
        try
        {
            var result = CreateAppContainerProfile(profileName, "XCL2 插件沙盒", "独立插件沙盒；无直接网络能力", 0, 0, out sid);
            if (result == unchecked((int)0x800700b7))
            {
                if (sid != 0) { FreeSid(sid); sid = 0; }
                result = DeriveAppContainerSidFromAppContainerName(profileName, out sid);
            }
            if (result < 0) Marshal.ThrowExceptionForHR(result);
            if (sid == 0) throw new InvalidOperationException("Windows 未返回插件 AppContainer 身份。");
            return SidText(sid);
        }
        finally { if (sid != 0) FreeSid(sid); }
    }

    internal static PluginSandboxProcess Start(PluginSandboxWorkspace workspace, string executable,
        IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string?>? extraEnvironment = null, bool deviceMode = false)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(arguments);
        RequireSupported();
        workspace.EnsureActive();
        if (deviceMode) DemandCurrentUserProcess();
        executable = Path.GetFullPath(executable);
        workspace.RequireReadOnlyExecutable(executable);
        if (!File.Exists(executable) || !executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new FileNotFoundException("沙盒入口必须是隔离副本中的 EXE 程序。", executable);
        var command = BuildCommandLine(executable, arguments);
        var environment = BuildEnvironment(workspace.DataDirectory, workspace.ConfigDirectory, workspace.TempDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.Windows), extraEnvironment);

        nint packageSid = 0, attributes = 0, capabilities = 0, childPolicy = 0, environmentBlock = 0;
        var initialized = false;
        ProcessInformation native = default;
        SafeFileHandle? job = null;
        Process? process = null;
        try
        {
            if (!deviceMode && !ConvertStringSidToSid(workspace.AppContainerSid, out packageSid)) ThrowLast("转换沙盒身份");
            nuint attributeBytes = 0;
            InitializeProcThreadAttributeList(0, deviceMode ? 1u : 2u, 0, ref attributeBytes);
            if (attributeBytes == 0) ThrowLast("计算沙盒启动属性");
            attributes = Marshal.AllocHGlobal(checked((nint)attributeBytes));
            if (!InitializeProcThreadAttributeList(attributes, deviceMode ? 1u : 2u, 0, ref attributeBytes)) ThrowLast("创建沙盒启动属性");
            initialized = true;
            if (!deviceMode)
            {
                var security = new SecurityCapabilities { AppContainerSid = packageSid, Capabilities = 0, CapabilityCount = 0, Reserved = 0 };
                capabilities = Marshal.AllocHGlobal(Marshal.SizeOf<SecurityCapabilities>());
                Marshal.StructureToPtr(security, capabilities, false);
                if (!UpdateProcThreadAttribute(attributes, 0, SecurityCapabilitiesAttribute, capabilities,
                    (nuint)Marshal.SizeOf<SecurityCapabilities>(), 0, 0)) ThrowLast("设置 AppContainer 限制");
            }
            childPolicy = Marshal.AllocHGlobal(sizeof(uint)); Marshal.WriteInt32(childPolicy, (int)ChildProcessRestricted);
            if (!UpdateProcThreadAttribute(attributes, 0, ChildProcessPolicyAttribute, childPolicy, sizeof(uint), 0, 0))
                ThrowLast("设置插件子进程限制");

            job = new SafeFileHandle(CreateJobObject(0, null), true);
            if (job.IsInvalid) ThrowLast("创建插件生命周期 Job");
            var limits = new JobExtendedLimitInformation
            { BasicLimitInformation = new JobBasicLimitInformation { LimitFlags = JobLimitFlags, ActiveProcessLimit = 1 } };
            if (!SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<JobExtendedLimitInformation>()))
                ThrowLast("限制插件生命周期 Job");

            environmentBlock = Marshal.StringToHGlobalUni(environment);
            var startup = new StartupInfoEx { AttributeList = attributes };
            startup.StartupInfo.Size = (uint)Marshal.SizeOf<StartupInfoEx>();
            // No inherited handles, no shell and no inherited environment block.
            if (!CreateProcess(executable, new StringBuilder(command), 0, 0, false,
                CreateSuspended | CreateUnicodeEnvironment | ExtendedStartupInfoPresent | CreateNoWindow,
                environmentBlock, Path.GetDirectoryName(executable)!, ref startup, out native))
                ThrowLast("创建隔离插件进程");
            if (!AssignProcessToJobObject(job, native.Process)) ThrowLast("将插件绑定到受控 Job");
            if (deviceMode) VerifyNonElevatedProcess(native.Process);
            else VerifyAppContainer(native.Process, packageSid);
            process = Process.GetProcessById(checked((int)native.ProcessId));
            // Acquire the managed process handle while the original process is still suspended.
            // This also makes an early process exit unable to accidentally attach to a reused PID.
            _ = process.Handle;
            if (ResumeThread(native.Thread) == uint.MaxValue) ThrowLast("恢复沙盒插件线程");
            var result = new PluginSandboxProcess(process, job, workspace.AppContainerSid);
            process = null; job = null;
            return result;
        }
        catch
        {
            if (native.Process != 0) TerminateProcess(native.Process, 1);
            throw;
        }
        finally
        {
            process?.Dispose(); job?.Dispose();
            if (native.Thread != 0) CloseHandle(native.Thread);
            if (native.Process != 0) CloseHandle(native.Process);
            if (initialized) DeleteProcThreadAttributeList(attributes);
            if (attributes != 0) Marshal.FreeHGlobal(attributes);
            if (capabilities != 0) Marshal.FreeHGlobal(capabilities);
            if (childPolicy != 0) Marshal.FreeHGlobal(childPolicy);
            if (environmentBlock != 0) Marshal.FreeHGlobal(environmentBlock);
            if (packageSid != 0) LocalFree(packageSid);
        }
    }

    internal static string BuildCommandLine(string executable, IReadOnlyList<string> arguments)
    {
        var command = string.Join(" ", new[] { executable }.Concat(arguments).Select(QuoteArgument));
        if (command.Length >= 32767) throw new InvalidDataException("插件启动命令超过 Windows 进程参数长度限制。");
        return command;
    }

    internal static string QuoteArgument(string value)
    {
        if (value == null || value.Any(char.IsControl)) throw new InvalidDataException("插件启动参数包含控制字符。");
        var result = new StringBuilder("\""); var slashes = 0;
        foreach (var c in value)
        {
            if (c == '\\') { slashes++; continue; }
            result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
            result.Append(c); slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    internal static string BuildEnvironment(string dataDirectory, string configDirectory, string tempDirectory,
        string windowsDirectory, IReadOnlyDictionary<string, string?>? extra = null)
    {
        var environment = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["SystemRoot"] = windowsDirectory, ["WINDIR"] = windowsDirectory,
            ["PATH"] = Path.Combine(windowsDirectory, "System32") + ";" + windowsDirectory,
            ["TEMP"] = tempDirectory, ["TMP"] = tempDirectory, ["APPDATA"] = configDirectory,
            ["LOCALAPPDATA"] = dataDirectory, ["USERPROFILE"] = dataDirectory,
            ["DOTNET_EnableDiagnostics"] = "0", ["COMPlus_EnableDiagnostics"] = "0",
            ["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Path.Combine(tempDirectory, ".net"),
            ["DOTNET_MULTILEVEL_LOOKUP"] = "0", ["XCL2_PLUGIN_DATA_DIR"] = dataDirectory,
            ["XCL2_PLUGIN_CONFIG_DIR"] = configDirectory
        };
        if (extra != null)
            foreach (var entry in extra)
            {
                if (!entry.Key.StartsWith("XCL2_PLUGIN_", StringComparison.Ordinal) || entry.Key.Length > 128 ||
                    entry.Key.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_') ||
                    entry.Key.Equals("XCL2_PLUGIN_DATA_DIR", StringComparison.OrdinalIgnoreCase) ||
                    entry.Key.Equals("XCL2_PLUGIN_CONFIG_DIR", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("插件启动环境只接受明确的 XCL2_PLUGIN 通信字段。");
                if (entry.Value != null) environment[entry.Key] = entry.Value;
            }
        foreach (var entry in environment)
            if (entry.Value.Any(char.IsControl)) throw new InvalidDataException("插件环境变量包含控制字符。");
        var block = string.Join('\0', environment.Select(entry => entry.Key + "=" + entry.Value)) + "\0\0";
        if (block.Length > 32767) throw new InvalidDataException("插件环境变量超过大小限制。");
        return block;
    }

    internal static void DemandCurrentUserProcess() => VerifyNonElevatedProcess(GetCurrentProcess());

    private static void VerifyNonElevatedProcess(nint process)
    {
        // Check the actual process token, not the account's Administrators membership
        // or a thread impersonation token. A filtered standard-user token is valid.
        if (!OpenProcessToken(process, 0x0008, out var token)) ThrowLast("读取插件进程权限");
        try
        {
            var elevation = Marshal.AllocHGlobal(sizeof(int));
            try
            {
                if (!GetTokenInformation(token, 20, elevation, sizeof(int), out _)) ThrowLast("确认插件进程权限");
                if (Marshal.ReadInt32(elevation) != 0)
                    throw new InvalidOperationException("请以非管理员身份运行启动器后再使用设备运行模式。");
            }
            finally { Marshal.FreeHGlobal(elevation); }
        }
        finally { CloseHandle(token); }
    }

    internal static void DemandCurrentSandbox()
    {
        RequireSupported();
        if (!OpenProcessToken(GetCurrentProcess(), 0x0008, out var token)) ThrowLast("读取当前插件令牌");
        try
        {
            var flag = Marshal.AllocHGlobal(sizeof(int));
            try
            {
                if (!GetTokenInformation(token, 29, flag, sizeof(int), out _) || Marshal.ReadInt32(flag) != 1)
                    throw new InvalidOperationException("插件工作进程只能在 Windows AppContainer 中启动。");
            }
            finally { Marshal.FreeHGlobal(flag); }
        }
        finally { CloseHandle(token); }
    }

    private static void VerifyAppContainer(nint process, nint expectedSid)
    {
        if (!OpenProcessToken(process, 0x0008, out var token)) ThrowLast("读取插件进程令牌");
        try
        {
            var flag = Marshal.AllocHGlobal(sizeof(int));
            try
            {
                if (!GetTokenInformation(token, 29, flag, sizeof(int), out _) || Marshal.ReadInt32(flag) != 1)
                    throw new InvalidOperationException("Windows 没有为插件建立 AppContainer；已终止本次启动。");
            }
            finally { Marshal.FreeHGlobal(flag); }
            GetTokenInformation(token, 31, 0, 0, out var bytes);
            if (bytes < nint.Size) ThrowLast("计算插件容器身份长度");
            var info = Marshal.AllocHGlobal(checked((int)bytes));
            try
            {
                if (!GetTokenInformation(token, 31, info, bytes, out _) || !EqualSid(Marshal.ReadIntPtr(info), expectedSid))
                    throw new InvalidOperationException("插件进程的 AppContainer 身份不匹配；已终止本次启动。");
            }
            finally { Marshal.FreeHGlobal(info); }
        }
        finally { CloseHandle(token); }
    }

    private static void RequireSupported()
    {
        if (!IsSupported) throw new PlatformNotSupportedException("插件沙盒要求 Windows 10 1809 或更高版本；不会改为直接运行插件。");
    }
    private static void ThrowLast(string operation) => throw new Win32Exception(Marshal.GetLastWin32Error(), operation + "失败；未降级为普通进程。");
    private static string SidText(nint sid)
    {
        if (!ConvertSidToStringSid(sid, out var text)) ThrowLast("读取 AppContainer 身份");
        try { return Marshal.PtrToStringUni(text) ?? throw new InvalidOperationException("AppContainer 身份为空。"); }
        finally { LocalFree(text); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct SecurityCapabilities
    { internal nint AppContainerSid, Capabilities; internal uint CapabilityCount, Reserved; }
    [StructLayout(LayoutKind.Sequential)] private struct StartupInfo
    {
        internal uint Size; internal nint Reserved, Desktop, Title;
        internal uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        internal ushort ShowWindow, Reserved2; internal nint ReservedPointer, StandardInput, StandardOutput, StandardError;
    }
    [StructLayout(LayoutKind.Sequential)] private struct StartupInfoEx { internal StartupInfo StartupInfo; internal nint AttributeList; }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInformation { internal nint Process, Thread; internal uint ProcessId, ThreadId; }
    [StructLayout(LayoutKind.Sequential)] private struct JobBasicLimitInformation
    {
        internal long PerProcessUserTimeLimit, PerJobUserTimeLimit; internal uint LimitFlags;
        internal nuint MinimumWorkingSetSize, MaximumWorkingSetSize; internal uint ActiveProcessLimit;
        internal nuint Affinity; internal uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters
    { internal ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount; }
    [StructLayout(LayoutKind.Sequential)] private struct JobExtendedLimitInformation
    {
        internal JobBasicLimitInformation BasicLimitInformation; internal IoCounters IoInfo;
        internal nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("userenv.dll", CharSet = CharSet.Unicode)] private static extern int CreateAppContainerProfile(string name, string display, string description, nint capabilities, uint count, out nint sid);
    [DllImport("userenv.dll", CharSet = CharSet.Unicode)] private static extern int DeriveAppContainerSidFromAppContainerName(string name, out nint sid);
    [DllImport("advapi32.dll")] private static extern nint FreeSid(nint sid);
    [DllImport("advapi32.dll", EntryPoint = "ConvertSidToStringSidW", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ConvertSidToStringSid(nint sid, out nint text);
    [DllImport("advapi32.dll", EntryPoint = "ConvertStringSidToSidW", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ConvertStringSidToSid(string text, out nint sid);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);
    [DllImport("kernel32.dll")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool InitializeProcThreadAttributeList(nint list, uint count, uint flags, ref nuint bytes);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UpdateProcThreadAttribute(nint list, uint flags, nint attribute, nint value, nuint bytes, nint previous, nint returnedBytes);
    [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CreateProcess(string application, StringBuilder command, nint processAttributes, nint threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, nint environment, string workingDirectory, ref StartupInfoEx startup, out ProcessInformation process);
    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateJobObject(nint attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetInformationJobObject(SafeFileHandle job, int informationClass, ref JobExtendedLimitInformation information, uint bytes);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AssignProcessToJobObject(SafeFileHandle job, nint process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(nint thread);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TerminateProcess(nint process, uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(nint handle);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool OpenProcessToken(nint process, uint desiredAccess, out nint token);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetTokenInformation(nint token, int informationClass, nint information, uint bytes, out uint returnedBytes);
    [DllImport("advapi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EqualSid(nint first, nint second);
}
