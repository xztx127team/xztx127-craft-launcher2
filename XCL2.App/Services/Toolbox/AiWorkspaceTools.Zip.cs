using System.IO;
using System.IO.Compression;

namespace XCL2.App.Services;

internal static partial class AiWorkspaceTools
{
    private const int MaxZipMember = 8 * 1024 * 1024;

    private static ZipArchive ReadZip(AiToolContext c, string path, CancellationToken ct)
    {
        var stream = Open(c,path);
        try { return AiBoundedArchive.Open(stream,10000,ct); }
        catch { stream.Dispose(); throw; }
    }

    private static ZipArchiveEntry Member(ZipArchive zip, string name, int max)
    {
        var entries = zip.Entries.Where(e=>e.FullName == name && e.Name.Length != 0).Take(2).ToArray();
        if (entries.Length != 1) throw new ArgumentException("找不到指定的唯一文件成员，请核对 ZIP 内完整名称及大小写。");
        if (entries[0].Length>max) throw new IOException($"ZIP 成员解压后超过 {max} 字节。");
        return entries[0];
    }

    private static object ZipRow(ZipArchiveEntry e) => new { name = e.FullName, bytes = e.Length, compressedBytes = e.CompressedLength,
        directory = e.Name.Length == 0 };

    private static void RegisterZip(AiToolRegistry r)
    {
        r.Add("zip_statistics", "workspace", "统计 ZIP、JAR 等普通 ZIP 包的成员数、解压大小、压缩大小与最大成员。", "path:string", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            using var zip = ReadZip(c,S(a,"path"),ct);
            var files = zip.Entries.Where(e=>e.Name.Length>0).ToList();
            var largest = files.MaxBy(e=>e.Length);
            return AiToolResult.Json(new { entries = zip.Entries.Count, files = files.Count, directories = zip.Entries.Count-files.Count,
                bytes = files.Sum(e=>e.Length), compressedBytes = files.Sum(e=>e.CompressedLength),
                largest = largest == null ? null : ZipRow(largest) });
        });
        r.Add("zip_list_entries", "workspace", "按包内原顺序分页列出 ZIP 成员，可按区分大小写的路径前缀筛选。", "path:string prefix?:string offset?:int limit?:int", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            using var zip = ReadZip(c,S(a,"path"),ct);
            string prefix = a.TryGetProperty("prefix",out var value) ? value.GetString()! : "";
            var filtered = zip.Entries.Where(e=>e.FullName.StartsWith(prefix,StringComparison.Ordinal)).ToList();
            int offset = IntArg(a,"offset",0,0,int.MaxValue), limit = IntArg(a,"limit",30,1,100);
            return AiToolResult.Json(new { total = filtered.Count, offset, entries = filtered.Skip(offset).Take(limit).Select(ZipRow) });
        });
        r.Add("zip_search_names", "workspace", "在 ZIP 包内按不区分大小写的子串查找成员名称及其大小。", "path:string query:string limit?:int", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            using var zip = ReadZip(c,S(a,"path"),ct);
            var query = S(a,"query");
            if (query.Length == 0) throw new ArgumentException("query 不能为空。");
            return Rows(zip.Entries.Where(e=>e.FullName.Contains(query,StringComparison.OrdinalIgnoreCase)).Select(ZipRow),
                IntArg(a,"limit",30,1,100));
        });
        r.Add("zip_preview_text", "workspace", "直接预览指定 ZIP 文本成员，支持 UTF-8 和带 BOM 的 UTF-16/32。", "path:string entry:string offset?:int count?:int", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            using var zip = ReadZip(c,S(a,"path"),ct);
            var entry = Member(zip,S(a,"entry"),MaxTextBytes);
            using var stream = entry.Open();
            var text = Decode(Bytes(stream,MaxTextBytes,ct)).Text;
            var offset = IntArg(a,"offset",0,0,text.Length);
            var count = Math.Min(IntArg(a,"count",4000,1,12000),text.Length-offset);
            return AiToolResult.Json(new { encodingOffsetUnit = "UTF-16", length = text.Length, offset, text = text.Substring(offset,count) });
        });
        r.Add("zip_hash_entry", "workspace", "计算指定 ZIP 成员解压后内容的 SHA-256，最多 8 MiB。", "path:string entry:string", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            using var zip = ReadZip(c,S(a,"path"),ct);
            var entry = Member(zip,S(a,"entry"),MaxZipMember);
            using var input = entry.Open();
            return AiToolResult.Json(new { entry = entry.FullName, bytes = entry.Length, sha256 = Hash(input,MaxZipMember,ct) });
        });
        r.Add("zip_save_entry", "workspace", "将一个 ZIP 成员保存到显式指定的工作区新文件，最多 8 MiB。", "path:string entry:string output:string", AiToolScope.Workspace, (c,a,ct) =>
        {
            using var zip = ReadZip(c,S(a,"path"),ct);
            var entry = Member(zip,S(a,"entry"),MaxZipMember);
            return WriteNew(c,S(a,"output"),output=>
            {
                using var input = entry.Open();
                if (Pump(input,output,MaxZipMember,ct) != entry.Length) throw new InvalidDataException("ZIP 成员的长度不匹配。");
            },ct);
        });
        r.Add("zip_compare_inventory", "workspace", "比较两个 ZIP 包中的成员名称、未压缩大小与同名项数，列出清单差异。", "left:string right:string limit?:int", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            using var left = ReadZip(c,S(a,"left"),ct);
            using var right = ReadZip(c,S(a,"right"),ct);
            static Dictionary<string,long[]> Inventory(ZipArchive z) => z.Entries.GroupBy(e=>e.FullName,StringComparer.Ordinal)
                .ToDictionary(g=>g.Key,g=>g.Select(e=>e.Length).OrderBy(n=>n).ToArray(),StringComparer.Ordinal);
            var x = Inventory(left);
            var y = Inventory(right);
            var delta = new List<object>();
            foreach (var name in x.Keys.Union(y.Keys,StringComparer.Ordinal).OrderBy(s=>s,StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                x.TryGetValue(name,out var old);
                y.TryGetValue(name,out var next);
                if (old != null && next != null && old.AsSpan().SequenceEqual(next)) continue;
                delta.Add(new { name, change = old == null ? "right_only" : next == null ? "left_only" : "different",
                    leftCount = old?.Length ?? 0, rightCount = next?.Length ?? 0, leftBytes = old?.Sum(), rightBytes = next?.Sum() });
            }
            return Rows(delta,IntArg(a,"limit",30,1,100));
        });
        r.Add("zip_create_from_files", "workspace", "把显式给出的工作区文件打包成新 ZIP，成员保留相对路径，最多 64 个文件、64 MiB 输入。", "paths:array output:string", AiToolScope.Workspace, (c,a,ct) =>
        {
            var paths = Paths(a);
            return WriteNew(c,S(a,"output"),output=>
            {
                using var zip = new ZipArchive(output,ZipArchiveMode.Create,true);
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                long remaining = MaxFileBytes;
                foreach (var path in paths)
                {
                    var name = c.Relative(c.ReadPath(path)).Replace('\\','/');
                    if (!names.Add(name)) throw new ArgumentException("paths 中含重复文件。");
                    using var input = Open(c,path,remaining);
                    var entry = zip.CreateEntry(name,CompressionLevel.Fastest);
                    using var dest = entry.Open();
                    remaining -= Pump(input,dest,remaining,ct);
                }
            },ct);
        });
    }
}
