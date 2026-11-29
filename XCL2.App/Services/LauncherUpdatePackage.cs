using System.Diagnostics;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace XCL2.App.Services;

internal sealed record LauncherUpdateMetadata(long Size, string Sha256)
{
    internal static LauncherUpdateMetadata FromAsset(long size, string? digest)
    {
        const string prefix = "sha256:";
        if (size <= 0 || string.IsNullOrWhiteSpace(digest) || !digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            digest.Length != prefix.Length + 64 || !digest[prefix.Length..].All(Uri.IsHexDigit))
            throw new InvalidDataException("发布附件缺少有效的大小或 SHA256 摘要，已拒绝自动应用更新；当前版本保持不变。请从正式发布页面确认附件后手动更新。");
        return new(size, digest[prefix.Length..].ToUpperInvariant());
    }
}

internal sealed record LauncherUpdatePlan(string CurrentPath, string StagePath, string BackupPath, string FailedPath,
    string RestorePath, string LogPath, string ReadyPath, string AbortPath, string AuthorizePath, string AuthorizationToken, long ExpectedSize, string Sha256,
    string CurrentSha256, int ParentProcessId, long ParentStartedUtcTicks, ushort Machine,
    LauncherUpdateFilePlan[]? Files = null, string? StageDirectory = null, string? HealthPath = null,
    string? TransactionId = null, bool GuestSession = false, LauncherUpdateDependencyCheck[]? Dependencies = null)
{
    public string ScriptPath => Path.Combine(Path.GetDirectoryName(ReadyPath)!,
        Path.GetFileNameWithoutExtension(StagePath) + ".ps1");
    public string RecoveryScriptPath => Path.ChangeExtension(BackupPath, ".restore.ps1");
}

/// <summary>Verifies the exact published package and prepares a literal-data update transaction.</summary>
internal static class LauncherUpdatePackage
{
    internal static void Verify(string path, LauncherUpdateMetadata metadata, bool wantX64)
        => Verify(path, metadata, wantX64 ? Architecture.X64 : Architecture.X86);

