using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using XCL2.App.Models;

namespace XCL2.App.Services.Plugins;

/// <summary>一次扫描发现的 DLL / EXE 插件及其运行结果，供插件管理界面展示。</summary>
public sealed class LoadedPluginInfo
{
    /// <summary>插件 DLL / EXE 的安装路径。</summary>
    public required string FilePath { get; init; }

    /// <summary>保留旧二进制 API；插件实例仅存在于工作进程，宿主始终为 null。</summary>
    public IPlugin? Plugin { get; init; }

    /// <summary>加载失败时的异常描述；成功加载时为 null。</summary>
    public string? LoadError { get; internal set; }

    /// <summary>用户是否已启用该插件（持久化在 plugins-state.json 里）。
    /// 被禁用的插件文件仍然会被扫描到、显示在列表里，但不会执行 Initialize。</summary>
    public bool Enabled { get; set; }

    /// <summary>宿主 broker 上下文；配置界面只使用声明式注册，不直接调用插件 DLL。</summary>
    public PluginContext? Context { get; init; }

    /// <summary>外部进程插件；不会按 .NET IPlugin 接口加载。</summary>
    public bool IsExecutable { get; init; }

    /// <summary>由启动器启动并托管的进程，退出/重新扫描时会结束。</summary>
    public Process? RunningProcess { get; init; }

    /// <summary>仅导入时运行模式下，该插件已成功启动过。</summary>
    public bool StartedOnce { get; internal set; }
    public PluginMetadata? Metadata { get; init; }
    public ImmutableArray<PluginLoadDiagnostic> Diagnostics { get; init; } = ImmutableArray<PluginLoadDiagnostic>.Empty;
    public ImmutableArray<string> GrantedPermissions { get; init; } = ImmutableArray<string>.Empty;
    public PluginExecutionMode ExecutionMode { get; init; } = PluginExecutionMode.Sandbox;
    public string RuntimeStatus { get; internal set; } = "未运行";
    public string? AuthorizationFingerprint { get; init; }
    internal ImmutableArray<string> RequiredDependencyPaths { get; set; } = ImmutableArray<string>.Empty;
}

/// <summary>安装冲突必须由调用方选择；取消不改文件、不停止插件。</summary>
public enum PluginInstallConflictAction { Cancel, Copy, Replace }
public sealed record PluginOperationResult(string FilePath, bool Success, string? Error = null);

/// <summary>管理独立安装、影子加载、状态与单个插件的停止/删除。</summary>
public sealed partial class PluginManager
{
    private readonly Dictionary<string, PluginPipeSession> _exeSessions = new(StringComparer.OrdinalIgnoreCase);
    private sealed class PluginState
    {
        public PluginState() { }
        public bool Enabled { get; set; } = true;
        public bool StartedOnce { get; set; }
        public string? PermissionFingerprint { get; set; }
        public List<string> GrantedPermissions { get; set; } = new();
        public List<string> RequestedPermissions { get; set; } = new();
        public string? AuthorizedPluginId { get; set; }
        public string? RetainedForFingerprint { get; set; }
        public PluginExecutionMode ExecutionMode { get; set; } = PluginExecutionMode.Sandbox;
        public string? ExecutionFingerprint { get; set; }
    }

    private sealed class InstallManifest
    {
        public string EntryFile { get; set; } = "";
        public string? InstanceSuffix { get; set; }
    }
    private const string ManifestName = ".xcl-plugin.json";
    private readonly string _pluginsRoot;
    private readonly string _installedDir;
    private readonly string _configDir;
    private readonly string _dataDir;
    private readonly string _stateFilePath;
    private readonly Action<string> _logSink;
    private readonly HashSet<string> _activePluginIds = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<LoadedPluginInfo> Plugins { get; private set; } = Array.Empty<LoadedPluginInfo>();
    public event Action? Changed;
    public PluginLaunchMode StartPolicy { get; set; } = PluginLaunchMode.EachLaunch;
    private PluginHostBridge? _host;
    internal void BindHost(PluginHostBridge host) { _host = host; }

    public PluginManager(Action<string>? logSink = null)
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XCL2", "Plugins"), logSink) { }

