using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace XCL2.App.Services;

/// <summary>Plans into a private cache. Applying never deletes source mods; unknown originals are copied and verified before publication.</summary>
public sealed partial class ModMigrationService : IDisposable
{
    private readonly IModMigrationCatalog _catalog;
    private readonly bool _ownsCatalog;
    public ModMigrationService() { _catalog = new ModMigrationCatalog(); _ownsCatalog = true; }
    public ModMigrationService(IModMigrationCatalog catalog) => _catalog = catalog;
    public void Dispose() { if (_ownsCatalog && _catalog is IDisposable disposable) disposable.Dispose(); }

    public async Task<ModMigrationPlan> PlanAsync(ModMigrationRequest request, CancellationToken ct = default)
    {
        request = ValidateRequest(request);
        var recoveryWarnings = await Task.Run(() => RecoverPending(request.TargetModsDirectory), ct);
        var cache = Path.Combine(Path.GetTempPath(), "xcl-mod-plan-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(cache);
        var plan = new ModMigrationPlan(request, cache);
        try
        {
            var sourceFiles = ListFiles(request.SourceModsDirectory);
            if (sourceFiles.Count > 2048) throw new InvalidDataException("源 mods 超过 2048 个文件，请分批人工处理。");
            foreach (var path in sourceFiles)
            {
                ct.ThrowIfCancellationRequested();
                var hashes = await HashAsync(path, ct);
                var source = new ModMigrationSource { RelativePath = Path.GetRelativePath(request.SourceModsDirectory, path), Sha512 = hashes.Sha512, Length = hashes.Length };
                plan.Sources.Add(source);
                if (Path.GetDirectoryName(source.RelativePath)?.Length > 0 || !source.RelativePath.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                { source.Reason = "禁用文件、子目录或非 JAR 文件保留供人工处理。"; continue; }
                try
                {
                    var identity = await _catalog.IdentifyAsync(path, hashes.Sha512, hashes.Sha1, ct);
                    if (identity == null || identity.Size != hashes.Length || !HashesMatch(identity, hashes))
                    { source.Reason = "平台无法按完整文件哈希确认项目身份；未按文件名猜测。"; continue; }
                    source.ProjectId = identity.Provider + ":" + identity.ProjectId;
                    var candidates = await _catalog.GetCandidatesAsync(identity.Provider, identity.ProjectId, request, ct);
                    string reason = "没有同时匹配目标 Minecraft 与加载器的正式文件。";
                    foreach (var candidate in candidates.Where(c => c.Provider == identity.Provider && c.ProjectId == identity.ProjectId
                                 && ModMigrationCompatibility.MatchesPlatform(c, request)).Take(8))
                    {
                        var nodes = new HashSet<string>(StringComparer.Ordinal);
                        try
                        {
                            await PrepareAsync(candidate, plan, nodes, new HashSet<string>(StringComparer.Ordinal), 0, ct);
                            source.Nodes.UnionWith(nodes); source.Ready = true; source.Version = candidate.Version; break;
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex) when (IsExpected(ex)) { reason = SafeReason(ex); }
                    }
                    source.Reason = source.Ready ? "平台标签和已声明的版本范围已核对；仍需启动验证。" : reason;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (IsExpected(ex)) { source.Reason = SafeReason(ex); }
            }
            ValidateGraph(plan);
            await VerifySourceAsync(plan, ct);
            plan.TargetSnapshot = await SnapshotAsync(request.TargetModsDirectory, ct);
            plan.Items = plan.Sources.Select(s => new ModMigrationItem(s.RelativePath, s.ProjectId, s.Version,
                s.Ready ? ModMigrationAction.Replace : ModMigrationAction.Retain, s.Reason, Math.Max(0, s.Nodes.Count - 1))).ToArray();
            plan.Warnings = recoveryWarnings.Concat(new[] { "兼容检查覆盖平台标签、可解析的元数据和必需依赖；不能保证模组组合实际运行。",
                "未知范围、冲突声明、无法验证的运行时版本和未识别文件将保留供人工处理。原源目录不会由此服务删除。" }).ToArray();
            return plan;
        }
        catch { plan.Dispose(); throw; }
    }

    private async Task PrepareAsync(ModMigrationArtifact artifact, ModMigrationPlan plan, HashSet<string> nodes,
        HashSet<string> visiting, int depth, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (depth > 16 || nodes.Count >= 256 || plan.Prepared.Count >= 512) throw new InvalidDataException("必需依赖图超过检查上限，需人工处理。");
        if (!ModMigrationCompatibility.MatchesPlatform(artifact, plan.Request)) throw new InvalidDataException("必需依赖不匹配目标 Minecraft 或加载器。");
        ValidateArtifact(artifact);
        if (artifact.Dependencies.Any(d => d.Incompatible && d.ProjectId.Length == 0))
            throw new InvalidDataException("平台不兼容关系缺少可核实的项目 ID，需要人工核对。");
        var key = NodeKey(artifact);
        if (nodes.Contains(key) || !visiting.Add(key)) return;
        try
        {
            if (!plan.Prepared.TryGetValue(key, out var prepared))
            {
                if (++plan.DownloadChecks > 512) throw new InvalidDataException("候选下载检查已达上限，剩余项目需人工处理。");
                var file = Path.Combine(plan.CacheDirectory, Guid.NewGuid().ToString("N") + ".jar");
                try
                {
                    await _catalog.DownloadAsync(artifact, file, ct);
                    var hashes = await HashAsync(file, ct);
                    if (hashes.Length != artifact.Size || !HashesMatch(artifact, hashes)) throw new InvalidDataException("下载文件的大小或哈希与平台声明不符。");
                    var modules = ModMigrationCompatibility.Read(file, plan.Request, ct);
                    foreach (var module in modules)
                        if (ModMigrationCompatibility.RuntimeProblem(module, plan.Request) is { } problem) throw new InvalidDataException(problem);
                    prepared = new(artifact, file, hashes.Sha512, modules); plan.Prepared.Add(key, prepared);
                }
                catch { try { File.Delete(file); } catch { } throw; }
            }
            nodes.Add(key);
            foreach (var dependency in artifact.Dependencies.Where(d => !d.Incompatible))
            {
                if (dependency.ProjectId.Length == 0 && string.IsNullOrEmpty(dependency.VersionId)) throw new InvalidDataException("平台必需依赖仅有文件名，无法确认项目身份。");
                IReadOnlyList<ModMigrationArtifact> candidates;
                if (dependency.VersionId is { Length: > 0 } versionId)
                {
                    var exact = await _catalog.GetVersionAsync(artifact.Provider, dependency.ProjectId, versionId, ct);
                    candidates = exact != null && exact.VersionId == versionId && (dependency.ProjectId.Length == 0 || exact.ProjectId == dependency.ProjectId)
                        ? new[] { exact } : Array.Empty<ModMigrationArtifact>();
                }
                else candidates = await _catalog.GetCandidatesAsync(artifact.Provider, dependency.ProjectId, plan.Request, ct);
                bool resolved = false;
                foreach (var candidate in candidates.Where(c => c.Provider == artifact.Provider
                             && (dependency.ProjectId.Length == 0 || c.ProjectId == dependency.ProjectId)
                             && ModMigrationCompatibility.MatchesPlatform(c, plan.Request)).Take(8))
                {
                    var branch = new HashSet<string>(nodes, StringComparer.Ordinal);
                    try
                    {
                        await PrepareAsync(candidate, plan, branch, visiting, depth + 1, ct);
                        var available = branch.SelectMany(k => plan.Prepared[k].Modules).ToArray();
                        foreach (var requirement in prepared.Modules.SelectMany(m => m.Requires).Where(d => !ModMigrationCompatibility.IsRuntime(d.Id)))
                        {
                            var providers = available.Where(m => m.Id == requirement.Id || m.Provides.Contains(requirement.Id)).ToArray();
                            if (providers.Any(m => ModMigrationCompatibility.MatchesRange(m.Version, requirement.Range) != true))
                                throw new InvalidDataException("依赖候选不满足父模组声明范围：" + requirement.Id + " " + requirement.Range);
                        }
                        nodes.UnionWith(branch); resolved = true; break;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) when (IsExpected(ex)) { }
                }
                if (!resolved) throw new InvalidDataException("必需依赖没有可核验的兼容文件：" + dependency.ProjectId);
            }
        }
        finally { visiting.Remove(key); }
    }

    private static void ValidateGraph(ModMigrationPlan plan)
    {
        // Removing an invalid root can make another root's dependency unavailable: iterate to a fixed point.
        bool changed;
        do
        {
            changed = false;
            var nodes = plan.Sources.Where(s => s.Ready).SelectMany(s => s.Nodes).Distinct().Select(k => plan.Prepared[k]).ToArray();
            var conflictingProjects = nodes.GroupBy(n => n.Artifact.Provider + ":" + n.Artifact.ProjectId)
                .Where(g => g.Select(n => n.Artifact.VersionId).Distinct().Count() > 1).Select(g => g.Key).ToHashSet();
            var conflictingNames = nodes.GroupBy(n => n.Artifact.FileName, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Select(n => n.Sha512).Distinct().Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var modules = nodes.SelectMany(n => n.Modules.Select(m => (Node: n, Module: m))).ToArray();
            foreach (var source in plan.Sources.Where(s => s.Ready))
            {
                string? problem = null;
                foreach (var key in source.Nodes)
                {
                    var node = plan.Prepared[key];
                    if (conflictingProjects.Contains(node.Artifact.Provider + ":" + node.Artifact.ProjectId) || conflictingNames.Contains(node.Artifact.FileName))
                    { problem = "候选依赖版本或输出文件名相互冲突，未覆盖任一原件。"; break; }
                    if (node.Artifact.Dependencies.Any(d => d.Incompatible && nodes.Any(other => other.Artifact.Provider == node.Artifact.Provider
                        && other.Artifact.ProjectId == d.ProjectId && (d.VersionId == null || other.Artifact.VersionId == d.VersionId))))
                    { problem = "平台声明候选模组之间不兼容。"; break; }
                    foreach (var module in node.Modules)
                    {
                        if (modules.Where(m => m.Module.Id == module.Id).Select(m => m.Node.Sha512).Distinct().Count() > 1)
                        { problem = "模组 ID 重复，无法确认安全组合：" + module.Id; break; }
                        foreach (var dependency in module.Requires.Where(d => !ModMigrationCompatibility.IsRuntime(d.Id)))
                        {
                            var providers = modules.Where(m => m.Module.Id == dependency.Id || m.Module.Provides.Contains(dependency.Id)).ToArray();
                            if (providers.Length == 0 && dependency.Optional) continue;
                            if (providers.Length == 0 || providers.Any(p => ModMigrationCompatibility.MatchesRange(p.Module.Version, dependency.Range) != true))
                            { problem = "必需/已安装依赖的元数据范围无法满足或核实：" + dependency.Id + " " + dependency.Range; break; }
                        }
                        if (problem != null) break;
                    }
                    if (problem != null) break;
                }
                if (problem != null) { source.Ready = false; source.Reason = problem; changed = true; }
            }
        } while (changed);
    }

    private static string NodeKey(ModMigrationArtifact a) => a.Provider + ":" + a.ProjectId + ":" + a.VersionId;
    private static void ValidateArtifact(ModMigrationArtifact artifact)
    {
        if (artifact.ProjectId.Length == 0 || artifact.VersionId.Length == 0 || artifact.Size <= 0 || artifact.Size > 256 * 1048576L)
            throw new InvalidDataException("候选项目身份或文件大小无法核实。");
        if (!SafeFileName(artifact.FileName) || !artifact.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("候选文件名不可安全保存。");
        if (!artifact.Hashes.Any(h => h.Key == "sha512" && IsHash(h.Value, 128) || h.Key == "sha1" && IsHash(h.Value, 40)))
            throw new InvalidDataException("候选文件未提供可验证的 SHA-512/SHA-1。");
    }
    private static bool SafeFileName(string name) => name.Length is > 0 and <= 240 && name != "." && name != ".."
        && !name.EndsWith('.') && !name.EndsWith(' ') && !name.Any(c => char.IsControl(c) || "/\\:*?\"<>|".Contains(c))
        && !System.Text.RegularExpressions.Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static bool IsHash(string value, int length) => value.Length == length && value.All(Uri.IsHexDigit);
    private static bool HashesMatch(ModMigrationArtifact artifact, (string Sha512, string Sha1, long Length) hashes)
    {
        var checks = artifact.Hashes.Where(h => h.Key is "sha512" or "sha1").ToArray();
        return checks.Length > 0 && checks.All(h => h.Value.Equals(h.Key == "sha512" ? hashes.Sha512 : hashes.Sha1, StringComparison.OrdinalIgnoreCase));
    }
    private static bool IsExpected(Exception ex) => ex is IOException or InvalidDataException or System.Net.Http.HttpRequestException
        or JsonException or InvalidOperationException or ArgumentException or NotSupportedException or UnauthorizedAccessException
        or KeyNotFoundException or FormatException or OverflowException or System.Text.RegularExpressions.RegexMatchTimeoutException;
    private static string SafeReason(Exception ex) => ex is System.Net.Http.HttpRequestException ? "模组平台暂不可用或拒绝访问；原件保留，稍后重试。"
        : ex is UnauthorizedAccessException ? "文件访问被拒绝，原件保留。" : ex.Message;
}
