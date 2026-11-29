using System.IO;
using System.Text;
using XCL2.App.Models;

namespace XCL2.App.Services;

internal static partial class AiWorkspaceTools
{
    private static readonly Encoding[] BomEncodings =
    {
        new UTF32Encoding(false,true,true), new UTF32Encoding(true,true,true),
        new UnicodeEncoding(false,true,true), new UnicodeEncoding(true,true,true), new UTF8Encoding(true,true)
    };

    private sealed record Document(string Text, Encoding Encoding, bool HasBom)
    {
        internal string Lf => Text.Replace("\r\n","\n").Replace('\r','\n');

        internal string[] Lines()
        {
            var normalized = Lf;
            if (normalized.Length == 0) return Array.Empty<string>();
            if (normalized.Count(x=>x=='\n') >= 40000) throw new IOException("此操作最多处理 40000 行，请选用较小的文件。");
            if (normalized.EndsWith('\n')) normalized = normalized[..^1];
            return normalized.Split('\n');
        }

        internal bool EndsWithNewline => Text.EndsWith('\r') || Text.EndsWith('\n');
        internal string Join(IEnumerable<string> lines) => string.Join("\n",lines) + (EndsWithNewline ? "\n" : "");
    }

    private static Document Decode(byte[] bytes)
    {
        var encoding = BomEncodings.FirstOrDefault(e=>bytes.AsSpan().StartsWith(e.GetPreamble())) ?? Utf8;
        int skip = encoding.GetPreamble().Length;
        var text = encoding.GetString(bytes,skip,bytes.Length-skip);
        if (text.Contains('\0')) throw new InvalidDataException("检测到 NUL 字符，请使用二进制工具。");
        return new(text,encoding,skip>0);
    }

    private static Document ReadText(AiToolContext c, string path, CancellationToken ct)
    {
        using var f = Open(c,path,MaxTextBytes);
        return Decode(Bytes(f,MaxTextBytes,ct));
    }

    private static AiToolResult SaveText(AiToolContext c, string path, string text, CancellationToken ct, Encoding? encoding = null)
    {
        encoding ??= Utf8;
        if (encoding.GetByteCount(text) > 8 * 1024 * 1024) throw new IOException("输出文本超过 8 MiB。");
        return WriteNew(c,path,output=>
        {
            var prefix = encoding.GetPreamble();
            if (prefix.Length > 0) output.Write(prefix);
            output.Write(encoding.GetBytes(text));
        },ct);
    }