    internal PluginManager(string rootDirectory, Action<string>? logSink = null)
    {
        _logSink = logSink ?? (_ => { });
        _pluginsRoot = Path.GetFullPath(rootDirectory);
        _installedDir = Path.Combine(_pluginsRoot, "installed");
        _configDir = Path.Combine(_pluginsRoot, "config");
        _dataDir = Path.Combine(_pluginsRoot, "data");
        _stateFilePath = Path.Combine(_pluginsRoot, "plugins-state.json");
        EnsureDirectories();
    }
    public string InstalledDirectory => _installedDir;
    public string BackupDirectory => Path.Combine(_pluginsRoot, "backups");
    public string? LastBackupPath { get; private set; }
    public async Task<string> BackupBeforeUpgradeAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); ShutdownAll();
        LastBackupPath = await Task.Run(() => PluginUpgradeBackup.Create(_pluginsRoot, ct), ct);
        return LastBackupPath;
    }
    public string BackupBeforeUpgrade()
    {
        ShutdownAll();
        LastBackupPath = PluginUpgradeBackup.Create(_pluginsRoot);
        _logSink("[PluginUpgrade] 备份已校验：" + LastBackupPath);
        return LastBackupPath;
    }
    public void RestoreUpgradeBackup(string backup)
    {
        ShutdownAll(); LastBackupPath = PluginUpgradeBackup.Create(_pluginsRoot);
        PluginUpgradeBackup.Restore(backup, _pluginsRoot);
    }
    public async Task RestoreUpgradeBackupAsync(string backup, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested(); ShutdownAll();
        LastBackupPath = await Task.Run(() => PluginUpgradeBackup.Create(_pluginsRoot, ct), ct);
        await Task.Run(() => PluginUpgradeBackup.Restore(backup, _pluginsRoot, ct), ct);
    }
    public string InstallUpgrade(string package, string targetEntry) => InstallUpgrade(package, targetEntry, null);

    internal string InstallUpgrade(string package, string targetEntry, string? expectedPackageHash)
    {
        // Hold the exact reviewed package open against writes/deletion until commit.
        using var packageGuard = PluginUpgradeExport.OpenReviewedPackage(package, expectedPackageHash);
        var target = RequireInstalledEntry(targetEntry);
        var parent = Path.GetDirectoryName(target)!;
        var conflict = parent.Equals(_installedDir, StringComparison.OrdinalIgnoreCase) ? target : parent;
        var unpack = Path.Combine(_pluginsRoot, "staging", Guid.NewGuid().ToString("N"));
        try
        {
            ExtractPackage(package, unpack); var entry = PluginManifestReader.ReadEntry(unpack);
            if (entry != Path.GetFileName(target)) throw new IOException("升级包入口与原插件不一致。");
            var previous = GetAuthorizationSnapshot(target);
            var next = PluginManifestReader.Read(Path.Combine(unpack, entry), "")!;
            if (next.DeclaredId != previous.Metadata.DeclaredId) throw new IOException("升级包的插件 ID 与原插件不一致。");
            return InstallEntry(Path.Combine(unpack, entry), PluginInstallConflictAction.Replace, unpack, conflict, false)!;
        }
        finally { TryDelete(unpack); }
    }
    private void EnsureDirectories()
    {
        Directory.CreateDirectory(_installedDir);
        Directory.CreateDirectory(_configDir);
        Directory.CreateDirectory(_dataDir);
    }
    private static bool IsPluginFile(string file) =>
        Path.GetExtension(file).Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
        Path.GetExtension(file).Equals(".exe", StringComparison.OrdinalIgnoreCase);
    private string StateKey(string path) => Path.GetRelativePath(_installedDir, path);
    private static string SafeFileName(string id)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(id.Select(c => invalid.Contains(c) || c is '/' or '\\' ? '_' : c).ToArray()).TrimEnd('.', ' ');
        return string.IsNullOrWhiteSpace(safe) || safe is "." or ".." ? "_" : safe;
    }
    private static InstallManifest? ReadManifest(string dir)
    {
        var path = Path.Combine(dir, ManifestName);
        if (!File.Exists(path)) return null;
        var manifest = JsonSerializer.Deserialize<InstallManifest>(File.ReadAllText(path));
        if (manifest == null || !IsPluginFile(manifest.EntryFile) ||
            Path.GetFileName(manifest.EntryFile) != manifest.EntryFile || manifest.EntryFile.Contains('\\'))
            throw new InvalidDataException("插件安装清单中的入口无效。");
        return manifest;
    }
    private IEnumerable<string> Entries()
    {
        foreach (var file in Directory.EnumerateFiles(_installedDir).Where(IsPluginFile)) yield return file;
        foreach (var dir in Directory.EnumerateDirectories(_installedDir))
        {
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
            InstallManifest? manifest;
            try { manifest = ReadManifest(dir); }
            catch (Exception ex) { _logSink($"[PluginManager] 安装清单损坏：{dir}：{ex.Message}"); manifest = null; }
            if (manifest != null)
            {
                var entry = Path.Combine(dir, manifest.EntryFile);
                if (File.Exists(entry)) yield return entry;
            }
            else foreach (var file in Directory.EnumerateFiles(dir).Where(f => IsPluginFile(f) &&
                Path.GetFileNameWithoutExtension(f).Equals(Path.GetFileName(dir), StringComparison.OrdinalIgnoreCase)))
                yield return file;
        }
    }
    public string? FindInstallConflict(string sourcePath)
    {
        var entryName = Path.GetFileName(sourcePath);
        if (PluginUpgradeExport.IsPackage(sourcePath))
        {
            using var package = System.IO.Compression.ZipFile.OpenRead(sourcePath);
            var entry = package.GetEntry(PluginManifestReader.FileName) ?? throw new InvalidDataException("插件包根目录缺少 plugin.json。");
            using var stream = entry.Open();
            using var json = JsonDocument.Parse(stream);
            entryName = json.RootElement.GetProperty("entry").GetString() ?? throw new InvalidDataException("插件包缺少入口。");
            if (Path.GetFileName(entryName) != entryName || entryName.Contains('\\')) throw new InvalidDataException("插件包入口无效。");
        }
        var name = SafeFileName(Path.GetFileNameWithoutExtension(entryName));
        var directory = Path.Combine(_installedDir, name);
        if (Directory.Exists(directory)) return directory;
        return Directory.EnumerateFiles(_installedDir).FirstOrDefault(f => IsPluginFile(f) &&
            Path.GetFileNameWithoutExtension(f).Equals(name, StringComparison.OrdinalIgnoreCase));
    }
    private static void CopyDirectory(string source, string destination)
    {
        source = Path.GetFullPath(source); destination = Path.GetFullPath(destination);
        PluginAuthorizationPolicy.RequirePhysicalPath(source);
        PluginAuthorizationPolicy.RequirePhysicalPath(destination, allowMissing: true);
        if (destination.Equals(source, StringComparison.OrdinalIgnoreCase) ||
            destination.StartsWith(source.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("插件安装目标不能位于导入目录内部。");
        long bytes = 0; var files = 0; var directories = 0;
        void Copy(string from, string to, int depth)
        {
            if (depth > 64 || ++directories > 10000) throw new IOException("插件目录嵌套或目录数量超过安装上限。");
            PluginAuthorizationPolicy.RequirePhysicalPath(from);
            PluginAuthorizationPolicy.RequirePhysicalPath(to, allowMissing: true);
            Directory.CreateDirectory(to);
            PluginAuthorizationPolicy.RequirePhysicalPath(to);
            foreach (var file in Directory.EnumerateFiles(from))
            {
                PluginAuthorizationPolicy.RequirePhysicalPath(file);
                var target = Path.Combine(to, Path.GetFileName(file));
                PluginAuthorizationPolicy.RequirePhysicalPath(target, allowMissing: true);
                using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                bytes = checked(bytes + input.Length);
                if (++files > 10000 || bytes > 512L * 1024 * 1024) throw new IOException("插件文件数量或体积超过安装上限。");
                using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
                input.CopyTo(output);
            }
            foreach (var child in Directory.EnumerateDirectories(from)) Copy(child, Path.Combine(to, Path.GetFileName(child)), depth + 1);
        }
        Copy(source, destination, 0);
    }
    private static void ValidateSource(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("插件文件不存在。", path);
        if (!IsPluginFile(path)) throw new InvalidDataException("插件必须是 .dll 或 .exe 文件。");
        if (Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase)) _ = AssemblyName.GetAssemblyName(path);
        else
        {
            using var input = File.OpenRead(path);
            if (input.ReadByte() != 'M' || input.ReadByte() != 'Z') throw new InvalidDataException("EXE 文件没有有效的可执行文件头。");
        }
    }

    /// <summary>旧的一参数接口仍然保留；有冲突时由三参数调用方显式决定。</summary>
    public string InstallFromFile(string sourcePath) => InstallFromFile(sourcePath, PluginInstallConflictAction.Cancel)
        ?? throw new IOException("同名插件已安装，请选择复制为副本、替换或取消。");

    public string? InstallFromFile(string sourcePath, PluginInstallConflictAction action)
    {
        if (!PluginUpgradeExport.IsPackage(sourcePath))
        {
            // Exported DLL/EXE entries are accompanied by the exact signed manifest and dependencies.
            // Copying only the entry/manifest discards the signature and can fall back to legacy permissions.
            var directory = Path.GetDirectoryName(Path.GetFullPath(sourcePath))!;
            var metadata = PluginManifestReader.Read(sourcePath, "");
            if (metadata != null) return InstallEntry(sourcePath, action, directory);
            // An old loose DLL/EXE may share its folder with unrelated installed plugins.
            // Import only its bounded dependency graph into a new per-plugin payload.
            if (action == PluginInstallConflictAction.Cancel && FindInstallConflict(sourcePath) != null) return null;
            ValidateSource(sourcePath);
            var loose = Path.Combine(_pluginsRoot, "staging", Guid.NewGuid().ToString("N"));
            try
            {
                PluginAuthorizationPolicy.RequirePhysicalPath(loose, allowMissing: true);
                Directory.CreateDirectory(loose);
                PluginAuthorizationPolicy.RequirePhysicalPath(loose);
                foreach (var file in PluginAuthorizationPolicy.GetLoosePayloadFiles(sourcePath))
                    File.Copy(file, Path.Combine(loose, Path.GetFileName(file)), false);
                return InstallEntry(Path.Combine(loose, Path.GetFileName(sourcePath)), action, loose);
            }
            finally { TryDelete(loose); }
        }
        var unpack = Path.Combine(_pluginsRoot, "staging", Guid.NewGuid().ToString("N"));
        try
        {
            ExtractPackage(sourcePath, unpack);
            var entry = PluginManifestReader.ReadEntry(unpack);
            return InstallEntry(Path.Combine(unpack, entry), action, unpack);
        }
        finally { TryDelete(unpack); }
    }

    private static void ExtractPackage(string file, string destination)
    {
        PluginAuthorizationPolicy.RequirePhysicalPath(file);
        PluginAuthorizationPolicy.RequirePhysicalPath(destination, allowMissing: true);
        Directory.CreateDirectory(destination);
        PluginAuthorizationPolicy.RequirePhysicalPath(destination);
        var root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        using var zip = System.IO.Compression.ZipFile.OpenRead(file);
        if (zip.Entries.Count > 10000) throw new InvalidDataException("插件包文件数超过限制。");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            total += entry.Length;
            if (total > 512L * 1024 * 1024 || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                throw new InvalidDataException("插件包过大或含链接文件。");
            var relative = entry.FullName.Replace('\\', '/');
            if (relative.StartsWith('/') || relative.Contains(':') || relative.Split('/').Any(p => p is ".." or "."))
                throw new InvalidDataException("插件包包含越界路径。");
            var target = ArchiveImportSafety.Resolve(destination, relative.TrimEnd('/'));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !names.Add(target) || relative.Split('/').Length > 65)
                throw new InvalidDataException("插件包包含越界或重复文件名。");
            PluginAuthorizationPolicy.RequirePhysicalPath(target, allowMissing: true);
            if (relative.EndsWith('/')) Directory.CreateDirectory(target);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var input = entry.Open();
                using var output = File.Create(target);
                input.CopyTo(output);
            }
        }
    }

    private string? InstallEntry(string sourcePath, PluginInstallConflictAction action, string? payloadDirectory, string? targetOverride = null, bool enableOnInstall = true)
    {
        if (!Enum.IsDefined(action)) throw new ArgumentOutOfRangeException(nameof(action));
        var conflict = targetOverride ?? FindInstallConflict(sourcePath);
        if (conflict != null && action == PluginInstallConflictAction.Cancel) return null;
        ValidateSource(sourcePath);
        var name = SafeFileName(Path.GetFileNameWithoutExtension(sourcePath));
        var destinationDir = targetOverride != null && Directory.Exists(targetOverride) ? targetOverride : Path.Combine(_installedDir, name);
        string? suffix = null;
        var copyDependenciesFrom = action == PluginInstallConflictAction.Copy && conflict != null && Directory.Exists(conflict) ? conflict : null;
        if (conflict != null && action == PluginInstallConflictAction.Copy)
        {
            var number = 1;
            do { destinationDir = Path.Combine(_installedDir, $"{name}-copy-{number++}"); }
            while (Directory.Exists(destinationDir) || File.Exists(destinationDir));
            suffix = Guid.NewGuid().ToString("N");
            conflict = null;
        }
        var stage = Path.Combine(_pluginsRoot, "staging", Guid.NewGuid().ToString("N"));
        var backup = Path.Combine(_pluginsRoot, "staging", Guid.NewGuid().ToString("N"));
        var oldEntries = conflict == null ? Array.Empty<string>() : Entries().Where(f =>
            f.Equals(conflict, StringComparison.OrdinalIgnoreCase) ||
            Path.GetDirectoryName(f)!.Equals(conflict, StringComparison.OrdinalIgnoreCase)).ToArray();
        var state = LoadState();
        // Only a still-content-bound decision from the prior installation can survive.
        // A copied installation, legacy boolean state or unreviewed replacement starts empty.
        PluginAuthorizationSnapshot? previous = null;
        if (oldEntries.Length == 1 && state.TryGetValue(StateKey(oldEntries[0]), out var oldState))
        {
            try { previous = InspectAuthorization(oldEntries[0], oldState); }
            catch (Exception ex) when (ex is IOException or BadImageFormatException or JsonException or UnauthorizedAccessException)
            { _logSink("[PluginManager] 旧插件内容无法验证，不保留旧授权：" + ex.GetType().Name); }
        }
        PluginState? sameInstallation = null;
        var movedOld = false;
        var movedNew = false;
        var preserveRecovery = false;
        try
        {
            // 先完整写入暂存区，再停止旧实例；依赖与原 DLL/EXE 文件名保持不变。
            if (payloadDirectory != null)
            {
                CopyDirectory(payloadDirectory, stage);
                if (conflict != null && Directory.Exists(conflict)) suffix = ReadManifest(conflict)?.InstanceSuffix;
            }
            else if (conflict != null && Directory.Exists(conflict))
            {
                CopyDirectory(conflict, stage);
                suffix = ReadManifest(conflict)?.InstanceSuffix;
            }
            else if (copyDependenciesFrom != null) CopyDirectory(copyDependenciesFrom, stage);
            else Directory.CreateDirectory(stage);
            var entryName = Path.GetFileName(sourcePath);
            File.Copy(sourcePath, Path.Combine(stage, entryName), true);
            var publicManifest = Path.Combine(Path.GetDirectoryName(sourcePath)!, PluginManifestReader.FileName);
            if (File.Exists(publicManifest))
            {
                _ = PluginManifestReader.Read(sourcePath, "");
                File.Copy(publicManifest, Path.Combine(stage, PluginManifestReader.FileName), true);
            }
            _ = PluginManifestReader.Read(Path.Combine(stage, entryName), "");
            File.WriteAllText(Path.Combine(stage, ManifestName), JsonSerializer.Serialize(new InstallManifest
            { EntryFile = entryName, InstanceSuffix = suffix }));
            var stagedReview = InspectAuthorization(Path.Combine(stage, entryName), new PluginState());
            var retained = previous != null && previous.Metadata.DeclaredId == stagedReview.Metadata.DeclaredId
                ? previous.Review.Retained.Where(permission => stagedReview.Review.Required.Contains(permission, StringComparer.Ordinal)).ToList()
                : new List<string>();
            PluginAuthorizationPolicy.RequirePhysicalPath(destinationDir, allowMissing: true);
            PluginAuthorizationPolicy.RequirePhysicalPath(backup, allowMissing: true);
            if (conflict != null) BackupBeforeUpgrade();
            foreach (var old in oldEntries) StopOne(old);
            // A formerly unrestricted worker could have changed its files while exiting.
            // Recheck after it stops; such a change cannot carry older grants forward.
            if (previous != null)
            {
                try
                {
                    var stopped = GetAuthorizationSnapshot(oldEntries[0]);
                    if (!stopped.NeedsReview && stopped.Fingerprint == stagedReview.Fingerprint &&
                        stopped.Fingerprint == previous.Fingerprint)
                        sameInstallation = state[StateKey(oldEntries[0])];
                    retained = stopped.Fingerprint == previous.Fingerprint
                        ? retained.Where(permission => stopped.Review.Retained.Contains(permission, StringComparer.Ordinal)).ToList()
                        : new List<string>();
                }
                catch (Exception ex) when (ex is IOException or BadImageFormatException or JsonException or UnauthorizedAccessException)
                { retained.Clear(); _logSink("[PluginManager] 停止后旧内容无法复核，已清除保留授权：" + ex.GetType().Name); }
            }
            if (conflict != null)
            {
                if (Directory.Exists(conflict)) Directory.Move(conflict, backup);
                else File.Move(conflict, backup);
                movedOld = true;
            }
            Directory.Move(stage, destinationDir);
            movedNew = true;
            var destination = Path.Combine(destinationDir, entryName);
            foreach (var old in oldEntries) state.Remove(StateKey(old));
            var installedReview = InspectAuthorization(destination, new PluginState());
            if (installedReview.Fingerprint != stagedReview.Fingerprint)
                throw new IOException("插件安装过程中内容发生变化，已停止替换，请重新导入。");
            // Retention is only a preselection in the next review. It grants neither execution
            // nor the old unsandboxed/administrator mode, and cannot apply to changed files.
            state[StateKey(destination)] = sameInstallation ?? new PluginState { Enabled = enableOnInstall,
                GrantedPermissions = retained,
                RequestedPermissions = previous?.Metadata.DeclaredId == installedReview.Metadata.DeclaredId
                    ? previous.Review.Required.ToList() : new(),
                AuthorizedPluginId = installedReview.Metadata.DeclaredId,
                RetainedForFingerprint = installedReview.Fingerprint,
                ExecutionMode = PluginExecutionMode.Sandbox,
                PermissionFingerprint = null, ExecutionFingerprint = null };
            WriteState(state);
            TryDelete(backup);
            return destination;
        }
        catch (Exception failure)
        {
            var recoveryErrors = new List<Exception> { failure };
            // Retain both versions until rollback finishes. A failed delete must not
            // conceal the original error or destroy the only usable recovery copy.
            if (movedNew)
                try { Directory.Move(destinationDir, stage); }
                catch (Exception error) { recoveryErrors.Add(error); }
            if (movedOld && conflict != null)
            {
                try
                {
                    if (Directory.Exists(backup)) Directory.Move(backup, conflict);
                    else if (File.Exists(backup)) File.Move(backup, conflict);
                }
                catch (Exception error) { recoveryErrors.Add(error); }
            }
            if (recoveryErrors.Count > 1)
            {
                preserveRecovery = true;
                throw new IOException(string.Format(Loc.T("Str_Plugin_RestoreRollbackFailed",
                    "恢复未完成，自动回滚也未完全完成。已保留恢复文件用于重试：{0}"), stage + " / " + backup), new AggregateException(recoveryErrors));
            }
            throw;
        }
        finally
        {
            if (!preserveRecovery) TryDelete(stage);
            // Rebuild only the catalog; a failure must keep a retryable row visible
            // without silently restarting plugins stopped for the transaction.
            try { RefreshCatalog(); } catch (Exception error) { _logSink("[PluginManager] 刷新安装结果失败：" + error.Message); }
        }
    }

    public void ScanAndLoad()
    {
        EnsureDirectories();
        ShutdownAll();
        var state = LoadState();
        var snapshots = new Dictionary<string, PluginAuthorizationSnapshot>(StringComparer.OrdinalIgnoreCase);
        var candidates = Entries().OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Select(file =>
        {
            if (!state.TryGetValue(StateKey(file), out var saved)) state[StateKey(file)] = saved = new PluginState();
            PluginMetadata? metadata = null;
            string? error = null;
            try { var snapshot = InspectAuthorization(file, saved); snapshots[file] = snapshot; metadata = snapshot.Metadata; }
            catch (Exception ex) { error = ex.Message; }
            var candidate = new PluginLoadCandidate { FilePath = file, Metadata = metadata,
                WillRun = saved.Enabled && (StartPolicy == PluginLaunchMode.EachLaunch || !saved.StartedOnce) };
            if (error != null) candidate.Error("InvalidManifest", error);
            if (candidate.WillRun && snapshots.TryGetValue(file, out var authorization) && authorization.NeedsReview)
                candidate.Error("AuthorizationRequired", "首次启用或插件内容变更，请审核权限与运行方式。");
            return candidate;
        }).ToArray();
        var loaded = new List<LoadedPluginInfo>();
        foreach (var candidate in PluginDependencyPlanner.Sort(candidates))
        {
            var requiredPaths = candidate.Dependencies.Where(pair =>
                candidate.Metadata!.Dependencies.Any(d => d.Id == pair.Key && !d.Optional))
                .Select(pair => pair.Value.FilePath).ToImmutableArray();
            var waiting = false;
            if (candidate.WillRun && candidate.Errors.Count == 0)
                foreach (var path in requiredPaths)
                {
                    var dependency = loaded.FirstOrDefault(p => p.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));
                    if (dependency?.RuntimeStatus == "运行中" && dependency.LoadError == null) continue;
                    if (dependency?.RuntimeStatus is "正在初始化" or "等待依赖初始化") waiting = true;
                    else candidate.Error("DependencyUnavailable", "必需依赖未成功初始化：" + Path.GetFileName(path));
                }
            var saved = state[StateKey(candidate.FilePath)];
            snapshots.TryGetValue(candidate.FilePath, out var snapshot);
            var info = candidate.Errors.Count == 0 && !waiting ? LoadOne(candidate.FilePath, saved, candidate.Metadata) :
                new LoadedPluginInfo { FilePath = candidate.FilePath, Enabled = saved.Enabled, StartedOnce = saved.StartedOnce,
                    IsExecutable = Path.GetExtension(candidate.FilePath).Equals(".exe", StringComparison.OrdinalIgnoreCase),
                    Metadata = candidate.Metadata, GrantedPermissions = snapshot?.Review.Retained ?? ImmutableArray<string>.Empty,
                    ExecutionMode = snapshot?.ExecutionMode ?? PluginExecutionMode.Sandbox,
                    AuthorizationFingerprint = snapshot?.Fingerprint,
                    RuntimeStatus = candidate.Errors.Count == 0 && waiting ? "等待依赖初始化" : "未运行",
                    LoadError = candidate.Errors.Count == 0 ? null : string.Join("\n", candidate.Errors.Select(e => e.SafeMessage)),
                    Diagnostics = candidate.Errors.ToImmutableArray() };
            info.RequiredDependencyPaths = requiredPaths;
            loaded.Add(info); Plugins = loaded.ToArray();
            if (info.LoadError != null) _logSink($"[启动] {Path.GetFileName(candidate.FilePath)} · {info.LoadError}");
            saved.StartedOnce = info.StartedOnce;
        }
        WriteState(state);
        NotifyChanged();
    }

    /// <summary>Refresh discovery without starting or interrupting any unrelated process.</summary>
    public void RefreshCatalog()
    {
        EnsureDirectories();
        var state = LoadState();
        var current = Plugins.ToDictionary(p => p.FilePath, StringComparer.OrdinalIgnoreCase);
        var rows = new List<LoadedPluginInfo>();
        foreach (var path in Entries().OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (current.TryGetValue(path, out var running) && _processRuntimes.ContainsKey(path)) { rows.Add(running); continue; }
            var saved = state.TryGetValue(StateKey(path), out var value) ? value : new PluginState();
            try
            {
                var snapshot = InspectAuthorization(path, saved);
                if (running?.RuntimeStatus == "等待依赖初始化" && saved.Enabled && !snapshot.NeedsReview &&
                    running.AuthorizationFingerprint == snapshot.Fingerprint) { rows.Add(running); continue; }
                rows.Add(new LoadedPluginInfo { FilePath = path, Metadata = snapshot.Metadata, Enabled = saved.Enabled,
                    IsExecutable = Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase),
                    StartedOnce = saved.StartedOnce, GrantedPermissions = snapshot.Review.Retained,
                    ExecutionMode = snapshot.ExecutionMode, AuthorizationFingerprint = snapshot.Fingerprint,
                    RuntimeStatus = snapshot.NeedsReview ? "等待授权审核" : "未运行",
                    LoadError = snapshot.NeedsReview ? "请审核权限与运行方式后启用。" : null });
            }
            catch (Exception error) { rows.Add(new LoadedPluginInfo { FilePath = path, Enabled = saved.Enabled, LoadError = error.Message }); }
        }
        // An externally removed installation can still own a live worker. Keep its stop action reachable.
        rows.AddRange(current.Values.Where(p => _processRuntimes.ContainsKey(p.FilePath) &&
            !rows.Any(row => row.FilePath.Equals(p.FilePath, StringComparison.OrdinalIgnoreCase))));
        Plugins = rows.ToArray(); NotifyChanged();
    }
    private LoadedPluginInfo LoadOne(string filePath, PluginState state, PluginMetadata? metadata)
        => LoadIsolated(filePath, state, metadata);

    private string EnsurePluginDataDir(string id)
    {
        var path = Path.Combine(_dataDir, SafeFileName(id));
        Directory.CreateDirectory(path);
        return path;
    }
    private string RequireInstalledEntry(string path)
    {
        path = Path.GetFullPath(path);
        if (!Entries().Any(e => e.Equals(path, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("只能操作 installed 目录内已发现的插件入口。");
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("不能操作链接文件。");
        return path;
    }
    public void SetEnabled(string filePath, bool enabled) => SetEnabled(new[] { filePath }, enabled);

    public void SetEnabled(IEnumerable<string> filePaths, bool enabled)
    {
        var paths = filePaths.Distinct(StringComparer.OrdinalIgnoreCase).Select(RequireInstalledEntry).ToArray();
        try
        {
            var state = LoadState();
            // Disabling is immediate revocation, not merely a preference for next startup.
            // A failed stop prevents a misleading saved "disabled" status.
            if (!enabled) foreach (var path in paths) StopOne(path);
            foreach (var path in paths)
            {
                var key = StateKey(path);
                if (!state.TryGetValue(key, out var entry)) state[key] = entry = new PluginState();
                entry.Enabled = enabled;
            }
            WriteState(state);
            foreach (var path in paths)
            {
                var current = Plugins.FirstOrDefault(plugin => plugin.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));
                if (current != null) current.Enabled = enabled;
                else
                {
                    try
                    {
                        var snapshot = InspectAuthorization(path, state[StateKey(path)]);
                        AddStoppedRow(path, state[StateKey(path)], snapshot.Metadata, snapshot.ExecutionMode,
                            enabled ? "尚未运行" : "已禁用", snapshot.Fingerprint, snapshot.Review.Retained);
                    }
                    catch (Exception error)
                    {
                        Plugins = Plugins.Append(new LoadedPluginInfo { FilePath = path, Enabled = enabled,
                            RuntimeStatus = enabled ? "尚未运行" : "已禁用", LoadError = error.Message }).ToArray();
                    }
                }
            }
            NotifyChanged();
        }
        catch
        {
            RefreshAfterOperationFailure();
            throw;
        }
    }
    /// <summary>实际移除安装目录和状态；配置/数据保留，避免丢失用户内容。批量逐项报告。</summary>
    public IReadOnlyList<PluginOperationResult> Uninstall(IEnumerable<string> filePaths)
    {
        var results = new List<PluginOperationResult>();
        foreach (var source in filePaths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
        {
            try
            {
                var path = RequireInstalledEntry(source);
                var parent = Path.GetDirectoryName(path)!;
                var rootEntry = parent.Equals(_installedDir, StringComparison.OrdinalIgnoreCase);
                var target = rootEntry ? path : parent;
                var entries = Entries().Where(e => e.Equals(path, StringComparison.OrdinalIgnoreCase) ||
                    (!rootEntry && Path.GetDirectoryName(e)!.Equals(parent, StringComparison.OrdinalIgnoreCase))).ToArray();
                var state = LoadState();
                foreach (var entry in entries) StopOne(entry);
                var removed = Path.Combine(_pluginsRoot, "removed", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path.GetDirectoryName(removed)!);
                if (rootEntry) File.Move(target, removed); else Directory.Move(target, removed);
                try
                {
                    foreach (var entry in entries) state.Remove(StateKey(entry));
                    WriteState(state);
                }
                catch
                {
                    if (rootEntry) File.Move(removed, target); else Directory.Move(removed, target);
                    throw;
                }
                var warning = TryDelete(removed) ? null : "已卸载；占用中的残留文件位于 Plugins/removed，关闭占用后可清理。";
                results.Add(new PluginOperationResult(source, true, warning));
            }
            catch (Exception ex) { results.Add(new PluginOperationResult(source, false, ex.Message)); }
        }
        // 只刷新清单，不重启无关插件；失败项也继续可见，可再次删除或重新加载。
        var stateNow = LoadState();
        var current = Plugins.ToDictionary(p => p.FilePath, StringComparer.OrdinalIgnoreCase);
        Plugins = Entries().OrderBy(p => p, StringComparer.OrdinalIgnoreCase).Select(path => current.TryGetValue(path, out var info)
            ? info : new LoadedPluginInfo { FilePath = path, Enabled = stateNow.TryGetValue(StateKey(path), out var s) ? s.Enabled : true,
                IsExecutable = Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) }).ToArray();
        NotifyChanged();
        return results;
    }
    private void StopOne(string path, bool shuttingDown = false)
    {
        foreach (var dependent in Plugins.Where(p => p.RequiredDependencyPaths.Contains(path, StringComparer.OrdinalIgnoreCase)).Reverse().ToArray())
        {
            StopOne(dependent.FilePath, shuttingDown);
            if (shuttingDown) continue;
            // Keep dependent installations visible after revocation or failed initialization.
            Plugins = Plugins.Append(new LoadedPluginInfo { FilePath = dependent.FilePath, Metadata = dependent.Metadata,
                IsExecutable = dependent.IsExecutable, Enabled = dependent.Enabled, StartedOnce = dependent.StartedOnce,
                GrantedPermissions = dependent.GrantedPermissions, ExecutionMode = dependent.ExecutionMode,
                AuthorizationFingerprint = dependent.AuthorizationFingerprint, RuntimeStatus = "依赖已停止",
                LoadError = "必需依赖已停止，请先恢复依赖，再重新加载此插件。",
                RequiredDependencyPaths = dependent.RequiredDependencyPaths }).ToArray();
        }
        var p = Plugins.FirstOrDefault(p => p.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (_exeSessions.Remove(path, out var session)) session.Dispose();
        StopProcessRuntime(path); // privileged workers acknowledge an empty job; never assume Kill is permitted.

        if (p?.Context != null) p.Context.AuthorizationChanged -= NotifyChanged;
        try { p?.Context?.Dispose(); } catch (Exception ex) { _logSink($"[PluginManager] 清理扩展失败：{ex.Message}"); }
        ReleaseProcessRuntime(path);
        if (p?.Metadata != null) _activePluginIds.Remove(SafeFileName(p.Metadata.InstanceId));
        if (p?.Context != null) PluginEventHub.Publish(new PluginPeerUnavailable(p.Context.PluginId));
        Plugins = Plugins.Where(p => !p.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase)).ToArray();
    }
    public void ShutdownAll()
    {
        foreach (var p in Plugins.Reverse().ToArray())
            try { StopOne(p.FilePath, shuttingDown: true); } catch (Exception ex) { _logSink($"[PluginManager] 停止失败：{ex.Message}"); }
        foreach (var path in _processRuntimes.Keys.ToArray()) ReleaseProcessRuntime(path);
        if (Plugins.Count > 0) throw new IOException("有插件进程无法停止，请结束该进程后重试。");
        _activePluginIds.Clear();
    }
    private bool TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
            else if (File.Exists(path)) File.Delete(path);
            return true;
        }
        catch (Exception ex) { _logSink($"[PluginManager] 清理 {path} 失败：{ex.Message}"); return false; }
    }
    private Dictionary<string, PluginState> LoadState()
    {
        if (!File.Exists(_stateFilePath)) return new(StringComparer.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(File.ReadAllText(_stateFilePath));
        var state = new Dictionary<string, PluginState>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in doc.RootElement.EnumerateObject()) state[entry.Name] = entry.Value.ValueKind switch
        {
            JsonValueKind.True => new PluginState(),
            JsonValueKind.False => new PluginState { Enabled = false },
            JsonValueKind.Object => entry.Value.Deserialize<PluginState>() ?? new PluginState(),
            _ => throw new InvalidDataException("插件状态格式无效。")
        };
        return state;
    }
    private void WriteState(Dictionary<string, PluginState> state)
    {
        var temporary = _stateFilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, state, new JsonSerializerOptions { WriteIndented = true });
                output.Flush(true);
            }
            File.Move(temporary, _stateFilePath, true);
        }
        finally { TryDelete(temporary); }
    }
    private void RefreshAfterOperationFailure()
    {
        // Stopping has already revoked OS-level execution. Reload only disk state
        // for a retryable row; never restart old grants after a failed save.
        try { RefreshCatalog(); }
        catch (Exception error) { _logSink("[PluginManager] 刷新失败操作后的状态：" + error.Message); }
    }
    private void NotifyChanged()
    {
        if (Changed == null) return;
        foreach (Action handler in Changed.GetInvocationList())
            try { handler(); } catch (Exception ex) { _logSink($"[PluginManager] 刷新列表失败：{ex.Message}"); }
    }
}
