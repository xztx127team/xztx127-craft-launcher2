using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XCL2.App.Services;

/// <summary>Offline inspection of explicit Minecraft files in the approved workspace.</summary>
internal static partial class AiMinecraftTools
{
    internal static void Register(AiToolRegistry r)
    {
        r.Add("mc_release_find", "minecraft", "在 Mojang 版本总清单 JSON 中按版本号片段查找发行版或快照。", "path:string query?:string offset?:int", AiToolScope.WorkspaceRead,
            (c,a,ct) => WithJson(c,a,"path",ct, root => Page(ArrayField(root,"versions").Where(x => Matches(Field(x,"id"), Query(a))).Select(x => Pick(x,"id","type","releaseTime")),a)));
        r.Add("mc_version_profile", "minecraft", "读取游戏版本 JSON 的版本号、继承关系、启动类、Java 要求与资源索引。", "path:string", AiToolScope.WorkspaceRead,
            (c,a,ct) => WithJson(c,a,"path",ct, root => new { profile = Pick(root,"id","type","inheritsFrom","mainClass","assets","releaseTime","minimumLauncherVersion"), java = Pick(Child(root,"javaVersion"),"component","majorVersion"), assetIndex = Field(Child(root,"assetIndex"),"id") }));
        r.Add("mc_version_libraries", "minecraft", "查询单个游戏版本声明的 Maven 库、规则数量及原生组件类型。", "path:string query?:string offset?:int", AiToolScope.WorkspaceRead,
            (c,a,ct) => WithJson(c,a,"path",ct, root => Page(ArrayField(root,"libraries").Where(x => Matches(Field(x,"name"),Query(a))).Select(x => new { name = Field(x,"name"), rules = Elements(Child(x,"rules")).Count(), natives = Keys(Child(x,"natives")) }),a)));
        r.Add("mc_version_downloads", "minecraft", "汇总版本清单中的客户端、服务端和映射文件大小与 SHA-1。", "path:string", AiToolScope.WorkspaceRead,
            (c,a,ct) => WithJson(c,a,"path",ct, root => Properties(Required(root,"downloads")).Select(x => new { artifact = Short(x.Name), details = Pick(x.Value,"size","sha1") }).Take(80).ToArray()));
        r.Add("mc_version_placeholders", "minecraft", "提取游戏和 JVM 参数模板引用的变量名，仅返回占位符。", "path:string", AiToolScope.WorkspaceRead,
            (c,a,ct) => WithJson(c,a,"path",ct, VersionPlaceholders));
        r.Add("mc_version_loader", "minecraft", "根据启动类和 Maven 库识别 Fabric、Quilt、Forge 或 NeoForge 的本地声明。", "path:string", AiToolScope.WorkspaceRead,
            (c,a,ct) => WithJson(c,a,"path",ct, VersionLoaders));
        r.Add("mc_asset_summary", "minecraft", "按顶层目录统计 assets/indexes 清单中的资源数量与声明字节数。", "path:string", AiToolScope.WorkspaceRead,
            (c,a,ct) => WithJson(c,a,"path",ct, AssetSummary));
        r.Add("mc_asset_search", "minecraft", "在资源索引中按逻辑路径查找对象，返回大小及有效 SHA-1 对应的本地对象路径。", "path:string query:string offset?:int", AiToolScope.WorkspaceRead,
            (c,a,ct) => WithJson(c,a,"path",ct, root => Page(Properties(Required(root,"objects")).Where(x => Matches(x.Name, Query(a))).Select(AssetObject),a)));
        r.Add("mc_library_diff", "minecraft", "比较两份游戏版本 JSON 的库坐标，列出仅存在于各版本的依赖。", "path:string other:string", AiToolScope.WorkspaceRead,
            (c,a,ct) => WithJson(c,a,"path",ct, left => { var right = ReadJson(c.ReadPath(Arg(a,"other")),ct); return SetDiff(LibraryNames(left), LibraryNames(right)); }));

        RegisterPacks(r);
        RegisterWorlds(r);
        RegisterDiagnostics(r);
    }