    private static void RegisterText(AiToolRegistry r)
    {
        r.Add("fs_probe_encoding", "workspace", "检查文件是否可严格解码为 UTF-8 或带 BOM 的 UTF-16/UTF-32，报告 BOM 与编码。", "path:string", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            using var f = Open(c,S(a,"path"),MaxTextBytes);
            var bytes = Bytes(f,MaxTextBytes,ct);
            try
            {
                var d = Decode(bytes);
                return AiToolResult.Json(new { decodable = true, encoding = d.Encoding.WebName, bom = d.HasBom, bytes = bytes.Length });
            }
            catch (Exception ex) when (ex is InvalidDataException or DecoderFallbackException)
            { return AiToolResult.Json(new { decodable = false, bytes = bytes.Length, reason = ex.Message }); }
        });
        r.Add("fs_line_statistics", "workspace", "统计文本行数、空白行、最长行、字符数及各种换行符数量。", "path:string", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            var d = ReadText(c,S(a,"path"),ct);
            var lines = d.Lines();
            int crlf = 0, cr = 0, lf = 0;
            for (int i=0;i<d.Text.Length;i++)
            {
                if (d.Text[i] == '\r')
                {
                    if (i+1<d.Text.Length && d.Text[i+1]=='\n') { crlf++; i++; }
                    else cr++;
                }
                else if (d.Text[i]=='\n') lf++;
            }
            return AiToolResult.Json(new { lines = lines.Length, blank = lines.Count(string.IsNullOrWhiteSpace),
                longestLineUtf16 = lines.Select(s=>s.Length).DefaultIfEmpty().Max(), utf16Units = d.Text.Length,
                crlf, cr, lf, finalNewline = d.EndsWithNewline });
        });
        r.Add("fs_tail_text", "workspace", "查看文本文件末尾若干行，带原始行号，每行预览最多 300 字符。", "path:string count?:int", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            var lines = ReadText(c,S(a,"path"),ct).Lines();
            int from = Math.Max(0,lines.Length-IntArg(a,"count",15,1,60));
            return AiToolResult.Json(new { totalLines = lines.Length, lines = Enumerable.Range(from,lines.Length-from)
                .Select(i=>new { line = i+1, text = Clip(lines[i],300) }) });
        });
        r.Add("fs_match_context", "workspace", "查找文本中的字面关键词，返回每个命中周围的行号及上下文片段。", "path:string query:string radius?:int limit?:int", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            var query = S(a,"query");
            if (query.Length == 0) throw new ArgumentException("query 不能为空。");
            var lines = ReadText(c,S(a,"path"),ct).Lines();
            int radius = IntArg(a,"radius",1,0,4), limit = IntArg(a,"limit",5,1,15);
            var hits = Enumerable.Range(0,lines.Length).Where(i=>lines[i].Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
            return AiToolResult.Json(new { total = hits.Length, matches = hits.Take(limit).Select(i=>
            {
                int start = Math.Max(0,i-radius), end = Math.Min(lines.Length-1,i+radius);
                return new { line = i+1, firstLine = start+1, context = lines.Skip(start).Take(end-start+1).Select(s=>Clip(s)) };
            }) });
        });
        r.Add("fs_compare_text", "workspace", "逐行比较两个文本文件，给出增删改计数和有界差异预览。", "left:string right:string", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            var left = ReadText(c,S(a,"left"),ct);
            var right = ReadText(c,S(a,"right"),ct);
            var d = AiFileDiffBuilder.Build(left.Text,right.Text,AiFileChangeKind.Modified);
            var changes = d.Lines.Where(l=>l.Kind is AiDiffLineKind.Added or AiDiffLineKind.Deleted or AiDiffLineKind.Modified).ToArray();
            return AiToolResult.Json(new { added = d.AddedLines, removed = d.DeletedLines, modified = d.ModifiedLines,
                truncated = d.IsTruncated || changes.Length > 60, notice = d.Notice, lines = changes.Take(60)
                    .Select(l=>new { kind = l.Kind.ToString(), leftLine = l.OldLineNumber, rightLine = l.NewLineNumber,
                        before = Clip(l.BeforeText), after = Clip(l.AfterText) }) });
        });
        r.Add("fs_save_lines", "workspace", "将从 start（首行为 1）开始的 count 行写入新 UTF-8 文件，使用 LF 换行。", "path:string output:string start:int count:int", AiToolScope.Workspace, (c,a,ct) =>
        {
            var doc = ReadText(c,S(a,"path"),ct);
            var lines = doc.Lines();
            int start = IntArg(a,"start",1,1,Math.Max(1,lines.Length))-1;
            int count = IntArg(a,"count",1,1,Math.Max(1,lines.Length-start));
            if (start+count > lines.Length) throw new ArgumentException("行范围超出文件。");
            var slice = string.Join("\n",lines.Skip(start).Take(count));
            if (start+count < lines.Length || doc.EndsWithNewline) slice += "\n";
            return SaveText(c,S(a,"output"),slice,ct);
        });
        r.Add("fs_replace_literal", "workspace", "区分大小写地替换文件中所有非重叠字面匹配，保存新 UTF-8 文件。", "path:string output:string find:string replacement:string", AiToolScope.Workspace, (c,a,ct) =>
        {
            var d = ReadText(c,S(a,"path"),ct);
            var find = S(a,"find");
            var replacement = S(a,"replacement");
            if (find.Length == 0) throw new ArgumentException("find 不能为空。");
            int count = 0, offset = 0;
            while ((offset = d.Text.IndexOf(find,offset,StringComparison.Ordinal)) >= 0)
            { count++; offset += find.Length; }
            if (count == 0) throw new ArgumentException("没有找到匹配项。");
            if (d.Text.Length+(long)count*(replacement.Length-find.Length) > 4 * 1024 * 1024)
                throw new IOException("替换结果过大。");
            return SaveText(c,S(a,"output"),d.Text.Replace(find,replacement,StringComparison.Ordinal),ct);
        });
        r.Add("fs_normalize_newlines", "workspace", "统一文本换行为 lf、crlf 或 cr，另存为 UTF-8 文件。", "path:string output:string newline:string", AiToolScope.Workspace, (c,a,ct) =>
        {
            var eol = S(a,"newline").ToLowerInvariant() switch { "lf"=>"\n","crlf"=>"\r\n","cr"=>"\r",_=>throw new ArgumentException("newline 需为 lf、crlf 或 cr。") };
            return SaveText(c,S(a,"output"),ReadText(c,S(a,"path"),ct).Lf.Replace("\n",eol),ct);
        });
        r.Add("fs_transcode_text", "workspace", "将 UTF 文本另存为 utf8、utf8bom、utf16le 或 utf16be 编码，保留换行。", "path:string output:string encoding:string", AiToolScope.Workspace, (c,a,ct) =>
        {
            Encoding enc = S(a,"encoding").ToLowerInvariant() switch
            {
                "utf8"=>Utf8, "utf8bom"=>new UTF8Encoding(true,true), "utf16le"=>new UnicodeEncoding(false,true,true),
                "utf16be"=>new UnicodeEncoding(true,true,true), _=>throw new ArgumentException("不支持此目标编码。")
            };
            return SaveText(c,S(a,"output"),ReadText(c,S(a,"path"),ct).Text,ct,enc);
        });
        r.Add("fs_trim_line_ends", "workspace", "去除每行末尾的空格和制表符，另存为 UTF-8/LF 文件。", "path:string output:string", AiToolScope.Workspace, (c,a,ct) =>
        {
            var d = ReadText(c,S(a,"path"),ct);
            return SaveText(c,S(a,"output"),d.Join(d.Lines().Select(l=>l.TrimEnd(' ','\t'))),ct);
        });
        r.Add("fs_unique_lines", "workspace", "按首次出现顺序去除完全相同的文本行，另存为 UTF-8/LF 文件。", "path:string output:string", AiToolScope.Workspace, (c,a,ct) =>
        {
            var d = ReadText(c,S(a,"path"),ct);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            return SaveText(c,S(a,"output"),d.Join(d.Lines().Where(seen.Add)),ct);
        });
        r.Add("fs_sort_lines", "workspace", "使用序数比较对整行文本排序，输出 UTF-8/LF 新文件。", "path:string output:string descending?:bool", AiToolScope.Workspace, (c,a,ct) =>
        {
            var d = ReadText(c,S(a,"path"),ct);
            var lines = d.Lines();
            Array.Sort(lines,StringComparer.Ordinal);
            if (a.TryGetProperty("descending",out var value) && value.GetBoolean()) Array.Reverse(lines);
            return SaveText(c,S(a,"output"),d.Join(lines),ct);
        });
    }
}
