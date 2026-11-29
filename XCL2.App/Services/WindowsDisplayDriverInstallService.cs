using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using XCL2.App.Models;
using XCL2.App.Views;

namespace XCL2.App.Services;

/// <summary>经确认后通过 Windows Update 搜索、下载和安装显示驱动，在统一下载列表跟踪真实结果。</summary>
public static class WindowsDisplayDriverInstallService
{
    private static int _running;

    public static void StartWithConfirmation()
    {
        if (!OperatingSystem.IsWindows())
        {
            MessageBoxDialog.ShowWarning(Loc.T("Str_Service_2b4476f14c4fd7b8", "该功能仅支持 Windows。请从显卡制造商官网下载对应驱动。"), Loc.T("Str_Service_4568e350b9a1d0f4", "显卡驱动"));
            return;
        }
        if (Volatile.Read(ref _running) != 0)
        {
            ToastService.ShowInfo(Loc.T("Str_Service_b6abdc9d30cf6da1", "显卡驱动任务已在右上角下载列表中运行，请等待完成。"));
            return;
        }
        if (!MessageBoxDialog.ShowConfirm(
            Loc.T("Str_Service_4a9fecb9fbb89dc3", "将通过 Windows Update 搜索本机适用的‘显示适配器’驱动，下载并安装（可能需要管理员权限、网络连接和重启）。\n不会安装其它类别的 Windows 更新，也不会覆盖系统 opengl32.dll。\n操作进度会显示在右上角下载列表。为避免损坏安装，开始后不能在 XCL 中暂停或强行取消。\n若 Windows Update 没有适配的驱动，请使用 NVIDIA / AMD / Intel 显卡厂商的官方下载渠道。\n\n是否开始？"),
            Loc.T("Str_Legacy_abcf2818c0c7abe5", "一键尝试安装 OpenGL 显卡驱动"))) return;
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return;
        try
        {
            DownloadQueueService.Instance.StartNew(Loc.T("Str_Service_e9e7f299e56a3c52", "下载并安装显卡驱动（Windows Update）"), async (item, _) =>
            {
                try { await RunInstallAsync(item); }
                finally { Interlocked.Exchange(ref _running, 0); }
            }, supportsPause: false, supportsRetry: false, supportsCancel: false);
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _running, 0);
            MessageBoxDialog.ShowWarning(Loc.F("Str_Service_f60ec361b4f92784", "无法登记驱动安装任务：{0}", ex.Message), Loc.T("Str_Service_936ab66e6f61fbbc", "驱动安装失败"));
        }
    }

    private static async Task RunInstallAsync(DownloadQueueItem item)
    {
        var logDir = Path.Combine(App.DataDir, "logs");
        Directory.CreateDirectory(logDir);
        var basename = "opengl-driver-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + item.Id.ToString("N");
        var log = Path.Combine(logDir, basename + ".log");
        // UAC receives only an immutable command and a random pipe name. All log writes
        // stay in this process, including when the user moves the launcher data folder.
        var pipeName = "XCL2-driver-" + Guid.NewGuid().ToString("N");
        using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.In, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var ps = """
$ErrorActionPreference = 'Stop'
$channel = $null
try {
    $channel = [IO.Pipes.NamedPipeClientStream]::new('.', '__PIPE__', [IO.Pipes.PipeDirection]::Out, [IO.Pipes.PipeOptions]::None, [Security.Principal.TokenImpersonationLevel]::Identification)
    $channel.Connect(1000)
} catch { if ($channel) { $channel.Dispose() }; $channel = $null }
function Stage([byte]$code) {
    if ($channel) { try { $channel.WriteByte($code); $channel.Flush() } catch {} }
}
try {
    Stage 1
    $session = New-Object -ComObject Microsoft.Update.Session
    $found = $session.CreateUpdateSearcher().Search("IsInstalled=0 and IsHidden=0 and Type='Driver'")
    $updates = New-Object -ComObject Microsoft.Update.UpdateColl
    foreach ($update in $found.Updates) {
        if ($update.DriverClass -ne 'Display') { continue }
        if (-not $update.EulaAccepted) { $update.AcceptEula() }
        [void]$updates.Add($update)
    }
    if ($updates.Count -eq 0) { exit 10 }
    Stage 2
    $downloader = $session.CreateUpdateDownloader()
    $downloader.Updates = $updates
    if ($downloader.Download().ResultCode -ne 2) { exit 11 }
    Stage 3
    $installer = $session.CreateUpdateInstaller()
    $installer.Updates = $updates
    $result = $installer.Install()
    if ($result.ResultCode -ne 2) { exit 12 }
    if ($result.RebootRequired) { exit 3010 }
    exit 0
} catch { exit 1 } finally { if ($channel) { $channel.Dispose() } }
""".Replace("__PIPE__", pipeName, StringComparison.Ordinal);
        var progress = item.CreateProgress();
        progress.Report(new ProgressInfo(Loc.T("Str_Service_7c0ed61cf606c015", "等待管理员授权；授权后将搜索显示驱动"), 0, 0, ""));
        try
        {
            using var process = Process.Start(WindowsToolLaunch.PowerShell(ps, elevated: true))
                ?? throw new InvalidOperationException(Loc.T("Str_Service_c7c5fc3675d37c4b", "Windows 未返回驱动安装进程。"));
            using var stopReading = new CancellationTokenSource();
            var read = ReadStagesAsync(process.Id, stopReading.Token);
            try { await process.WaitForExitAsync(); }
            finally { stopReading.Cancel(); await read; }
            item.CompletionText = process.ExitCode switch
            {
                0 => Loc.T("Str_Service_318bbeb82834918c", "驱动安装完成"),
                10 => Loc.T("Str_Service_022dc01527d03e07", "检查完成，未找到适配驱动；可前往厂商官网下载"),
                3010 => Loc.T("Str_Service_9ffb4a76bb4a2a7e", "驱动安装完成，需要重启计算机"),
                11 => throw new InvalidOperationException(Loc.T("Str_Service_35ceb5f92dd908b9", "显卡驱动下载未完成。")),
                12 => throw new InvalidOperationException(Loc.T("Str_Service_8c982d558ad84138", "Windows Update 未完成驱动安装。")),
                _ => throw new InvalidOperationException(Loc.F("Str_Service_48eead6746b5983c", "驱动安装失败（退出码 {0}）。", process.ExitCode))
            };
            WriteLog(item.CompletionText);
            LauncherLogService.AppendLine("[OpenGL驱动安装] " + item.CompletionText + "；记录：" + log);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new DownloadUserCanceledException(Loc.T("Str_Service_7e501621defb7e78", "未授予管理员权限，已取消驱动安装。"), ex);
        }
        catch (Exception ex)
        {
            WriteLog(ex.Message);
            LauncherLogService.AppendLine("[OpenGL驱动安装] 失败：" + ex + "；记录：" + log);
            throw;
        }
        async Task ReadStagesAsync(int expectedPid, CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await pipe.WaitForConnectionAsync(ct);
                    if (GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid) && pid == (uint)expectedPid)
                        break;
                    pipe.Disconnect();
                }
                ct.ThrowIfCancellationRequested();
                byte[] signal = new byte[1];
                while (await pipe.ReadAsync(signal.AsMemory(), ct) == 1)
                {
                    string? stage = signal[0] switch
                    {
                        1 => Loc.T("Str_Service_a5c2174e389f87bf", "正在查询 Windows Update 显示适配器驱动"),
                        2 => Loc.T("Str_Service_e649331b0c5f51cb", "正在下载显示驱动"),
                        3 => Loc.T("Str_Service_c4cff455d087044b", "正在安装驱动，请等待 Windows Update 完成"),
                        _ => null
                    };
                    if (stage == null) continue;
                    WriteLog(stage);
                    progress.Report(new ProgressInfo(stage, 0, 0, ""));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (IOException) { /* The process exit code remains authoritative. */ }
        }

        void WriteLog(string? text)
        {
            try { File.AppendAllText(log, DateTimeOffset.Now.ToString("O") + " " + text + Environment.NewLine); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);
}
