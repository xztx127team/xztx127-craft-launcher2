using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace XCL2.App.Services;

internal static partial class AiMinecraftTools
{
    private static void RegisterPacks(AiToolRegistry r)
    {
        r.Add("mc_mod_formats","minecraft","检查模组 JAR 内的加载器元数据、Mixin 配置和访问转换声明。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithZip(c,a,ct,z => new { descriptors = new[]{"fabric.mod.json","quilt.mod.json","META-INF/mods.toml","META-INF/neoforge.mods.toml","mcmod.info","META-INF/accesstransformer.cfg"}.Where(n => z.GetEntry(n)!=null).ToArray(), mixinConfigs = z.Entries.Select(e => e.FullName).Where(n => n.EndsWith(".mixins.json",StringComparison.OrdinalIgnoreCase) || n.StartsWith("mixins.",StringComparison.OrdinalIgnoreCase) && n.EndsWith(".json",StringComparison.OrdinalIgnoreCase)).Take(50).Select(n => Short(n)).ToArray() }));
        r.Add("mc_fabric_metadata","minecraft","读取 Fabric 模组 JAR 的 ID、版本、侧别、入口类型与内嵌 JAR 路径。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithZipJson(c,a,ct,"fabric.mod.json",j => new { identity = Pick(j,"id","version","name","environment","schemaVersion"), entrypoints = Keys(Child(j,"entrypoints")), embeddedJars = Elements(Child(j,"jars")).Select(x => Field(x,"file")).Take(50).ToArray() }));
        r.Add("mc_fabric_dependencies","minecraft","列出 Fabric 模组 JAR 的必需依赖、推荐项、冲突项和版本约束。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithZipJson(c,a,ct,"fabric.mod.json",j => new[]{"depends","recommends","suggests","breaks","conflicts"}.ToDictionary(k => k,k => Properties(Child(j,k)).Take(100).Select(p => new { id = Short(p.Name), versions = Strings(p.Value) }).ToArray())));
        r.Add("mc_mrpack_profile","minecraft","读取 .mrpack 的目标游戏、版本、加载器依赖、文件数量及声明总大小。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithZipJson(c,a,ct,"modrinth.index.json",j => new { pack = Pick(j,"name","game","versionId","formatVersion"), dependencies = Properties(Child(j,"dependencies")).Take(60).Select(p => new { id = Short(p.Name), version = Scalar(p.Value) }).ToArray(), files = ArrayField(j,"files").Count(), declaredBytes = ArrayField(j,"files").Sum(x => (decimal)FileSize(x)) }));
        r.Add("mc_mrpack_files","minecraft","按路径检索 .mrpack 索引文件，返回大小、客户端/服务端适用性和内容哈希。","path:string query?:string offset?:int",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithZipJson(c,a,ct,"modrinth.index.json",j => Page(ArrayField(j,"files").Where(x => Matches(Field(x,"path"),Query(a))).Select(x => new { path = Field(x,"path"), size = FileSize(x), env = Pick(Child(x,"env"),"client","server"), hashes = Pick(Child(x,"hashes"),"sha1","sha512") }),a)));
        r.Add("mc_mrpack_diff","minecraft","比较两份 .mrpack 的文件索引，按路径和哈希识别新增、移除和变更。","path:string other:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithZipJson(c,a,ct,"modrinth.index.json",left => ComparePacks(left,WorkspaceZip(c.ReadPath(Arg(a,"other")),ct,z => EntryJson(z,"modrinth.index.json",ct)))));
        r.Add("mc_cursepack_profile","minecraft","读取 CurseForge 整合包 ZIP 的 Minecraft 版本、加载器和项目/文件 ID。","path:string offset?:int",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithZipJson(c,a,ct,"manifest.json",j => new { pack = Pick(j,"name","version","manifestType","manifestVersion","overrides"), minecraft = Field(Child(j,"minecraft"),"version"), loaders = Elements(Child(Child(j,"minecraft"),"modLoaders")).Take(20).Select(x => Pick(x,"id","primary")).ToArray(), files = Page(ArrayField(j,"files").Select(x => Pick(x,"projectID","fileID","required")),a) }));
        r.Add("mc_pack_format","minecraft","读取资源包或数据包 ZIP 中 pack.mcmeta 的兼容版本范围与叠加目录。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithZipJson(c,a,ct,"pack.mcmeta",j => { var p = Required(j,"pack"); return new { packFormat = Scalar(Child(p,"pack_format")), supportedFormats = FormatRange(Child(p,"supported_formats")), minFormat = FormatRange(Child(p,"min_format")), maxFormat = FormatRange(Child(p,"max_format")), overlays = Elements(Child(Child(j,"overlays"),"entries")).Take(40).Select(x => new { directory = Field(x,"directory"), formats = FormatRange(Child(x,"formats")), minFormat = FormatRange(Child(x,"min_format")), maxFormat = FormatRange(Child(x,"max_format")) }).ToArray() }; }));
        r.Add("mc_pack_namespaces","minecraft","按 assets 或 data 命名空间汇总包中资源条目和一级资源类型。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithZip(c,a,ct,z => z.Entries.Where(e => !e.FullName.EndsWith('/')).Select(e => e.FullName.Split('/',4)).Where(s => s.Length == 4 && s[0] is "assets" or "data").GroupBy(s => (root:s[0], ns:s[1])).OrderByDescending(g => g.Count()).Take(80).Select(g => new { root = g.Key.root, ns = Short(g.Key.ns), entries = g.Count(), types = g.Select(s => Short(s[2])).Distinct().Take(40).ToArray() }).ToArray()));
        r.Add("mc_pack_language_search","minecraft","在包内指定的 assets/.../lang/*.json 中按键名或翻译内容检索。","path:string entry:string query:string offset?:int",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithZip(c,a,ct,z => { var entry = Arg(a,"entry"); var parts = entry.Split('/');
                if (parts.Length != 4 || parts[0] != "assets" || parts[2] != "lang" || !parts[3].EndsWith(".json",StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("entry 应为 assets/<命名空间>/lang/<语言>.json。");
                return Page(Properties(EntryJson(z,entry,ct)).Where(p => Matches(p.Name,Query(a)) || p.Value.ValueKind == JsonValueKind.String && Matches(p.Value.GetString()!,Query(a))).Select(p => new { key = Short(p.Name), value = Scalar(p.Value) }),a); }));
    }

    private static long FileSize(JsonElement e) => Child(e,"fileSize") is { ValueKind: JsonValueKind.Number } size && size.TryGetInt64(out var bytes) && bytes >= 0 ? bytes : 0;
    private static object? FormatRange(JsonElement e) => e.ValueKind switch {
        JsonValueKind.Array => Elements(e).Take(8).Select(Scalar).ToArray(),
        JsonValueKind.Object => Pick(e,"min_inclusive","max_inclusive"), _ => Scalar(e)
    };
    private static string[] Strings(JsonElement e) => e.ValueKind == JsonValueKind.String ? new[]{ Short(e.GetString()) }
        : Elements(e).Where(x => x.ValueKind == JsonValueKind.String).Take(30).Select(x => Short(x.GetString())).ToArray();

    private static object ComparePacks(JsonElement left, JsonElement right)
    {
        Dictionary<string,string> Index(JsonElement j) => ArrayField(j,"files").ToDictionary(x => Required(x,"path").GetString() ?? throw new InvalidDataException("整合包缺少文件路径。"),
            x => { var hashes = Child(x,"hashes"); return Field(hashes,"sha512") is { Length: > 0 } hash ? hash : Field(hashes,"sha1"); }, StringComparer.Ordinal);
        var first = Index(left); var second = Index(right);
        var changed = second.Where(x => first.TryGetValue(x.Key,out var old) && !string.Equals(old,x.Value,StringComparison.OrdinalIgnoreCase)).Select(x => x.Key).Order(StringComparer.Ordinal).ToArray();
        return new { paths = SetDiff(first.Keys,second.Keys), changedCount = changed.Length, changed = changed.Take(50).Select(p => Short(p)).ToArray() };
    }
    private static AiToolResult WithZip(AiToolContext c,JsonElement a,CancellationToken ct,Func<ZipArchive,object> fn)
        => AiToolResult.Json(WorkspaceZip(c.ReadPath(Arg(a,"path")),ct,fn));
    private static AiToolResult WithZipJson(AiToolContext c,JsonElement a,CancellationToken ct,string entry,Func<JsonElement,object> fn)
        => WithZip(c,a,ct,z => fn(EntryJson(z,entry,ct)));

    private static T WorkspaceZip<T>(string path, CancellationToken ct, Func<ZipArchive, T> fn)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 512L * 1024 * 1024)
            throw new InvalidDataException("工具支持 512 MiB 以内的 ZIP/JAR。");
        using var zip = AiBoundedArchive.Open(stream, 24000, ct);
        return fn(zip);
    }

    private static JsonElement EntryJson(ZipArchive z,string name,CancellationToken ct)
    {
        var matches = z.Entries.Where(e => e.FullName == name).Take(2).ToArray();
        if (matches.Length != 1) throw new InvalidDataException("包内缺少所选清单或存在同名条目。");
        if (matches[0].Length > 4*1024*1024 || matches[0].CompressedLength > 4*1024*1024) throw new InvalidDataException("包内清单超过 4 MiB。");
        using var stream = matches[0].Open();
        return ParseJson(ReadLimited(stream,4*1024*1024,ct));
    }
}

/// <summary>Validates central-directory bounds before ZipArchive materializes the directory.
/// The archive takes ownership of the stream, including on validation failure.</summary>
internal static class AiBoundedArchive
{
    internal static ZipArchive Open(FileStream stream, int maxMembers, CancellationToken ct = default)
    {
        try
        {
            VerifyDirectory(stream, maxMembers, ct);
            return new ZipArchive(stream, ZipArchiveMode.Read);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static void VerifyDirectory(FileStream stream, int maxMembers, CancellationToken ct)
    {
        var tail = new byte[(int)Math.Min(stream.Length,65535+22)];
        stream.Position = stream.Length - tail.Length;
        stream.ReadExactly(tail);
        bool found = false;
        for (int i = tail.Length - 22; i >= 0; i--)
        {
            var end = tail.AsSpan(i);
            if (BinaryPrimitives.ReadUInt32LittleEndian(end) != 0x06054b50) continue;
            // ZipArchive searches backwards for the first signature. An embedded
            // signature in the comment cannot be interpreted as an alternative end record.
            if (i + 22 + BinaryPrimitives.ReadUInt16LittleEndian(end[20..]) != tail.Length)
                throw new InvalidDataException("ZIP 目录结尾损坏或注释含有歧义标记。");
            int members = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
            uint directorySize = BinaryPrimitives.ReadUInt32LittleEndian(end[12..]);
            uint directoryStart = BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(end[4..]) != 0 || members != BinaryPrimitives.ReadUInt16LittleEndian(end[8..]) ||
                members > maxMembers || directorySize > 4*1024*1024 || (long)directoryStart + directorySize != stream.Length - tail.Length + i)
                throw new InvalidDataException("ZIP 目录过大、分卷或格式不受支持。");
            // Reject inconsistencies before ZipArchive's central-directory walk can allocate
            // from untrusted variable-length names or read beyond our directory cap.
            stream.Position = directoryStart;
            var header = new byte[46];
            for (int j = 0; j < members; j++)
            {
                ct.ThrowIfCancellationRequested(); stream.ReadExactly(header);
                if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 0x02014b50) throw new InvalidDataException("ZIP 目录项无效。");
                int extra = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(28)) + BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(30)) + BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(32));
                stream.Position += extra;
                if (stream.Position > (long)directoryStart + directorySize) throw new InvalidDataException("ZIP 目录项越界。");
            }
            if (stream.Position != (long)directoryStart + directorySize) throw new InvalidDataException("ZIP 目录长度无效。");
            found = true; break;
        }
        if (!found) throw new InvalidDataException("找不到 ZIP 目录。");
        stream.Position = 0;
    }
}
