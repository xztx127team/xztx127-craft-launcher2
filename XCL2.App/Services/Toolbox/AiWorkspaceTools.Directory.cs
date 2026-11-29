using System.IO;
using System.Text.Json;

namespace XCL2.App.Services;

internal static partial class AiWorkspaceTools
{
    private sealed record Item(string Path, string Local, string Name, bool Directory, long Bytes, DateTime ModifiedUtc);
    private sealed record Tree(List<Item> Entries, HashSet<string> NonEmptyDirectories, int SkippedLinks)
    {
        internal IEnumerable<Item> Files => Entries.Where(e => !e.Directory);
    }

    private static Tree Walk(AiToolContext c, string path, CancellationToken ct)
    {
        var root = c.ReadPath(path);
        var tree = new Tree(new(), new(StringComparer.OrdinalIgnoreCase), 0);
        var pending = new Stack<string>();
        pending.Push(root);
        int visited = 0, skipped = 0;
        var options = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 };
        while (pending.TryPop(out var folder))
        {
            var dir = new DirectoryInfo(c.ReadPath(c.Relative(folder)));
            foreach (var child in dir.EnumerateFileSystemInfos("*", options))
            {
                ct.ThrowIfCancellationRequested();
                if (++visited > 4000) throw new IOException("目录包含超过 4000 项，请选择较小的子目录。");
                tree.NonEmptyDirectories.Add(Path.GetRelativePath(root, folder));
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0) { skipped++; continue; }
                string relative = c.Relative(child.FullName);
                c.ReadPath(relative);
                bool isDirectory = (child.Attributes & FileAttributes.Directory) != 0;
                tree.Entries.Add(new(relative, Path.GetRelativePath(root, child.FullName), child.Name,
                    isDirectory, isDirectory ? 0 : ((FileInfo)child).Length, child.LastWriteTimeUtc));
                if (isDirectory) pending.Push(child.FullName);
            }
        }
        return tree with { SkippedLinks = skipped };
    }

    private static AiToolResult Rows<T>(IEnumerable<T> source, int limit, int skippedLinks = 0)
    {
        var all = source.ToList();
        return AiToolResult.Json(new { total = all.Count, skippedLinks, items = all.Take(limit).ToArray() });
    }

    private static object FileRow(Item entry) => new { path = entry.Path, bytes = entry.Bytes, modifiedUtc = entry.ModifiedUtc };

    private static void RegisterDirectory(AiToolRegistry r)
    {
        r.Add("fs_stat", "workspace", "查询工作区文件或目录的大小、属性和 UTC 时间。", "path:string", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            var path = c.ReadPath(S(a, "path"));
            var attributes = File.GetAttributes(path);
            FileSystemInfo info = (attributes & FileAttributes.Directory) != 0 ? new DirectoryInfo(path) : new FileInfo(path);
            return AiToolResult.Json(new { path = c.Relative(path), type = info is DirectoryInfo ? "directory" : "file",
                bytes = info is FileInfo f ? (long?)f.Length : null, attributes = attributes.ToString(),
                createdUtc = info.CreationTimeUtc, modifiedUtc = info.LastWriteTimeUtc });
        });
        r.Add("fs_directory_totals", "workspace", "统计目录树内文件数、目录数、空文件数和总字节数。", "path:string", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            var t = Walk(c, S(a,"path"), ct);
            return AiToolResult.Json(new { files = t.Files.Count(), folders = t.Entries.Count(x=>x.Directory),
                emptyFiles = t.Files.Count(x=>x.Bytes == 0), bytes = t.Files.Sum(x=>x.Bytes), skippedLinks = t.SkippedLinks });
        });
        r.Add("fs_extension_totals", "workspace", "按扩展名统计目录树内文件数量和体积，按体积排序。", "path:string limit?:int", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            var t = Walk(c, S(a,"path"), ct);
            return Rows(t.Files.GroupBy(x=>Path.GetExtension(x.Name), StringComparer.OrdinalIgnoreCase)
                .Select(g=>new { extension = g.Key, count = g.Count(), bytes = g.Sum(x=>x.Bytes) })
                .OrderByDescending(x=>x.bytes).ThenBy(x=>x.extension, StringComparer.OrdinalIgnoreCase), IntArg(a,"limit",25,1,100), t.SkippedLinks);
        });
        r.Add("fs_largest_files", "workspace", "按大小降序查找目录树内占用空间最多的文件。", "path:string limit?:int", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            var t = Walk(c,S(a,"path"),ct);
            return Rows(t.Files.OrderByDescending(f=>f.Bytes).ThenBy(f=>f.Path, StringComparer.OrdinalIgnoreCase).Select(FileRow), IntArg(a,"limit",20,1,100), t.SkippedLinks);
        });
        r.Add("fs_recent_files", "workspace", "按最后修改时间查找目录树内最新的文件。", "path:string limit?:int", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            var t = Walk(c,S(a,"path"),ct);
            return Rows(t.Files.OrderByDescending(f=>f.ModifiedUtc).ThenBy(f=>f.Path, StringComparer.OrdinalIgnoreCase).Select(FileRow), IntArg(a,"limit",20,1,100), t.SkippedLinks);
        });
        r.Add("fs_duplicate_content", "workspace", "查找大小和 SHA-256 都相同的文件组，返回未检查的文件数。", "path:string limit?:int", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            var t = Walk(c,S(a,"path"),ct);
            var groups = new Dictionary<string,List<string>>();
            long budget = MaxFileBytes;
            int skipped = 0;
            foreach (var size in t.Files.GroupBy(f=>f.Bytes).Where(g=>g.Count()>1).OrderBy(g=>g.Key))
            {
                foreach (var item in size.OrderBy(f=>f.Path, StringComparer.OrdinalIgnoreCase))
                {
                    if (item.Bytes > budget) { skipped++; continue; }
                    using var file = Open(c,item.Path,budget);
                    budget -= file.Length;
                    var hash = Hash(file,MaxFileBytes,ct);
                    if (!groups.TryGetValue(hash,out var paths)) groups[hash] = paths = new();
                    paths.Add(item.Path);
                }
            }
            var duplicates = groups.Where(g=>g.Value.Count>1).ToList();
            return AiToolResult.Json(new { skippedFiles = skipped, skippedLinks = t.SkippedLinks, totalGroups = duplicates.Count,
                groups = duplicates.Take(IntArg(a,"limit",10,1,50)).Select(g=>new { sha256 = g.Key, count = g.Value.Count, paths = g.Value.Take(20) }) });
        });
        r.Add("fs_empty_folders", "workspace", "列出目录树内没有任何条目的子目录。", "path:string limit?:int", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            var t = Walk(c,S(a,"path"),ct);
            return Rows(t.Entries.Where(x=>x.Directory && !t.NonEmptyDirectories.Contains(x.Local))
                .Select(x=>x.Path).OrderBy(p=>p,StringComparer.OrdinalIgnoreCase), IntArg(a,"limit",30,1,100), t.SkippedLinks);
        });
        r.Add("fs_name_collisions", "workspace", "列出不同子目录中的同名文件，文件名忽略大小写。", "path:string limit?:int", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            var t = Walk(c,S(a,"path"),ct);
            return Rows(t.Files.GroupBy(f=>f.Name,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1).OrderByDescending(g=>g.Count())
                .Select(g=>new { name = g.Key, count = g.Count(), paths = g.Take(20).Select(f=>f.Path) }), IntArg(a,"limit",10,1,50), t.SkippedLinks);
        });
        r.Add("fs_compare_trees", "workspace", "比较两棵树的相对路径、项目类型和文件大小，忽略时间及内容。", "left:string right:string limit?:int", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            var l = Walk(c,S(a,"left"),ct);
            var rtree = Walk(c,S(a,"right"),ct);
            var left = l.Entries.ToDictionary(f=>f.Local,StringComparer.OrdinalIgnoreCase);
            var right = rtree.Entries.ToDictionary(f=>f.Local,StringComparer.OrdinalIgnoreCase);
            var delta = new List<object>();
            foreach (var key in left.Keys.Union(right.Keys,StringComparer.OrdinalIgnoreCase).OrderBy(p=>p,StringComparer.OrdinalIgnoreCase))
            {
                left.TryGetValue(key,out var old);
                right.TryGetValue(key,out var next);
                if (old != null && next != null && old.Directory == next.Directory && old.Bytes == next.Bytes) continue;
                delta.Add(new { path = key, change = old == null ? "right_only" : next == null ? "left_only" : "different",
                    leftBytes = old?.Bytes, rightBytes = next?.Bytes, leftDirectory = old?.Directory, rightDirectory = next?.Directory });
            }
            return Rows(delta,IntArg(a,"limit",30,1,100),l.SkippedLinks + rtree.SkippedLinks);
        });
        r.Add("fs_filter_size", "workspace", "查找指定闭区间大小（字节）内的文件。", "path:string min_bytes:int max_bytes:int limit?:int", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            int min = IntArg(a,"min_bytes",0,0,int.MaxValue), max = IntArg(a,"max_bytes",0,min,int.MaxValue);
            var t = Walk(c,S(a,"path"),ct);
            return Rows(t.Files.Where(f=>f.Bytes >= min && f.Bytes <= max).OrderByDescending(f=>f.Bytes).Select(FileRow), IntArg(a,"limit",30,1,100), t.SkippedLinks);
        });
        r.Add("fs_subfolder_sizes", "workspace", "累计每个直接子目录的文件数和占用字节，定位占用来源。", "path:string limit?:int", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            var t = Walk(c,S(a,"path"),ct);
            var sizes = t.Entries.Where(f=>f.Directory && Path.GetDirectoryName(f.Local) is null or "")
                .ToDictionary(f=>f.Local,_=>(Files:0, Bytes:0L),StringComparer.OrdinalIgnoreCase);
            foreach (var f in t.Files)
            {
                var split = f.Local.IndexOf(Path.DirectorySeparatorChar);
                if (split < 0) continue;
                var key = f.Local[..split];
                var previous = sizes[key];
                sizes[key] = (previous.Files + 1, previous.Bytes + f.Bytes);
            }
            return Rows(sizes.OrderByDescending(x=>x.Value.Bytes).Select(x=>new { folder = x.Key, files = x.Value.Files, bytes = x.Value.Bytes }),
                IntArg(a,"limit",30,1,100), t.SkippedLinks);
        });
        r.Add("fs_save_manifest", "workspace", "将目录树的相对路径、大小和 UTC 修改时间导出到新的 JSON 清单。", "path:string output:string", AiToolScope.Workspace, (c,a,ct) =>
        {
            var t = Walk(c,S(a,"path"),ct);
            var manifest = new { skippedLinks = t.SkippedLinks, files = t.Files.OrderBy(f=>f.Local, StringComparer.OrdinalIgnoreCase)
                .Select(f=>new { path = f.Local, bytes = f.Bytes, modifiedUtc = f.ModifiedUtc }) };
            return WriteNew(c,S(a,"output"),stream=>JsonSerializer.Serialize(stream,manifest),ct);
        });
    }
}
