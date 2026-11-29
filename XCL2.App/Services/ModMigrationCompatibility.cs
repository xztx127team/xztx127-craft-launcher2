using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XCL2.App.Services;

/// <summary>Conservative descriptor checks: unsupported syntax remains a manual decision.</summary>
public static class ModMigrationCompatibility
{
    private static readonly Regex Numeric = new(@"^\d+(?:\.\d+){0,3}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    public static string NormalizeLoader(string value) => value.Trim().ToLowerInvariant() switch
    { "neo-forge" or "neo_forge" => "neoforge", var loader => loader };
    public static bool MatchesPlatform(ModMigrationArtifact artifact, ModMigrationRequest target) =>
        artifact.MinecraftVersions.Contains(target.MinecraftVersion, StringComparer.OrdinalIgnoreCase)
        && artifact.Loaders.Contains(NormalizeLoader(target.Loader), StringComparer.OrdinalIgnoreCase);

    public static bool? MatchesRange(string version, string range)
    {
        range = range.Trim(); version = version.Trim();
        if (range == "*") return true;
        if (range.Length == 0 || version.Length == 0) return null;
        if (!IsConcreteVersion(version)) return null;
        if (range == version || range == "=" + version) return true;
        // SemVer build metadata does not order numeric versions. Keep prerelease
        // qualifiers unknown, and never replace a full Java version with its major.
        var plus = version.IndexOf('+');
        if (plus > 0 && Numeric.IsMatch(version[..plus]))
        {
            // Maven qualifier ordering differs from SemVer build metadata.
            if (range.StartsWith('[') || range.StartsWith('(')) return null;
            version = version[..plus];
        }
        if (!TryVersion(version, out var actual)) return null;
        if ((range.StartsWith('[') || range.StartsWith('(')) && (range.EndsWith(']') || range.EndsWith(')')))
        {
            var bounds = range[1..^1].Split(',');
            if (bounds.Length == 1 && range[0] == '[' && range[^1] == ']' && TryVersion(bounds[0], out var exact)) return actual.CompareTo(exact) == 0;
            if (bounds.Length != 2) return null;
            var lower = bounds[0].Trim(); var upper = bounds[1].Trim();
            if (lower.Length == 0 && upper.Length == 0) return null;
            if (lower.Length > 0)
            {
                if (!TryVersion(lower, out var min)) return null;
                if (actual < min || (actual == min && range[0] == '(')) return false;
            }
            if (upper.Length > 0)
            {
                if (!TryVersion(upper, out var max)) return null;
                if (actual > max || (actual == max && range[^1] == ')')) return false;
            }
            return true;
        }
        bool unknown = false;
        foreach (var alternative in range.Split("||", StringSplitOptions.TrimEntries))
        {
            bool known = true, matchAll = true;
            var tokens = alternative.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) { unknown = true; continue; }
            foreach (var token in tokens)
            {
                var match = Regex.Match(token, @"^(?<op>>=|<=|>|<|=|\^|~)?(?<v>\d+(?:\.\d+){0,3})(?<wild>\.[xX*])?$", RegexOptions.None, TimeSpan.FromSeconds(1));
                if (!match.Success || !TryVersion(match.Groups["v"].Value, out var required)) { known = false; continue; }
                var op = match.Groups["op"].Value; var components = match.Groups["v"].Value.Split('.').Length;
                if (match.Groups["wild"].Success)
                {
                    if (op.Length > 0) { known = false; continue; }
                    matchAll &= actual.Major == required.Major && (components < 2 || actual.Minor == required.Minor)
                        && (components < 3 || actual.Build == required.Build) && (components < 4 || actual.Revision == required.Revision);
                }
                else if (op is "^" or "~")
                {
                    if (components > 3) { known = false; continue; }
                    // Stable numeric SemVer only; prerelease and exotic predicates remain unknown.
                    Version limit = op == "~" ? (components == 1 ? new(required.Major + 1, 0, 0, 0) : new(required.Major, required.Minor + 1, 0, 0))
                        : required.Major > 0 ? new(required.Major + 1, 0, 0, 0)
                        : required.Minor > 0 ? new(0, required.Minor + 1, 0, 0) : new(0, 0, required.Build + 1, 0);
                    matchAll &= actual >= required && actual < limit;
                }
                else matchAll &= op switch { ">=" => actual >= required, "<=" => actual <= required, ">" => actual > required, "<" => actual < required, _ => actual == required };
            }
            if (known && matchAll) return true;
            if (!known && matchAll) unknown = true;
        }
        return unknown ? null : false;
    }
    private static bool TryVersion(string text, out Version value)
    {
        value = new(0, 0, 0, 0);
        if (!Numeric.IsMatch(text.Trim())) return false;
        var parts = text.Trim().Split('.'); var numbers = new int[4];
        for (var i = 0; i < parts.Length; i++) if (!int.TryParse(parts[i], out numbers[i]) || numbers[i] > 1000000) return false;
        value = new(numbers[0], numbers[1], numbers[2], numbers[3]); return true;
    }
    internal static bool IsConcreteVersion(string value) => Regex.IsMatch(value,
        @"^[0-9A-Za-z][0-9A-Za-z.+_-]{0,100}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    internal static IReadOnlyList<ModMigrationModule> Read(string path, ModMigrationRequest target, CancellationToken ct)
    {
        using var zip = ZipFile.OpenRead(path); long nestedBytes = 0;
        return ReadArchive(zip, NormalizeLoader(target.Loader), 0, ref nestedBytes, ct);
    }
    private static List<ModMigrationModule> ReadArchive(ZipArchive zip, string loader, int depth, ref long nestedBytes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (depth > 4) throw new InvalidDataException("内嵌模组层级超过安全检查上限。");
        if (zip.Entries.Count > 8192 || zip.Entries.GroupBy(e => e.FullName, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
            throw new InvalidDataException("归档条目过多或存在重复/大小写歧义的条目，不能确认加载器实际读取的元数据。");
        var result = new List<ModMigrationModule>();
        var descriptor = loader switch { "fabric" => "fabric.mod.json", "quilt" => "quilt.mod.json", "neoforge" => "META-INF/neoforge.mods.toml", "forge" => "META-INF/mods.toml", _ => "" };
        var text = ReadText(zip, descriptor);
        if (text == null) throw new InvalidDataException("未找到与目标加载器对应的可核验元数据。");
        if (descriptor.EndsWith(".json", StringComparison.Ordinal))
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement; var module = loader == "quilt" ? root.GetProperty("quilt_loader") : root;
            var review = new List<string>(); var requirements = new List<ModMigrationRequirement>(); var provides = new List<string>();
            if (!root.TryGetProperty(loader == "quilt" ? "schema_version" : "schemaVersion", out var schema)
                || schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var schemaVersion) || schemaVersion != 1)
                review.Add("元数据 schema 版本尚未支持完整核验。");
            if (root.TryGetProperty("environment", out var environment)
                && (environment.ValueKind != JsonValueKind.String || environment.GetString() is not "*" and not "client"))
                review.Add("文件声明为服务端环境或包含未知环境条件，不能确认客户端兼容。");
            if (root.TryGetProperty("minecraft", out var minecraft) && minecraft.ValueKind == JsonValueKind.Object
                && minecraft.TryGetProperty("environment", out var quiltEnvironment)
                && (quiltEnvironment.ValueKind != JsonValueKind.String || quiltEnvironment.GetString() is not "*" and not "client"))
                review.Add("Quilt 文件声明的运行环境不能确认适用于客户端。");
            if (loader == "quilt" && (root.TryGetProperty("jars", out _) || module.TryGetProperty("jars", out _)))
                review.Add("Quilt 内嵌 JAR 声明尚不能完整核实，需要人工核对。");
            if (module.TryGetProperty("depends", out var dependencies))
            {
                if (loader == "fabric" && dependencies.ValueKind == JsonValueKind.Object)
                    foreach (var dependency in dependencies.EnumerateObject()) requirements.Add(new(dependency.Name, Range(dependency.Value)));
                else if (loader == "quilt" && dependencies.ValueKind == JsonValueKind.Array)
                    foreach (var dependency in dependencies.EnumerateArray())
                    {
                        if (dependency.ValueKind != JsonValueKind.Object || String(dependency, "id").Length == 0 || dependency.TryGetProperty("unless", out _))
                        { review.Add("复杂 Quilt 依赖条件需要人工核对。"); continue; }
                        requirements.Add(new(String(dependency, "id"), dependency.TryGetProperty("versions", out var versions) ? Range(versions) : "*",
                            dependency.TryGetProperty("optional", out var optional) && optional.ValueKind == JsonValueKind.True));
                    }
                else review.Add("依赖声明格式无法核实。");
            }
            foreach (var key in new[] { "breaks", "conflicts" })
                if (module.TryGetProperty(key, out var conflict) && conflict.ToString() is not "{}" and not "[]") review.Add("包含冲突声明，需要人工核对组合。" + key);
            if (module.TryGetProperty("provides", out var aliases) && aliases.ValueKind == JsonValueKind.Array)
                foreach (var alias in aliases.EnumerateArray())
                    if (alias.ValueKind == JsonValueKind.String) provides.Add(alias.GetString()!); else review.Add("复杂 provides 声明需要人工核对。");
            var id = String(module, "id"); if (id.Length == 0) throw new InvalidDataException("模组元数据缺少 ID。");
            result.Add(new(id, String(module, "version"), requirements, provides, review));
            if (loader == "fabric" && root.TryGetProperty("jars", out var jars))
            {
                if (jars.ValueKind != JsonValueKind.Array || jars.GetArrayLength() > 128) throw new InvalidDataException("内嵌模组清单无法核实。");
                foreach (var jar in jars.EnumerateArray())
                {
                    var name = String(jar, "file"); var entry = zip.GetEntry(name) ?? throw new InvalidDataException("声明的内嵌模组不存在。");
                    nestedBytes += entry.Length;
                    if (entry.Length > 16 * 1048576 || nestedBytes > 64 * 1048576) throw new InvalidDataException("内嵌模组超出检查容量。");
                    using var input = entry.Open(); using var memory = new MemoryStream(); CopyBounded(input, memory, entry.Length, ct); memory.Position = 0;
                    using var nested = new ZipArchive(memory, ZipArchiveMode.Read); result.AddRange(ReadArchive(nested, loader, depth + 1, ref nestedBytes, ct));
                }
            }
        }
        else
        {
            text = MaskTomlMultilineStrings(text);
            var sections = Regex.Split(text, @"(?m)^\s*\[\[(?<section>[^\]]+)\]\]\s*(?:#.*)?$", RegexOptions.None, TimeSpan.FromSeconds(1));
            var header = TomlValues(sections[0]); var modules = new Dictionary<string, (string Version, List<ModMigrationRequirement> Requirements)>();
            var review = new List<string>();
            if (header.GetValueOrDefault("modLoader") is not "javafml" and not "lowcodefml") review.Add("语言加载器无法自动核实。");
            if (loader == "neoforge" && header.GetValueOrDefault("modLoader") == "lowcodefml") review.Add("NeoForge lowcodefml 的独立语言版本尚未核实。");
            if (Regex.IsMatch(text, "(?m)^\\s*(?:\\[(?!\\[)[^\\]\\r\\n]*features[^\\]\\r\\n]*\\]|[\"']?features[\"']?\\s*\\.)", RegexOptions.None, TimeSpan.FromSeconds(1)))
                review.Add("表格式 features 环境约束尚未完整核实。");
            if (HasTomlKey(text, "dependencies") || Regex.IsMatch(text, "(?m)^\\s*[\"']?dependencies[\"']?\\s*\\.", RegexOptions.None, TimeSpan.FromSeconds(1)))
                review.Add("内联或点号赋值的依赖结构尚未完整核实。");
            if (Regex.IsMatch(text, "(?m)^\\s*\\[(?!\\[)[^\\]\\r\\n]*[\"']?dependencies[\"']?[^\\]\\r\\n]*\\]", RegexOptions.None, TimeSpan.FromSeconds(1)))
                review.Add("依赖表结构无法确认为加载器要求的数组表。");
            if (!header.TryGetValue("loaderVersion", out var fmlRange))
                review.Add("语言加载器范围缺失或使用了未支持的 TOML 语法，需要人工核对。");
            else if (fmlRange.Length == 0) fmlRange = "*";
            for (var i = 1; i + 1 < sections.Length; i += 2)
            {
                var values = TomlValues(sections[i + 1]);
                if (sections[i].Trim() == "mods" && values.TryGetValue("modId", out var id))
                {
                    var requirements = new List<ModMigrationRequirement>();
                    if (HasTomlKey(sections[i + 1], "features"))
                    {
                        var feature = Regex.Match(sections[i + 1], "(?m)^\\s*features\\s*=\\s*\\{\\s*java_version\\s*=\\s*[\"'](?<range>[^\"'\\r\\n]+)[\"']\\s*\\}\\s*(?:#.*)?$", RegexOptions.None, TimeSpan.FromSeconds(1));
                        if (feature.Success) requirements.Add(new("java", feature.Groups["range"].Value));
                        else review.Add("features 硬件/软件环境约束尚未完整核实。");
                    }
                    var version = values.GetValueOrDefault("version", "");
                    if (version == "${file.jarVersion}") version = ManifestVersion(zip) ?? version;
                    if (!modules.TryAdd(id, (version, requirements))) review.Add("mods.toml 包含重复模组 ID。");
                }
            }
            for (var i = 1; i + 1 < sections.Length; i += 2)
            {
                var section = sections[i].Trim();
                if (!section.StartsWith("dependencies.", StringComparison.Ordinal))
                { if (section.Contains("dependencies", StringComparison.OrdinalIgnoreCase)) review.Add("依赖表使用了未支持的 TOML 键语法。"); continue; }
                if (!modules.TryGetValue(section[13..], out var module)) { review.Add("依赖指向未知模组 ID。"); continue; }
                var values = TomlValues(sections[i + 1]); var id = values.GetValueOrDefault("modId", "");
                var mandatory = Regex.Match(sections[i + 1], @"(?m)^\s*mandatory\s*=\s*(true|false)\s*(?:#.*)?$", RegexOptions.None, TimeSpan.FromSeconds(1));
                var type = values.GetValueOrDefault("type", "");
                if (values.GetValueOrDefault("ordering", "NONE") != "NONE" || (HasTomlKey(sections[i + 1], "ordering") && !values.ContainsKey("ordering")))
                    review.Add("依赖加载顺序约束尚未完整核实。");
                if (id.Length == 0 || (!mandatory.Success && type is not "required" and not "optional")) { review.Add("依赖类型或 ID 无法核实。"); continue; }
                var range = values.GetValueOrDefault("versionRange", HasTomlKey(sections[i + 1], "versionRange") ? "（未支持的 TOML 范围语法）" : "*");
                if (range.Length == 0) range = "*"; // An explicitly empty Maven version range means any version.
                module.Requirements.Add(new(id, range, type == "optional" || mandatory.Groups[1].Value == "false"));
            }
            if (zip.GetEntry("META-INF/jarjar/metadata.json") != null) review.Add("Jar-in-Jar 依赖需要人工核对。");
            foreach (var module in modules)
            {
                if (fmlRange != null) module.Value.Requirements.Add(new("xcl:fml", fmlRange));
                result.Add(new(module.Key, module.Value.Version, module.Value.Requirements, Array.Empty<string>(), review));
            }
            if (result.Count == 0) throw new InvalidDataException("未识别 mods.toml 中的模组 ID。");
        }
        if (result.Count > 256) throw new InvalidDataException("内嵌模块数量超过检查上限。");
        return result;
    }
    internal static string? RuntimeProblem(ModMigrationModule module, ModMigrationRequest target)
    {
        if (module.ReviewReasons.Count > 0) return string.Join("；", module.ReviewReasons);
        foreach (var dependency in module.Requires)
        {
            string? version = dependency.Id switch
            {
                "minecraft" => target.MinecraftVersion, "java" => target.JavaVersion,
                "fabricloader" when NormalizeLoader(target.Loader) == "fabric" => target.LoaderVersion,
                "quilt_loader" when NormalizeLoader(target.Loader) == "quilt" => target.LoaderVersion,
                "forge" when NormalizeLoader(target.Loader) == "forge" => target.LoaderVersion,
                "neoforge" when NormalizeLoader(target.Loader) == "neoforge" => target.LoaderVersion,
                "xcl:fml" => target.FmlVersion, _ => null
            };
            if (!IsRuntime(dependency.Id)) continue;
            if (dependency.Range == "*") continue;
            if (dependency.Optional && version == null) continue;
            if (version == null) return dependency.Id + " 运行时版本未知，不能确认范围 " + dependency.Range;
            var matches = MatchesRange(version, dependency.Range);
            if (matches != true) return dependency.Id + " " + version + (matches == false ? " 不满足 " : " 无法核实 ") + dependency.Range;
        }
        return null;
    }
    internal static bool IsRuntime(string id) => id is "minecraft" or "java" or "fabricloader" or "quilt_loader" or "forge" or "neoforge" or "xcl:fml";
    private static Dictionary<string, string> TomlValues(string text) => Regex.Matches(text,
        "(?m)^\\s*(?<key>[A-Za-z_]+)\\s*=\\s*[\"'](?<value>[^\"'\\r\\n]*)[\"']\\s*(?:#.*)?$", RegexOptions.None, TimeSpan.FromSeconds(1))
        .Cast<Match>().GroupBy(m => m.Groups["key"].Value).ToDictionary(g => g.Key, g => g.Single().Groups["value"].Value);
    private static bool HasTomlKey(string text, string key) => Regex.IsMatch(text, "(?m)^\\s*(?:" + Regex.Escape(key) + "|[\"']" + Regex.Escape(key) + "[\"'])\\s*=", RegexOptions.None, TimeSpan.FromSeconds(1));
    private static string? ManifestVersion(ZipArchive zip)
    {
        var text = ReadText(zip, "META-INF/MANIFEST.MF"); if (text == null) return null;
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); string? last = null;
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.Length == 0) break;
            if (line.StartsWith(' ') && last != null) { values[last] += line[1..]; continue; }
            var separator = line.IndexOf(": ", StringComparison.Ordinal); if (separator <= 0) return null;
            last = line[..separator]; if (!values.TryAdd(last, line[(separator + 2)..])) return null;
        }
        return values.GetValueOrDefault("Implementation-Version");
    }
    private static string MaskTomlMultilineStrings(string text)
    {
        // Descriptions may contain text that looks like dependency keys. Preserve
        // actual declaration prefixes while preventing prose from becoming rules.
        var result = text.ToCharArray(); char quote = '\0'; string? multiline = null; bool comment = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (multiline != null)
            {
                bool escaped = false;
                if (multiline[0] == '"') { int preceding = 0; for (var j = i - 1; j >= 0 && text[j] == '\\'; j--) preceding++; escaped = preceding % 2 != 0; }
                if (!escaped && i + 2 < text.Length && text.AsSpan(i, 3).SequenceEqual(multiline.AsSpan())) { i += 2; multiline = null; }
                else if (c is not '\r' and not '\n') result[i] = ' ';
                continue;
            }
            if (c is '\r' or '\n')
            { if (quote != '\0') throw new InvalidDataException("TOML 单行字符串未闭合。"); comment = false; continue; }
            if (comment) continue;
            if (quote != '\0')
            {
                if (quote == '"' && c == '\\')
                { if (i + 1 >= text.Length || text[i + 1] is '\r' or '\n') throw new InvalidDataException("TOML 转义字符串未闭合。"); i++; continue; }
                if (c == quote) quote = '\0';
                continue;
            }
            if (c == '#') { comment = true; continue; }
            if (c is not '"' and not '\'') continue;
            if (i + 2 < text.Length && text[i + 1] == c && text[i + 2] == c) { multiline = new string(c, 3); i += 2; }
            else quote = c;
        }
        if (multiline != null || quote != '\0') throw new InvalidDataException("TOML 字符串未闭合。");
        return new string(result);
    }
    private static string String(JsonElement root, string key) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    private static string Range(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() ?? ""
        : value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0 && value.EnumerateArray().All(v => v.ValueKind == JsonValueKind.String)
            ? string.Join(" || ", value.EnumerateArray().Select(v => v.GetString())) : "（无法解析）";
    private static string? ReadText(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name); if (entry == null) return null;
        if (entry.Length > 1048576) throw new InvalidDataException("元数据超过 1 MiB。");
        using var input = entry.Open(); using var memory = new MemoryStream(); CopyBounded(input, memory, 1048576, CancellationToken.None);
        return System.Text.Encoding.UTF8.GetString(memory.ToArray());
    }
    private static void CopyBounded(Stream input, Stream output, long limit, CancellationToken ct)
    {
        var buffer = new byte[81920]; long total = 0; int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        { ct.ThrowIfCancellationRequested(); total += read; if (total > limit) throw new InvalidDataException("归档条目超过声明或允许大小。"); output.Write(buffer, 0, read); }
    }
}