    internal static void Verify(string path, LauncherUpdateMetadata metadata, Architecture architecture, CancellationToken ct = default)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length != metadata.Size) throw new InvalidDataException("更新包大小与发布附件信息不一致，未替换当前版本。");
        var digest = LauncherUpdateManifest.ComputeHash(stream, ct);
        if (!digest.Equals(metadata.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新包 SHA256 与发布附件信息不一致，未替换当前版本。");
        stream.Position = 0;
        using var pe = new PEReader(stream);
        var headers = pe.PEHeaders;
        var expectedMachine = architecture switch { Architecture.X64 => Machine.Amd64, Architecture.X86 => Machine.I386,
            Architecture.Arm64 => Machine.Arm64, _ => throw new PlatformNotSupportedException("不支持的更新架构。") };
        var expectedMagic = architecture == Architecture.X86 ? PEMagic.PE32 : PEMagic.PE32Plus;
        if (headers.PEHeader is not { } header || headers.CoffHeader.Machine != expectedMachine ||
            header.Magic != expectedMagic || (headers.CoffHeader.Characteristics & Characteristics.ExecutableImage) == 0 ||
            (headers.CoffHeader.Characteristics & Characteristics.Dll) != 0 || header.AddressOfEntryPoint == 0 ||
            header.SizeOfHeaders <= 0 || header.SizeOfHeaders > metadata.Size || header.SizeOfImage <= 0 ||
            headers.SectionHeaders.Length == 0 || headers.SectionHeaders.Any(section => section.PointerToRawData < 0 ||
                section.SizeOfRawData < 0 || (long)section.PointerToRawData + section.SizeOfRawData > metadata.Size))
            throw new InvalidDataException("更新包不是当前架构的有效 Windows EXE，未替换当前版本。");
    }

    internal static async Task<LauncherUpdatePlan> PrepareAsync(string downloadedPath, string currentPath,
        LauncherUpdateMetadata metadata, bool wantX64, string logPath, string transactionDirectory, CancellationToken ct = default)
        => await PrepareAsync(downloadedPath, currentPath, metadata, wantX64 ? Architecture.X64 : Architecture.X86,
            logPath, transactionDirectory, ct);

    internal static async Task<LauncherUpdatePlan> PrepareAsync(string downloadedPath, string currentPath,
        LauncherUpdateMetadata metadata, Architecture architecture, string logPath, string transactionDirectory, CancellationToken ct = default)
    {
        currentPath = Path.GetFullPath(currentPath);
        if (!File.Exists(currentPath) || Path.GetFileNameWithoutExtension(currentPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("当前不是可直接替换的启动器 EXE，已拒绝自动应用更新。");
        Verify(downloadedPath, metadata, architecture, ct);
        var directory = Path.GetDirectoryName(currentPath)!;
        var id = Guid.NewGuid().ToString("N");
        var stage = Path.Combine(directory, ".xcl2-update-" + id + ".exe");
        try
        {
            await using (var source = File.OpenRead(downloadedPath))
            await using (var destination = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { await source.CopyToAsync(destination, ct); await destination.FlushAsync(ct); destination.Flush(flushToDisk: true); }
            ct.ThrowIfCancellationRequested();
            Verify(stage, metadata, architecture, ct);
            string currentSha256;
            using (var installed = File.OpenRead(currentPath)) currentSha256 = LauncherUpdateManifest.ComputeHash(installed, ct);
            using var parent = Process.GetCurrentProcess();
            return new(currentPath, stage, Path.Combine(directory, ".xcl2-backup-" + id + ".exe"),
                Path.Combine(directory, ".xcl2-failed-" + id + ".exe"), Path.Combine(directory, ".xcl2-restore-" + id + ".exe"),
                logPath, Path.Combine(transactionDirectory, "updater-ready"), Path.Combine(transactionDirectory, "updater-abort"),
                Path.Combine(directory, ".xcl2-authorize-" + id), Guid.NewGuid().ToString("N"),
                metadata.Size, metadata.Sha256, currentSha256, Environment.ProcessId, parent.StartTime.ToUniversalTime().Ticks,
                architecture switch { Architecture.X64 => (ushort)0x8664, Architecture.X86 => (ushort)0x014c, _ => (ushort)0xaa64 });
        }
        catch { TryDelete(stage); throw; }
    }

    internal static ProcessStartInfo CreateStartInfo(LauncherUpdatePlan plan)
    {
        // Windows PowerShell 5.1 reads UTF-8 scripts reliably with a BOM. Only the
        // short literal script path is passed on the command line, regardless of payload size.
        Directory.CreateDirectory(Path.GetDirectoryName(plan.ScriptPath)!);
        File.WriteAllText(plan.ScriptPath, BuildScript(plan), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Directory.CreateDirectory(Path.GetDirectoryName(plan.RecoveryScriptPath)!);
        File.WriteAllText(plan.RecoveryScriptPath, BuildRecoveryScript(plan), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var info = new ProcessStartInfo(powershell)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(plan.ScriptPath)!
        };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden",
                     "-ExecutionPolicy", "Bypass", "-File", plan.ScriptPath }) info.ArgumentList.Add(argument);
        return info;
    }

    internal static async Task WaitUntilReadyAsync(Process updater, LauncherUpdatePlan plan, CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (updater.HasExited) throw new IOException("更新辅助进程未准备成功，当前版本继续运行。请查看更新日志。");
            if (File.Exists(plan.ReadyPath)) return;
            if (clock.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException("更新辅助进程启动超时，当前版本继续运行。");
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
    }

    internal static void Abort(LauncherUpdatePlan plan)
    {
        File.WriteAllText(plan.AbortPath, "cancel");
    }
    internal static void AuthorizeOnClosed(LauncherUpdatePlan plan, Process updater)
    {
        if (updater.HasExited) throw new IOException("更新辅助进程已经退出，未授权替换。");
        using var file = new FileStream(plan.AuthorizePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        file.Write(Encoding.UTF8.GetBytes(plan.AuthorizationToken));
        file.Flush(flushToDisk: true);
    }
    internal static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }

    internal static string BuildScript(LauncherUpdatePlan plan)
    {
        // Only base64 alphabet is inserted into code; paths and punctuation stay JSON data.
        var data = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(plan));
        return "$d = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" + data + "')) | ConvertFrom-Json\n" + ScriptBody;
    }

    internal static string BuildRecoveryScript(LauncherUpdatePlan plan)
    {
        var data = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(plan));
        return "$d = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" + data + "')) | ConvertFrom-Json\n" + RecoveryBody;
    }

    private const string ScriptBody = """
$ErrorActionPreference = 'Stop'
$replaced = $false
$parentExited = $false
$authorized = $false
$child = $null
$parent = $null
$ownership = $null
$applied = New-Object 'Collections.Generic.List[object]'
$files = @($d.Files)
if ($null -eq $d.Files -or $files.Count -eq 0) {
    $files = @([pscustomobject]@{ TargetPath=$d.CurrentPath; StagePath=$d.StagePath; BackupPath=$d.BackupPath;
        RestorePath=$d.RestorePath; FailedPath=$d.FailedPath; ExpectedSize=$d.ExpectedSize;
        Sha256=$d.Sha256; OriginalSha256=$d.CurrentSha256 })
}
function Log([string]$message) {
    try { [IO.File]::AppendAllText($d.LogPath, ('[' + [DateTime]::Now.ToString('o') + '] ' + $message + [Environment]::NewLine), [Text.Encoding]::UTF8) } catch {}
}
function RejectLinks([string]$path) {
    $cursor = $path
    while (![string]::IsNullOrWhiteSpace($cursor)) {
        $item = Get-Item -LiteralPath $cursor -Force -ErrorAction SilentlyContinue
        if ($null -ne $item) {
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw ('Update path became a reparse point: ' + $cursor)
            }
        }
        $cursor = [IO.Path]::GetDirectoryName($cursor)
    }
}
function VerifyStage($file) {
    RejectLinks $file.StagePath
    $item = Get-Item -LiteralPath $file.StagePath -ErrorAction Stop
    if ($item.Length -ne $file.ExpectedSize) { throw 'Staged update size mismatch.' }
    if ((Get-FileHash -LiteralPath $file.StagePath -Algorithm SHA256).Hash -ne $file.Sha256) { throw 'Staged update SHA256 mismatch.' }
}
function VerifyOriginal($file) {
    RejectLinks $file.TargetPath
    if ([string]::IsNullOrWhiteSpace($file.OriginalSha256)) {
        if (Test-Path -LiteralPath $file.TargetPath) { throw 'An installation target was created by another process.' }
    } elseif ((Get-FileHash -LiteralPath $file.TargetPath -Algorithm SHA256).Hash -ne $file.OriginalSha256) {
        throw 'Installed files changed during preparation; refusing to overwrite another update.'
    }
}
function VerifyDependencies {
    foreach ($dependency in $d.Dependencies) {
        RejectLinks $dependency.Path
        $item = Get-Item -LiteralPath $dependency.Path -ErrorAction Stop
        if ($item.Length -ne $dependency.Size -or (Get-FileHash -LiteralPath $dependency.Path -Algorithm SHA256).Hash -ne $dependency.Sha256) {
            throw 'Legacy executable dependencies changed; installed launcher preserved.'
        }
    }
}
function InvokeWithFileRetry([scriptblock]$operation, [int]$seconds = 30) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        try { return (& $operation) }
        catch {
            $cause = $_.Exception
            while ($null -ne $cause.InnerException) { $cause = $cause.InnerException }
            # File locks can outlive the parent by a short interval (scanner/indexer/other instance).
            # Errors in validation or script logic must not be retried as file-access failures.
            $retryable = $cause -is [IO.IOException] -or $cause -is [UnauthorizedAccessException] -or
                ($cause -is [ComponentModel.Win32Exception] -and $cause.NativeErrorCode -in @(5, 32, 33))
            if (!$retryable -or $clock.Elapsed.TotalSeconds -ge $seconds) { throw }
            Start-Sleep -Milliseconds 250
        }
    }
}
function StartLauncher([bool]$probe = $false, [bool]$failed = $false) {
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $d.CurrentPath
    $start.WorkingDirectory = [IO.Path]::GetDirectoryName($d.CurrentPath)
    $start.UseShellExecute = $false
    $start.Arguments = '--skip-update-check'
    if ($d.GuestSession) { $start.Arguments += ' --guest-session' }
    if ($failed -and ![string]::IsNullOrWhiteSpace($d.TransactionId)) {
        $start.EnvironmentVariables['XCL2_UPDATE_FAILED_TRANSACTION'] = $d.TransactionId
    } else { $start.EnvironmentVariables.Remove('XCL2_UPDATE_FAILED_TRANSACTION') }
    if ($probe -and ![string]::IsNullOrWhiteSpace($d.HealthPath)) {
        $start.EnvironmentVariables['XCL2_UPDATE_TRANSACTION'] = $d.TransactionId
        $start.EnvironmentVariables['XCL2_UPDATE_TOKEN'] = $d.AuthorizationToken
    } else {
        $start.EnvironmentVariables.Remove('XCL2_UPDATE_TRANSACTION')
        $start.EnvironmentVariables.Remove('XCL2_UPDATE_TOKEN')
    }
    return InvokeWithFileRetry { [Diagnostics.Process]::Start($start) }
}
try {
    # C# preparation already verified the full package. Signal readiness before
    # hashing gigabytes again so slower disks do not fail the 15-second handshake.
    # Every file/dependency is reverified under the transaction lock below,
    # before the first replacement.
    try { $parent = [Diagnostics.Process]::GetProcessById([int]$d.ParentProcessId) }
    catch {
        if (!($_.Exception.GetBaseException() -is [ArgumentException])) { throw }
    }
    if ($null -ne $parent) {
        if ($parent.StartTime.ToUniversalTime().Ticks -ne [long]$d.ParentStartedUtcTicks) {
            $parent.Dispose()
            $parent = $null
        } else {
            # Open the stable process handle before reporting ready. Re-reading StartTime
            # while the launcher exits can throw exactly when replacement should begin.
            $null = $parent.Handle
        }
    }
    [IO.File]::WriteAllText($d.ReadyPath, 'ready')
    while ($true) {
        if (Test-Path -LiteralPath $d.AbortPath) { throw 'Update exit was cancelled; installed executable was preserved.' }
        if ($null -eq $parent) { break }
        if ($parent.WaitForExit(200)) { break }
    }
    if (Test-Path -LiteralPath $d.AbortPath) { throw 'Update cancelled before replacement.' }
    $parentExited = $true
    if (!(Test-Path -LiteralPath $d.AuthorizePath) -or [IO.File]::ReadAllText($d.AuthorizePath) -cne $d.AuthorizationToken) {
        throw 'No positive authorization from the actual update close; installed executable preserved.'
    }
    $authorized = $true
    # A fixed shared file serializes updater processes without evaluating the executable path as code.
    $lockPath = [IO.Path]::Combine([IO.Path]::GetDirectoryName($d.CurrentPath), '.xcl2-update-apply.lock')
    $ownership = InvokeWithFileRetry { [IO.File]::Open($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None) }
    foreach ($file in $files) { VerifyStage $file; VerifyOriginal $file }
    VerifyDependencies
    foreach ($file in $files) {
        InvokeWithFileRetry {
            VerifyOriginal $file
            VerifyStage $file
            foreach ($folder in @([IO.Path]::GetDirectoryName($file.TargetPath), [IO.Path]::GetDirectoryName($file.BackupPath))) {
                RejectLinks $folder
                [IO.Directory]::CreateDirectory($folder) | Out-Null
            }
            if (Test-Path -LiteralPath $file.BackupPath) { throw 'The unique backup destination already exists.' }
            if ([string]::IsNullOrWhiteSpace($file.OriginalSha256)) { [IO.File]::Move($file.StagePath, $file.TargetPath) }
            else { [IO.File]::Replace($file.StagePath, $file.TargetPath, $file.BackupPath, $true) }
        }
        $applied.Add($file)
        $replaced = $true
        Log ('Applied file; backup retained: ' + $file.TargetPath)
    }
    Log 'All verified package files applied; executable replaced last. Recovery script and backups retained.'
    # The replacement opens normally without a second update/result/changelog prompt.
    $child = StartLauncher $true
    if ($null -eq $child) { throw 'The new executable did not start.' }
    Log ('Started updated launcher PID=' + $child.Id)
    if (![string]::IsNullOrWhiteSpace($d.HealthPath)) {
        $probe = [Diagnostics.Stopwatch]::StartNew()
        while (!(Test-Path -LiteralPath $d.HealthPath) -or [IO.File]::ReadAllText($d.HealthPath) -cne $d.AuthorizationToken) {
            if ($child.WaitForExit(200)) { throw ('Updated launcher exited before its first window was ready: ' + $child.ExitCode) }
            if ($probe.Elapsed.TotalSeconds -gt 90) { throw 'Updated launcher did not acknowledge startup within 90 seconds.' }
        }
        Log 'Updated launcher acknowledged its rendered main window. Backup retained.'
    } else {
        if ($child.WaitForExit(5000)) { throw ('New process exited during the five-second start probe: ' + $child.ExitCode) }
        Log 'Legacy executable survived the five-second liveness probe. Backup retained.'
    }
} catch {
    Log ('Update failed: ' + $_.Exception.Message)
    if ($replaced) {
        try {
            if ($null -ne $child) { try { if (!$child.HasExited) { $child.Kill(); $child.WaitForExit(5000) | Out-Null } } catch {} }
            for ($i = $applied.Count - 1; $i -ge 0; $i--) {
                $file = $applied[$i]
                InvokeWithFileRetry {
                    RejectLinks $file.TargetPath
                    RejectLinks $file.RestorePath
                    RejectLinks $file.FailedPath
                    if ([string]::IsNullOrWhiteSpace($file.OriginalSha256)) {
                        if ((Get-FileHash -LiteralPath $file.TargetPath -Algorithm SHA256).Hash -ne $file.Sha256) {
                            throw 'A newly installed file changed; refusing to delete user changes during rollback.'
                        }
                        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file.FailedPath)) | Out-Null
                        [IO.File]::Move($file.TargetPath, $file.FailedPath)
                    } else {
                        RejectLinks $file.BackupPath
                        if ((Get-FileHash -LiteralPath $file.BackupPath -Algorithm SHA256).Hash -ne $file.OriginalSha256) { throw 'Backup integrity check failed.' }
                        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file.RestorePath)) | Out-Null
                        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file.FailedPath)) | Out-Null
                        [IO.File]::Copy($file.BackupPath, $file.RestorePath, $true)
                        if (Test-Path -LiteralPath $file.TargetPath) { [IO.File]::Replace($file.RestorePath, $file.TargetPath, $file.FailedPath, $true) }
                        else { [IO.File]::Move($file.RestorePath, $file.TargetPath) }
                    }
                }
            }
            Log 'Previous package restored; backups and recovery script retained.'
            $old = StartLauncher $false $true
            if ($null -ne $old) { $old.Dispose() }
        } catch { Log ('Rollback needs manual recovery using ' + $d.RecoveryScriptPath + ': ' + $_.Exception.Message) }
    } elseif ($parentExited -and $authorized -and !(Test-Path -LiteralPath $d.AbortPath)) {
        try {
            if ((Get-FileHash -LiteralPath $d.CurrentPath -Algorithm SHA256).Hash -eq $d.CurrentSha256) {
                $old = StartLauncher $false $true
                if ($null -ne $old) { $old.Dispose() }
            }
        } catch { Log ('Original executable was preserved but could not be restarted: ' + $_.Exception.Message) }
    }
    exit 1
} finally {
    if ($null -ne $parent) { $parent.Dispose() }
    if ($null -ne $child) { $child.Dispose() }
    if ($null -ne $ownership) { $ownership.Dispose() }
    foreach ($file in $files) {
        foreach ($path in @($file.StagePath, $file.RestorePath)) {
            try { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force } } catch {}
        }
    }
    foreach ($path in @($d.ReadyPath, $d.AbortPath, $d.AuthorizePath, $d.ScriptPath, $d.HealthPath)) {
        if ([string]::IsNullOrWhiteSpace($path)) { continue }
        try { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force } } catch {}
    }
    if (![string]::IsNullOrWhiteSpace($d.StageDirectory)) {
        try { RejectLinks $d.StageDirectory; if ([IO.Directory]::Exists($d.StageDirectory)) { [IO.Directory]::Delete($d.StageDirectory, $true) } } catch {}
    }
}
""";

    private const string RecoveryBody = """
# Generated with the update transaction. Close XCL2 before running this recovery script.
$ErrorActionPreference = 'Stop'
$files = @($d.Files)
if ($null -eq $d.Files -or $files.Count -eq 0) {
    $files = @([pscustomobject]@{ TargetPath=$d.CurrentPath; BackupPath=$d.BackupPath; RestorePath=$d.RestorePath;
        FailedPath=$d.FailedPath; Sha256=$d.Sha256; OriginalSha256=$d.CurrentSha256 })
}
function RejectLinks([string]$path) {
    while (![string]::IsNullOrWhiteSpace($path)) {
        $item = Get-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
        if ($null -ne $item -and (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0)) {
            throw 'Recovery path contains a reparse point.'
        }
        $path = [IO.Path]::GetDirectoryName($path)
    }
}
# Validate every available backup before changing any installed file.
foreach ($file in $files) {
    RejectLinks $file.TargetPath
    RejectLinks $file.BackupPath
    RejectLinks $file.RestorePath
    RejectLinks $file.FailedPath
    if ((Test-Path -LiteralPath $file.BackupPath) -and (Get-FileHash -LiteralPath $file.BackupPath -Algorithm SHA256).Hash -ne $file.OriginalSha256) {
        throw ('Backup SHA256 mismatch: ' + $file.BackupPath)
    }
    if (Test-Path -LiteralPath $file.TargetPath) {
        $currentHash = (Get-FileHash -LiteralPath $file.TargetPath -Algorithm SHA256).Hash
        if ($currentHash -ne $file.Sha256 -and $currentHash -ne $file.OriginalSha256) {
            throw ('Installed file changed after this update; recovery will not overwrite it: ' + $file.TargetPath)
        }
        if (![string]::IsNullOrWhiteSpace($file.OriginalSha256) -and !(Test-Path -LiteralPath $file.BackupPath) -and $currentHash -ne $file.OriginalSha256) {
            throw ('Missing backup for changed file: ' + $file.TargetPath)
        }
    } elseif (![string]::IsNullOrWhiteSpace($file.OriginalSha256) -and !(Test-Path -LiteralPath $file.BackupPath)) {
        throw ('Missing original and backup: ' + $file.TargetPath)
    }
}
for ($i = $files.Count - 1; $i -ge 0; $i--) {
    $file = $files[$i]
    if (Test-Path -LiteralPath $file.BackupPath) {
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file.RestorePath)) | Out-Null
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file.FailedPath)) | Out-Null
        [IO.File]::Copy($file.BackupPath, $file.RestorePath, $true)
        if (Test-Path -LiteralPath $file.TargetPath) { [IO.File]::Replace($file.RestorePath, $file.TargetPath, $file.FailedPath, $true) }
        else { [IO.File]::Move($file.RestorePath, $file.TargetPath) }
    } elseif ([string]::IsNullOrWhiteSpace($file.OriginalSha256) -and (Test-Path -LiteralPath $file.TargetPath)) {
        if ((Get-FileHash -LiteralPath $file.TargetPath -Algorithm SHA256).Hash -ne $file.Sha256) { throw 'New file changed; recovery will not delete it.' }
        [IO.File]::Delete($file.TargetPath)
    } elseif (!(Test-Path -LiteralPath $file.TargetPath) -or (Get-FileHash -LiteralPath $file.TargetPath -Algorithm SHA256).Hash -ne $file.OriginalSha256) {
        throw ('Missing backup for changed file: ' + $file.TargetPath)
    }
}
Write-Output 'Previous launcher files restored. Backups are retained. You can start XCL2 again.'
""";
}
