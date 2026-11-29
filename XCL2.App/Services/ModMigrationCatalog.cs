using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace XCL2.App.Services;

/// <summary>Official hash/project APIs; never searches by a local filename or invents CDN links.</summary>
public sealed class ModMigrationCatalog : IModMigrationCatalog, IDisposable
{
    private readonly HttpClient _public = LauncherHttpClientFactory.Create(TimeSpan.FromMinutes(5));
    private readonly HttpClient _curse = CurseForgeApiTransport.CreateClient();
    private readonly CurseForgeKeyService _keys = new();
    public ModMigrationCatalog() => _public.DefaultRequestHeaders.UserAgent.ParseAdd("XCL2-Launcher/1.0 (+https://github.com/xztx127-craft/xcl2)");

    public async Task<ModMigrationArtifact?> IdentifyAsync(string path, string sha512, string sha1, CancellationToken ct)
    {
        // https://docs.modrinth.com/api/operations/versionfromhash/
        using var response = await _public.GetAsync("https://api.modrinth.com/v2/version_file/" + sha512 + "?algorithm=sha512", HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.IsSuccessStatusCode)
        {
            using var document = JsonDocument.Parse(await ReadLimitedAsync(response.Content, ct));
            var artifact = FromModrinth(document.RootElement, preferredHash: sha512);
            if (artifact != null && artifact.Hashes.GetValueOrDefault("sha512")?.Equals(sha512, StringComparison.OrdinalIgnoreCase) == true) return artifact;
        }
        else if (response.StatusCode != HttpStatusCode.NotFound) response.EnsureSuccessStatusCode();
        var key = _keys.TryGetKey(); if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl)) return null;
        // Fingerprint is only a lookup hint: the returned SHA-1 must ALSO match the complete bytes.
        var fingerprint = await FingerprintAsync(path, ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.curseforge.com/v1/fingerprints/432")
        { Content = JsonContent.Create(new { fingerprints = new[] { fingerprint } }) };
        request.Headers.Add("x-api-key", key.Trim()); request.Headers.UserAgent.ParseAdd("XCL2-Launcher/1.0");
        using var cfResponse = await _curse.SendAsync(request, ct); // this client rejects automatic redirects
        cfResponse.EnsureSuccessStatusCode();
        using var cf = JsonDocument.Parse(await ReadLimitedAsync(cfResponse.Content, ct));
        if (!cf.RootElement.TryGetProperty("data", out var data) || !data.TryGetProperty("exactMatches", out var matches)) return null;
        var verified = new List<ModMigrationArtifact>();
        foreach (var match in matches.EnumerateArray().Take(128))
        {
            if (!match.TryGetProperty("file", out var file)) continue;
            var artifact = FromCurseForge(file);
            if (artifact != null && artifact.Hashes.GetValueOrDefault("sha1")?.Equals(sha1, StringComparison.OrdinalIgnoreCase) == true) verified.Add(artifact);
        }
        return verified.Select(v => v.ProjectId).Distinct(StringComparer.Ordinal).Count() == 1 ? verified.FirstOrDefault() : null;
    }

    public async Task<IReadOnlyList<ModMigrationArtifact>> GetCandidatesAsync(string provider, string projectId, ModMigrationRequest target, CancellationToken ct)
    {
        if (provider == "modrinth")
        {
            var url = "https://api.modrinth.com/v2/project/" + Uri.EscapeDataString(projectId) + "/version?game_versions="
                + Uri.EscapeDataString(JsonSerializer.Serialize(new[] { target.MinecraftVersion })) + "&loaders="
                + Uri.EscapeDataString(JsonSerializer.Serialize(new[] { ModMigrationCompatibility.NormalizeLoader(target.Loader) }));
            using var response = await _public.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct); response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await ReadLimitedAsync(response.Content, ct));
            return document.RootElement.EnumerateArray().Where(v => Text(v, "version_type") == "release").Take(100)
                .Select(v => FromModrinth(v, projectId)).OfType<ModMigrationArtifact>()
                .Where(v => ModMigrationCompatibility.MatchesPlatform(v, target)).ToArray();
        }
        if (provider != "curseforge" || !int.TryParse(projectId, out var id) || id <= 0) return Array.Empty<ModMigrationArtifact>();
        var key = _keys.TryGetKey() ?? throw new CurseForgeKeyMissingException();
        var result = new List<ModMigrationArtifact>();
        for (var page = 0; page < 4; page++)
        {
            var url = $"https://api.curseforge.com/v1/mods/{id}/files?gameVersion={Uri.EscapeDataString(target.MinecraftVersion)}&pageSize=50&index={page * 50}";
            using var document = JsonDocument.Parse(await CurseForgeApiTransport.GetStringAsync(_curse, url, key, ct));
            var data = document.RootElement.GetProperty("data");
            foreach (var file in data.EnumerateArray())
            {
                if (file.TryGetProperty("releaseType", out var release) && release.GetInt32() != 1) continue;
                var artifact = FromCurseForge(file, projectId);
                if (artifact != null && ModMigrationCompatibility.MatchesPlatform(artifact, target)) result.Add(artifact);
            }
            if (data.GetArrayLength() < 50) break;
        }
        return result;
    }

    public async Task<ModMigrationArtifact?> GetVersionAsync(string provider, string projectId, string versionId, CancellationToken ct)
    {
        if (provider == "modrinth")
        {
            using var response = await _public.GetAsync("https://api.modrinth.com/v2/version/" + Uri.EscapeDataString(versionId), HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode(); using var doc = JsonDocument.Parse(await ReadLimitedAsync(response.Content, ct));
            var artifact = FromModrinth(doc.RootElement);
            return artifact != null && (projectId.Length == 0 || artifact.ProjectId == projectId) ? artifact : null;
        }
        if (provider != "curseforge" || !int.TryParse(projectId, out var project) || !int.TryParse(versionId, out var fileId)) return null;
        var key = _keys.TryGetKey() ?? throw new CurseForgeKeyMissingException();
        using var cf = JsonDocument.Parse(await CurseForgeApiTransport.GetStringAsync(_curse,
            $"https://api.curseforge.com/v1/mods/{project}/files/{fileId}", key, ct));
        return FromCurseForge(cf.RootElement.GetProperty("data"), projectId);
    }

    public async Task DownloadAsync(ModMigrationArtifact artifact, string destination, CancellationToken ct)
    {
        if (!Uri.TryCreate(artifact.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0)
            throw new InvalidDataException("发布者没有提供可用的 HTTPS 文件直链。");
        if (artifact.Size <= 0 || artifact.Size > 256 * 1048576L) throw new InvalidDataException("文件大小未知或超过迁移检查上限。");
        bool created = false;
        try
        {
            using var response = await _public.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct); response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is { } declared && declared != artifact.Size) throw new InvalidDataException("下载大小与项目声明不符。");
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
            created = true;
            var buffer = new byte[81920]; long total = 0; int read;
            while ((read = await input.ReadAsync(buffer, ct)) > 0)
            { total += read; if (total > artifact.Size) throw new InvalidDataException("下载超过项目声明大小。"); await output.WriteAsync(buffer.AsMemory(0, read), ct); }
            if (total != artifact.Size) throw new InvalidDataException("下载未完整结束。");
        }
        catch { if (created) try { File.Delete(destination); } catch { } throw; }
    }

    private static ModMigrationArtifact? FromModrinth(JsonElement value, string? knownProject = null, string? preferredHash = null)
    {
        var project = Text(value, "project_id"); if (project.Length == 0) project = knownProject ?? "";
        if (project.Length == 0 || !value.TryGetProperty("files", out var files) || files.GetArrayLength() == 0) return null;
        var fileList = files.EnumerateArray().ToArray();
        var matching = preferredHash == null ? fileList.Where(f => f.TryGetProperty("primary", out var primary) && primary.ValueKind == JsonValueKind.True).ToArray()
            : fileList.Where(f => f.TryGetProperty("hashes", out var hashes) && Text(hashes, "sha512").Equals(preferredHash, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (preferredHash != null && matching.Length != 1) return null;
        var file = matching.FirstOrDefault(); if (file.ValueKind == JsonValueKind.Undefined) file = fileList[0];
        if (!Text(file, "filename").EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) return null;
        var hashesMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (file.TryGetProperty("hashes", out var hashesValue)) foreach (var hash in hashesValue.EnumerateObject())
            if (hash.Value.ValueKind == JsonValueKind.String && hash.Value.GetString() is { Length: > 0 } hashText) hashesMap[hash.Name] = hashText;
        var dependencies = new List<ModMigrationDependency>();
        if (value.TryGetProperty("dependencies", out var deps)) foreach (var dep in deps.EnumerateArray())
        {
            var type = Text(dep, "dependency_type"); if (type is not "required" and not "incompatible") continue;
            dependencies.Add(new(Text(dep, "project_id"), NullText(dep, "version_id"), type == "incompatible"));
        }
        return new("modrinth", project, Text(value, "id"), Text(value, "version_number"), Text(file, "filename"), Text(file, "url"),
            file.TryGetProperty("size", out var size) ? size.GetInt64() : 0, hashesMap, Strings(value, "game_versions"), Strings(value, "loaders"), dependencies);
    }
    private static ModMigrationArtifact? FromCurseForge(JsonElement file, string? knownProject = null)
    {
        if (file.TryGetProperty("gameId", out var game) && game.GetInt32() != 432) return null;
        if (file.TryGetProperty("isAvailable", out var available) && available.ValueKind == JsonValueKind.False) return null;
        var project = file.TryGetProperty("modId", out var mod) ? mod.GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture) : knownProject ?? "";
        if (project.Length == 0 || !Text(file, "fileName").EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) return null;
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (file.TryGetProperty("hashes", out var allHashes)) foreach (var hash in allHashes.EnumerateArray())
        { var algorithm = hash.GetProperty("algo").GetInt32(); if (algorithm == 1) hashes["sha1"] = Text(hash, "value"); }
        var dependencies = new List<ModMigrationDependency>();
        if (file.TryGetProperty("dependencies", out var deps)) foreach (var dep in deps.EnumerateArray())
        { var kind = dep.GetProperty("relationType").GetInt32(); if (kind is 3 or 5) dependencies.Add(new(dep.GetProperty("modId").GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture), Incompatible: kind == 5)); }
        var versions = Strings(file, "gameVersions");
        return new("curseforge", project, file.GetProperty("id").GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture), Text(file, "displayName"),
            Text(file, "fileName"), Text(file, "downloadUrl"), file.TryGetProperty("fileLength", out var size) ? size.GetInt64() : 0,
            hashes, versions, versions.Select(ModMigrationCompatibility.NormalizeLoader).Where(v => v is "fabric" or "quilt" or "forge" or "neoforge").ToArray(), dependencies);
    }
    private static string Text(JsonElement root, string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    private static string? NullText(JsonElement root, string key) => Text(root, key) is { Length: > 0 } text ? text : null;
    private static string[] Strings(JsonElement root, string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Array
        ? value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToArray() : Array.Empty<string>();
    private static async Task<string> ReadLimitedAsync(HttpContent content, CancellationToken ct)
    {
        await using var input = await content.ReadAsStreamAsync(ct); using var output = new MemoryStream(); var buffer = new byte[81920]; int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        { if (output.Length + read > 8 * 1048576) throw new InvalidDataException("模组平台响应过大。"); output.Write(buffer, 0, read); }
        return Encoding.UTF8.GetString(output.ToArray());
    }
    internal static async Task<uint> FingerprintAsync(string path, CancellationToken ct)
    {
        // CurseForge MurmurHash2, seed 1, excluding ASCII space/tab/CR/LF.
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        var buffer = new byte[81920]; uint length = 0; int read;
        bool Include(byte b) => b is not 9 and not 10 and not 13 and not 32;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0) for (var i = 0; i < read; i++) if (Include(buffer[i])) length++;
        stream.Position = 0; uint hash = 1 ^ length, word = 0; int count = 0;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0) for (var i = 0; i < read; i++)
        {
            var b = buffer[i]; if (!Include(b)) continue; word |= (uint)b << (count++ * 8);
            if (count != 4) continue;
            unchecked { word *= 0x5bd1e995; word ^= word >> 24; word *= 0x5bd1e995; hash = hash * 0x5bd1e995 ^ word; }
            word = 0; count = 0;
        }
        unchecked { if (count > 0) { hash ^= word; hash *= 0x5bd1e995; } hash ^= hash >> 13; hash *= 0x5bd1e995; hash ^= hash >> 15; }
        return hash;
    }
    public void Dispose() { _public.Dispose(); _curse.Dispose(); }
}