    private static string Short(string? value, int limit = 220)
    {
        value ??= "";
        return value.Length <= limit ? value : value[..limit] + "…";
    }

    private static string Arg(JsonElement args, string name) => args.GetProperty(name).GetString()
        ?? throw new ArgumentException("缺少参数 " + name);
    private static string Query(JsonElement args) => args.TryGetProperty("query",out var v) ? v.GetString() ?? "" : "";
    private static bool Matches(string value, string query) => value.Contains(query, StringComparison.OrdinalIgnoreCase);

    // Report total matches even when a single response is paged.
    private static object Page<T>(IEnumerable<T> values, JsonElement args)
    {
        int offset = args.TryGetProperty("offset", out var o) ? o.GetInt32() : 0;
        if (offset < 0) throw new ArgumentOutOfRangeException("offset", "offset 必须大于或等于 0。");
        var items = new List<T>();
        int total = 0;
        foreach (var value in values)
        {
            if (total++ >= offset && items.Count < 40) items.Add(value);
        }
        return new { total, offset, items, truncated = (long)offset + items.Count < total };
    }

    private static string Field(JsonElement obj, string key) => Child(obj,key) is { ValueKind: JsonValueKind.String } field
        ? Short(field.GetString()) : "";
    private static JsonElement Child(JsonElement obj,string key) => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key,out var child) ? child : default;
    private static JsonElement Required(JsonElement obj,string key) => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key,out var child) ? child : throw new InvalidDataException("清单中缺少 " + key);
    private static IEnumerable<JsonElement> ArrayField(JsonElement obj,string key)
    {
        var array = Required(obj,key);
        if (array.ValueKind != JsonValueKind.Array) throw new InvalidDataException(key + " 应为数组。");
        return array.EnumerateArray();
    }
    private static IEnumerable<JsonElement> Elements(JsonElement e) => e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : Enumerable.Empty<JsonElement>();
    private static IEnumerable<JsonProperty> Properties(JsonElement e) => e.ValueKind == JsonValueKind.Object ? e.EnumerateObject() : Enumerable.Empty<JsonProperty>();
    private static string[] Keys(JsonElement e) => Properties(e).Select(p => Short(p.Name)).Take(80).ToArray();

    private static object? Scalar(JsonElement value) => value.ValueKind switch {
        JsonValueKind.String => Short(value.GetString()),
        JsonValueKind.Number when value.TryGetInt64(out var n) => n,
        JsonValueKind.Number => Short(value.GetRawText(),70),
        JsonValueKind.True => true, JsonValueKind.False => false, _ => null
    };

    private static Dictionary<string,object?> Pick(JsonElement obj, params string[] names) => names
        .Where(name => Child(obj,name).ValueKind != JsonValueKind.Undefined)
        .ToDictionary(name => name,name => Scalar(Child(obj,name)));

    private static object SetDiff(IEnumerable<string> left, IEnumerable<string> right)
    {
        var first = left.ToHashSet(StringComparer.Ordinal);
        var second = right.ToHashSet(StringComparer.Ordinal);
        var removed = first.Except(second).Order(StringComparer.Ordinal).ToArray();
        var added = second.Except(first).Order(StringComparer.Ordinal).ToArray();
        return new { addedCount = added.Length, removedCount = removed.Length, added = added.Take(50), removed = removed.Take(50) };
    }

    private static byte[] ReadLimited(Stream stream, int limit, CancellationToken ct)
    {
        var buffer = new byte[32 * 1024];
        using var bytes = new MemoryStream();
        int count;
        while ((count = stream.Read(buffer)) != 0)
        {
            ct.ThrowIfCancellationRequested();
            if (bytes.Length + count > limit) throw new InvalidDataException($"文件内容超过 {limit} 字节上限。");
            bytes.Write(buffer,0,count);
        }
        return bytes.ToArray();
    }

    private static JsonElement ParseJson(byte[] data)
    {
        // Some manually edited manifests carry a UTF-8 BOM.
        int start = data.AsSpan().StartsWith(new byte[] { 0xef,0xbb,0xbf }) ? 3 : 0;
        using var doc = JsonDocument.Parse(data.AsMemory(start));
        return doc.RootElement.Clone();
    }
    private static JsonElement ReadJson(string path,CancellationToken ct)
    {
        using var file = File.OpenRead(path);
        return ParseJson(ReadLimited(file,8*1024*1024,ct));
    }
    private static AiToolResult WithJson(AiToolContext c,JsonElement a,string key,CancellationToken ct,Func<JsonElement,object> fn)
        => AiToolResult.Json(fn(ReadJson(c.ReadPath(Arg(a,key)),ct)));

    private static IEnumerable<string> LibraryNames(JsonElement root) => ArrayField(root,"libraries").Select(x => Field(x,"name")).Where(x => x.Length != 0);
    private static object VersionLoaders(JsonElement root)
    {
        var libraries = Elements(Child(root,"libraries")).Select(x => Field(x,"name")).ToArray();
        var detected = new Dictionary<string,string[]>();
        foreach (var (name, prefixes) in new[] {
            ("Fabric",new[]{"net.fabricmc:fabric-loader:"}), ("Quilt",new[]{"org.quiltmc:quilt-loader:"}),
            ("Forge",new[]{"net.minecraftforge:forge:","net.minecraftforge:minecraftforge:"}), ("NeoForge",new[]{"net.neoforged:neoforge:","net.neoforged:forge:"}) })
        {
            var evidence = libraries.Where(lib => prefixes.Any(p => lib.StartsWith(p,StringComparison.OrdinalIgnoreCase))).Take(12).ToList();
            var main = Field(root,"mainClass");
            if (name == "Fabric" && main.StartsWith("net.fabricmc.",StringComparison.Ordinal)
                || name == "Quilt" && main.StartsWith("org.quiltmc.",StringComparison.Ordinal)) evidence.Add(main);
            if (evidence.Count > 0) detected[name] = evidence.ToArray();
        }
        return new { detected, parent = Field(root,"inheritsFrom"), scope = "仅当前 JSON 的显式声明" };
    }
    private static object VersionPlaceholders(JsonElement root)
    {
        string[] Find(IEnumerable<string> args) => args.SelectMany(text => Regex.Matches(text,@"\$\{([A-Za-z0-9_.-]{1,100})\}")
            .Select(m => m.Groups[1].Value)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(150).ToArray();
        IEnumerable<string> Args(string name)
        {
            foreach (var item in Elements(Child(Child(root,"arguments"),name)))
            {
                var v = item.ValueKind == JsonValueKind.Object ? Child(item,"value") : item;
                if (v.ValueKind == JsonValueKind.String) yield return v.GetString()!;
                foreach (var part in Elements(v)) if (part.ValueKind == JsonValueKind.String) yield return part.GetString()!;
            }
        }
        var legacy = Child(root,"minecraftArguments");
        return new { game = Find(Args("game").Concat(legacy.ValueKind == JsonValueKind.String ? new[]{legacy.GetString()!} : Array.Empty<string>())), jvm = Find(Args("jvm")) };
    }
    private static long Size(JsonElement e) => Child(e,"size") is {ValueKind:JsonValueKind.Number} n && n.TryGetInt64(out long size) && size >= 0 ? size : 0;
    private static object AssetSummary(JsonElement root)
    {
        var groups = Properties(Required(root,"objects")).GroupBy(x => x.Name.Contains('/') ? Short(x.Name.Split('/',2)[0]) : "(root)");
        return groups.Select(g => new { prefix = g.Key, count = g.Count(), declaredBytes = g.Sum(x => (decimal)Size(x.Value)) })
            .OrderByDescending(x => x.count).Take(60).ToArray();
    }
    private static object AssetObject(JsonProperty p)
    {
        var hash = Field(p.Value,"hash");
        return new { name = Short(p.Name), size = Size(p.Value), hash, objectPath = Regex.IsMatch(hash,"^[a-f0-9]{40}$") ? $"assets/objects/{hash[..2]}/{hash}" : null };
    }
}
