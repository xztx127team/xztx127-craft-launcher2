using System.Collections.Immutable;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using XCL2.App.Models;

namespace XCL2.App.Services.Plugins;

public sealed partial class PluginManager
{
    private PluginAuthorizationSnapshot InspectAuthorization(string path, PluginState saved)
    {
        var parent = Path.GetDirectoryName(path)!;
        var installation = ReadManifest(parent);
        var suffix = installation?.InstanceSuffix is { Length: > 0 } id ? "@" + SafeFileName(id) : "";
        var metadata = PluginManifestReader.Read(path, suffix);
        if (metadata == null)
        {
            // Reading arbitrary Id getters would execute a DLL before its sandbox exists.
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFileName(path).ToLowerInvariant())))[..24].ToLowerInvariant();
            metadata = PluginManifestReader.Legacy("legacy." + key, Path.GetFileNameWithoutExtension(path), "0.0.0")
                with { InstanceId = "legacy." + key + suffix };
        }
        var declared = metadata.Permissions;
        var payload = PluginAuthorizationPolicy.ComputePayloadFingerprint(path,
            isolatedPackage: !parent.Equals(_installedDir, StringComparison.OrdinalIgnoreCase));
        // Reuse the consented request set only if the exact binary, manifest,
        // installation identity and requested capabilities still match the receipt.
        // A scanner revision alone must not turn a prior consent into a new request.
        if (saved.AuthorizedPluginId == metadata.DeclaredId && saved.RequestedPermissions is { } prior &&
            saved.PermissionFingerprint != null && saved.PermissionFingerprint == saved.ExecutionFingerprint &&
            saved.ExecutionMode is PluginExecutionMode.Sandbox or PluginExecutionMode.DeviceUserProcess &&
            declared.All(p => prior.Contains(p, StringComparer.Ordinal)) &&
            prior.All(p => PluginPermissionNames.All.Contains(p, StringComparer.Ordinal)))
        {
            var known = metadata with { Permissions = prior.ToImmutableArray() };
            if (PluginAuthorizationPolicy.ComputeAuthorizationFingerprint(known, payload) == saved.PermissionFingerprint)
            {
                var retained = PluginAuthorizationPolicy.Review(declared, prior, prior,
                    (saved.GrantedPermissions ?? new()).Where(p => PluginExecutionPolicy.IsPermissionAvailable(p, saved.ExecutionMode)));
                return new(known, retained, saved.PermissionFingerprint, saved.ExecutionMode, false, ImmutableArray<string>.Empty)
                    { PayloadFingerprint = payload };
            }
        }
        var analysis = PluginUpgradePermissions.Analyze(path, CancellationToken.None);
        var effective = PluginAuthorizationPolicy.Review(declared, analysis.Required, Array.Empty<string>(), Array.Empty<string>());
        metadata = metadata with { Permissions = effective.Required };
        var fingerprint = PluginAuthorizationPolicy.ComputeAuthorizationFingerprint(metadata, payload);
        var approved = (saved.ExecutionMode == PluginExecutionMode.Sandbox ||
            (saved.ExecutionMode == PluginExecutionMode.DeviceUserProcess && saved.ExecutionFingerprint == fingerprint)) &&
            string.Equals(saved.PermissionFingerprint, fingerprint, StringComparison.Ordinal);
        var retainedBound = string.Equals(saved.RetainedForFingerprint, fingerprint, StringComparison.Ordinal);
        var sameIdentity = string.Equals(saved.AuthorizedPluginId, metadata.DeclaredId, StringComparison.Ordinal);
        var previous = sameIdentity ? saved.RequestedPermissions ?? new() : new List<string>();
        var mode = approved && saved.ExecutionFingerprint == fingerprint
            ? PluginExecutionPolicy.Normalize(saved.ExecutionMode) : PluginExecutionMode.Sandbox;
        var grants = sameIdentity && (approved || retainedBound) ? saved.GrantedPermissions ?? new() : new List<string>();
        var review = PluginAuthorizationPolicy.Review(declared, analysis.Required, previous,
            grants.Where(permission => PluginExecutionPolicy.IsPermissionAvailable(permission, mode)), requireSensitiveReview: !approved);
        return new(metadata, review, fingerprint, mode, !approved, analysis.Warnings)
            { PayloadFingerprint = payload };
    }

    internal PluginAuthorizationSnapshot GetAuthorizationSnapshot(string filePath)
    {
        var path = RequireInstalledEntry(filePath);
        var state = LoadState();
        return InspectAuthorization(path, state.TryGetValue(StateKey(path), out var saved) ? saved : new());
    }

    internal PluginPermissionReview GetPermissionReview(string filePath) => GetAuthorizationSnapshot(filePath).Review;
    public PluginExecutionMode GetExecutionMode(string filePath) => GetAuthorizationSnapshot(filePath).ExecutionMode;
    public ImmutableArray<string> GetGrantedPermissions(string filePath) => GetAuthorizationSnapshot(filePath).Review.Retained;

    /// <summary>A single user decision binds the complete file set, effective requests, grants and OS mode together.</summary>
    internal void SetAuthorization(string filePath, IEnumerable<string> permissions, PluginExecutionMode mode, string expectedFingerprint, bool deviceConfirmed = false)
    {
        PluginExecutionPolicy.DemandSupportedMode(mode);
        var path = RequireInstalledEntry(filePath);
        var state = LoadState();
        if (!state.TryGetValue(StateKey(path), out var saved)) state[StateKey(path)] = saved = new();
        var snapshot = InspectAuthorization(path, saved);
        if (!string.Equals(snapshot.Fingerprint, expectedFingerprint, StringComparison.Ordinal))
            throw new InvalidOperationException("审核期间插件文件或权限已改变，请重新打开授权窗口。");
        // An unchanged, already confirmed device process can have individual API
        // grants edited without losing its reviewed mode. New content/mode still needs confirmation.
        if (mode == PluginExecutionMode.DeviceUserProcess && !deviceConfirmed &&
            (snapshot.NeedsReview || snapshot.ExecutionMode != PluginExecutionMode.DeviceUserProcess))
            throw new InvalidOperationException("直接运行必须通过插件权限窗口的二次确认。");
        var granted = permissions.Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToList();
        if (granted.Any(permission => !snapshot.Review.Required.Contains(permission, StringComparer.Ordinal) ||
            !PluginExecutionPolicy.IsPermissionAvailable(permission, mode)))
            throw new ArgumentException("只能授予此插件申请且在所选运行方式下可用的权限。", nameof(permissions));
        if (!snapshot.NeedsReview && snapshot.ExecutionMode == mode &&
            granted.SequenceEqual(snapshot.Review.Retained, StringComparer.Ordinal)) return;
        // A revision event alone cannot revoke an already executing OS-level plugin.
        // Stop its process tree before saving a lower grant/mode or replacing its files.
        try
        {
            StopOne(path);
            snapshot = InspectAuthorization(path, saved);
            if (snapshot.Fingerprint != expectedFingerprint)
                throw new InvalidOperationException("插件停止期间文件已改变，未保存授权，请重新审核。");
            saved.GrantedPermissions = granted;
            saved.RequestedPermissions = snapshot.Review.Required.ToList();
            saved.AuthorizedPluginId = snapshot.Metadata.DeclaredId;
            saved.PermissionFingerprint = snapshot.Fingerprint;
            saved.RetainedForFingerprint = null;
            saved.ExecutionMode = mode;
            saved.ExecutionFingerprint = snapshot.Fingerprint;
            saved.StartedOnce = false;
            WriteState(state);
            _logSink($"[授权] {snapshot.Metadata.InstanceId} · {mode} · {string.Join(", ", granted)}");
            // Keep a stopped row available so the UI can explicitly reload this one plugin.
            AddStoppedRow(path, saved, snapshot.Metadata, mode, "授权已保存，尚未运行", snapshot.Fingerprint);
            NotifyChanged();
        }
        catch
        {
            RefreshAfterOperationFailure();
            throw;
        }
    }

    public void SetPermissions(string filePath, IEnumerable<string> permissions)
    {
        var snapshot = GetAuthorizationSnapshot(filePath);
        SetAuthorization(filePath, permissions, snapshot.ExecutionMode, snapshot.Fingerprint);
    }

    public void SetExecutionMode(string filePath, PluginExecutionMode mode)
    {
        var snapshot = GetAuthorizationSnapshot(filePath);
        SetAuthorization(filePath, snapshot.Review.Retained.Where(permission => PluginExecutionPolicy.IsPermissionAvailable(permission, mode)), mode, snapshot.Fingerprint);
    }

    private void AddStoppedRow(string path, PluginState saved, PluginMetadata metadata, PluginExecutionMode mode, string status,
        string? fingerprint, IEnumerable<string>? currentGrants = null)
    {
        var old = Plugins.FirstOrDefault(plugin => plugin.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));
        var row = new LoadedPluginInfo
        {
            FilePath = path, IsExecutable = Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase),
            Metadata = metadata, GrantedPermissions = (currentGrants ?? saved.GrantedPermissions).ToImmutableArray(), Enabled = saved.Enabled,
            StartedOnce = saved.StartedOnce, ExecutionMode = mode, RuntimeStatus = status,
            AuthorizationFingerprint = fingerprint, RequiredDependencyPaths = old?.RequiredDependencyPaths ?? ImmutableArray<string>.Empty
        };
        Plugins = Plugins.Where(plugin => !plugin.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase)).Append(row).ToArray();
    }

    /// <summary>Reload only the selected sandboxed plugin without restarting other plugin instances.</summary>
    public void Reload(string filePath) => ReloadWithFeedback(filePath, allowPending: false);

    /// <summary>Explicit batch enable may wait for already approved dependencies to finish their current initialization.</summary>
    public void QueueReload(string filePath) => ReloadWithFeedback(filePath, allowPending: true);

    private void ReloadWithFeedback(string filePath, bool allowPending)
    {
        try { ReloadCore(filePath, allowPending); }
        catch (Exception error)
        {
            // Failed dependency/API validation must leave a visible, actionable row.
            try
            {
                RefreshCatalog();
                var row = Plugins.FirstOrDefault(plugin => plugin.FilePath.Equals(Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase));
                if (row != null) { row.LoadError = error.Message; row.RuntimeStatus = "启动失败"; NotifyChanged(); }
            }
            catch (Exception refresh) { _logSink("[PluginManager] 刷新启动失败状态：" + refresh.Message); }
            throw;
        }
    }

    private void ReloadCore(string filePath, bool allowPending)
    {
        var path = RequireInstalledEntry(filePath);
        // A pending row owns no running process. Stopping it recursively would also
        // discard downstream queued plugins just when this dependency becomes ready.
        if (!Plugins.Any(plugin => plugin.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase) &&
            plugin.RuntimeStatus == "等待依赖初始化" && plugin.Context == null && plugin.RunningProcess == null))
            StopOne(path);
        var state = LoadState();
        if (!state.TryGetValue(StateKey(path), out var saved)) state[StateKey(path)] = saved = new();
        // A deliberate one-plugin start/reload is allowed even in OnceOnImport mode.
        // Only automatic ScanAndLoad honors the previous startup marker.
        saved.StartedOnce = false;
        var snapshot = InspectAuthorization(path, saved);
        if (snapshot.NeedsReview) throw new InvalidOperationException("此插件文件或申请权限已改变，请先审核权限与运行方式。");
        var validation = ValidateReload(path, state, snapshot, allowPending);
        if (validation.Waiting)
        {
            AddStoppedRow(path, saved, snapshot.Metadata, snapshot.ExecutionMode, "等待依赖初始化", snapshot.Fingerprint);
            Plugins.Single(plugin => plugin.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase)).RequiredDependencyPaths = validation.Paths;
            WriteState(state); NotifyChanged();
            return;
        }
        var info = LoadOne(path, saved, snapshot.Metadata);
        info.RequiredDependencyPaths = validation.Paths;
        Plugins = Plugins.Where(plugin => !plugin.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase)).Append(info).ToArray();
        WriteState(state); NotifyChanged();
    }

    private (ImmutableArray<string> Paths, bool Waiting) ValidateReload(string path, Dictionary<string, PluginState> state,
        PluginAuthorizationSnapshot selected, bool allowPending)
    {
        // Use the same complete installed graph as ScanAndLoad. A one-plugin reload
        // must not bypass API/launcher limits, duplicate IDs, reverse conflicts,
        // dependency cycles or the planner's primary-instance selection.
        var active = Plugins.ToDictionary(plugin => plugin.FilePath, StringComparer.OrdinalIgnoreCase);
        var ready = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var preparing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<PluginLoadCandidate>();
        foreach (var entry in Entries().OrderBy(file => file, StringComparer.OrdinalIgnoreCase))
        {
            var isSelected = entry.Equals(path, StringComparison.OrdinalIgnoreCase);
            if (!state.TryGetValue(StateKey(entry), out var saved)) state[StateKey(entry)] = saved = new();
            PluginAuthorizationSnapshot? inspected = null;
            string? error = null;
            try { inspected = isSelected ? selected : InspectAuthorization(entry, saved); }
            catch (Exception exception) { error = exception is InvalidDataException ? exception.Message : "无法读取插件清单或授权指纹。"; }
            active.TryGetValue(entry, out var runtime);
            var running = runtime?.Context != null && runtime.LoadError == null && runtime.RuntimeStatus == "运行中";
            var pending = allowPending && saved.Enabled && runtime?.Enabled == true && runtime.LoadError == null &&
                ((runtime.RuntimeStatus == "正在初始化" && runtime.Context != null) || runtime.RuntimeStatus == "等待依赖初始化");
            if (running) ready.Add(entry);
            if (pending) preparing.Add(entry);
            if (!isSelected && (running || pending) && (inspected == null || inspected.NeedsReview ||
                !string.Equals(runtime!.AuthorizationFingerprint, inspected.Fingerprint, StringComparison.Ordinal)))
                throw new InvalidOperationException("运行中的插件文件或授权已改变，不能把磁盘上的新清单当作当前进程身份。请先停止并重新审核：" +
                    (runtime?.Metadata?.Name ?? Path.GetFileName(entry)));
            var candidate = new PluginLoadCandidate
            {
                FilePath = entry, Metadata = inspected?.Metadata,
                WillRun = isSelected ? saved.Enabled && (StartPolicy == PluginLaunchMode.EachLaunch || !saved.StartedOnce) : running || pending
            };
            if (error != null) candidate.Error("InvalidManifest", error);
            if (inspected?.NeedsReview == true) candidate.Error("AuthorizationRequired", "首次启用或文件、权限变更，请先审核授权。");
            candidates.Add(candidate);
        }
        var target = PluginDependencyPlanner.Sort(candidates).Single(candidate => candidate.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (target.Errors.Count != 0)
            throw new InvalidOperationException(string.Join("\n", target.Errors.Select(error => error.SafeMessage)));
        var required = target.Dependencies.Where(pair => selected.Metadata.Dependencies.Any(dependency => dependency.Id == pair.Key && !dependency.Optional)).ToArray();
        var waiting = false;
        foreach (var dependency in required)
            if (!ready.Contains(dependency.Value.FilePath))
            {
                if (allowPending && target.WillRun && preparing.Contains(dependency.Value.FilePath)) { waiting = true; continue; }
                throw new InvalidOperationException("必需依赖尚未成功运行：" + dependency.Key + "。请先启用该依赖。");
            }
        return (required.Select(pair => pair.Value.FilePath).ToImmutableArray(), waiting);
    }
}
