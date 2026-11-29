using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace XCL2.App.Services;

internal static partial class AiDataTools
{
    private static void RegisterFormats(AiToolRegistry r)
    {
        r.Add("csv_parse", "data", "读取含引号、双引号转义和跨行单元格的 CSV/TSV 为二维字符串数组。delimiter 默认为逗号，也可填 tab。", "text:string delimiter?:string", AiToolScope.Pure,
            (c, a, ct) => JsonResult(ReadCsv(a)));
        r.Add("csv_write", "data", "将二维标量数组写成 CSV/TSV，自动处理引号、分隔符和换行。", "rows:array delimiter?:string", AiToolScope.Pure,
            (c, a, ct) => WriteCsv(a));
        r.Add("csv_inspect", "data", "检查 CSV/TSV 记录数、首行的列数、空单元格和宽度不一致的记录号。", "text:string delimiter?:string", AiToolScope.Pure,
            (c, a, ct) => InspectCsv(a));
        r.Add("csv_to_records", "data", "将首行作为列名，解析 CSV/TSV 为对象行；拒绝重复列名和宽度不一致的记录。", "text:string delimiter?:string", AiToolScope.Pure,
            (c, a, ct) => CsvRecords(a));
        r.Add("records_to_csv", "data", "将对象行与表头导出到 CSV/TSV；可用 columns 指定列顺序，缺失值和 null 输出空单元格。", "rows:array columns?:array delimiter?:string", AiToolScope.Pure,
            (c, a, ct) => RecordsCsv(a));
        r.Add("xml_validate", "data", "检查 XML 文档语法并报告行号和列号，禁用 DTD 和外部资源。", "text:string", AiToolScope.Pure,
            (c, a, ct) => ValidateXml(StringArg(a, "text")));
        r.Add("xml_format", "data", "为元素结构添加缩进，保留混合内容中的显式空白，输出 XML 文本。", "text:string", AiToolScope.Pure,
            (c, a, ct) => TextResult(ReadXml(StringArg(a, "text")).ToString()));
        r.Add("xml_outline", "data", "统计各层级的元素路径及出现次数；节点名包含命名空间。", "text:string", AiToolScope.Pure,
            (c, a, ct) => XmlOutline(StringArg(a, "text")));
        r.Add("xml_select_elements", "data", "按元素全名返回匹配的 XML 片段，name 为 localName 或 {命名空间URI}localName，默认最多 20 项。", "text:string name:string limit?:int", AiToolScope.Pure,
            (c, a, ct) => XmlSelect(a, false));
        r.Add("xml_attributes", "data", "列出匹配元素的属性名和值，name 为元素全名，默认最多 20 项。", "text:string name:string limit?:int", AiToolScope.Pure,
            (c, a, ct) => XmlSelect(a, true));
        r.Add("xml_to_tree", "data", "转换 XML 元素、属性和按文档顺序排列的子元素与文本，返回 JSON 树。", "text:string", AiToolScope.Pure,
            (c, a, ct) => JsonResult(XmlTree(ReadXml(StringArg(a, "text")).Root!)));
        r.Add("ini_parse", "data", "解析 INI 节和 key=value 条目，分号或井号起始的行为注释，未分节条目使用空节名。", "text:string", AiToolScope.Pure,
            (c, a, ct) => JsonResult(ParseIni(StringArg(a, "text"))));
        r.Add("ini_write", "data", "从“节名 → 字符串键值对象”生成 INI，空节名表示全局条目。", "sections:object", AiToolScope.Pure,
            (c, a, ct) => WriteIni(a));
        r.Add("properties_parse", "data", "解析 Java .properties，包括逻辑续行、转义分隔符和 Unicode 转义；同名键取最后一个值。", "text:string", AiToolScope.Pure,
            (c, a, ct) => JsonResult(ParseProperties(StringArg(a, "text"))));
        r.Add("properties_write", "data", "将字符串键值对象编码成 Java .properties，转义特殊字符、空格及非 ASCII 字符。", "entries:object", AiToolScope.Pure,
            (c, a, ct) => WriteProperties(a));
    }

    private static char Separator(JsonElement a) => StringArg(a, "delimiter", ",") switch
    {
        "," => ',', "\t" or "tab" => '\t', ";" => ';', "|" => '|', _ => throw Error("delimiter 仅支持逗号、tab、分号或竖线")
    };
    private static List<string[]> ReadCsv(JsonElement a)
    {
        string input = StringArg(a, "text");
        char separator = Separator(a);
        var rows = new List<string[]>();
        var cells = new List<string>();
        var cell = new StringBuilder();
        bool quoted = false, afterQuote = false, endedRow = true;
        void EndCell()
        {
            if (cells.Count >= MaxColumns) throw Error("单条记录超过 128 列");
            cells.Add(cell.ToString()); cell.Clear(); afterQuote = false;
        }
        void EndRow()
        {
            EndCell();
            if (rows.Count >= MaxRows) throw Error("记录数超过 2000");
            rows.Add(cells.ToArray()); cells.Clear(); endedRow = true;
        }
        int start = input.StartsWith('\uFEFF') ? 1 : 0;
        for (int i = start; i<input.Length; i++)
        {
            char ch = input[i];
            endedRow = false;
            if (quoted)
            {
                if (ch != '"') { cell.Append(ch); continue; }
                if (i + 1<input.Length && input[i + 1] == '"') { cell.Append('"'); i++; continue; }
                quoted = false; afterQuote = true; continue;
            }
            if (ch == separator) { EndCell(); continue; }
            if (ch is '\n' or '\r')
            {
                if (ch == '\r' && i + 1<input.Length && input[i + 1] == '\n') i++;
                EndRow(); continue;
            }
            if (afterQuote) throw Error($"第 {rows.Count+1} 条记录的闭合引号后出现多余字符");
            if (ch == '"')
            {
                if (cell.Length != 0) throw Error($"第 {rows.Count+1} 条记录的未引号字段中含有引号");
                quoted = true; continue;
            }
            cell.Append(ch);
        }
        if (quoted) throw Error($"第 {rows.Count+1} 条记录的引号未闭合");
        if (!endedRow) EndRow();
        return rows;
    }

    private static string CsvCell(JsonElement? v)
    {
        if (!v.HasValue || v.Value.ValueKind == JsonValueKind.Null) return "";
        return v.Value.ValueKind switch
        {
            JsonValueKind.String => v.Value.GetString()!,
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.Value.GetRawText(),
            _ => throw Error("CSV 单元格须为标量")
        };
    }

    private static AiToolResult EncodeCsv(IEnumerable<IEnumerable<string>> records, char sep)
    {
        var output = new StringBuilder();
        var quoteChars = new[] { sep, '"', '\n', '\r'};
        foreach (var row in records)
        {
            int col = 0;
            foreach (var value in row)
            {
                if (++col>MaxColumns) throw Error("单条记录超过 128 列");
                if (col>1) output.Append(sep);
                if (value.IndexOfAny(quoteChars) >= 0)
                    output.Append('"').Append(value.Replace("\"", "\"\"")).Append('"');
                else output.Append(value);
                if (output.Length>MaxOutput) throw Error("CSV 结果过大");
            }
            if (col == 0) throw Error("CSV 记录至少需要一列");
            output.Append("\r\n");
        }
        return TextResult(output.ToString());
    }

    private static AiToolResult WriteCsv(JsonElement a) =>
        EncodeCsv(ArrayArg(a, "rows").Select(row => row.ValueKind == JsonValueKind.Array
            ? row.EnumerateArray().Select(v => CsvCell(v)) : throw Error("rows 必须是二维数组")), Separator(a));
    private static AiToolResult InspectCsv(JsonElement a)
    {
        var rows = ReadCsv(a);
        int width = rows.FirstOrDefault()?.Length ?? 0;
        return JsonResult(new { records = rows.Count, firstWidth = width, emptyCells = rows.Sum(row => row.Count(string.IsNullOrEmpty)),
            inconsistentRecords = rows.Select((row, i) => (row, i)).Where(p => p.row.Length != width).Select(p => p.i + 1) });
    }

    private static AiToolResult CsvRecords(JsonElement a)
    {
        var rows = ReadCsv(a);
        if (rows.Count == 0) return JsonResult(Array.Empty<object>());
        var names = rows[0];
        if (names.Any(string.IsNullOrEmpty) || names.Distinct(StringComparer.Ordinal).Count() != names.Length)
            throw Error("CSV 表头包含空名或重复列名");
        return JsonResult(rows.Skip(1).Select((row, i) =>
        {
            if (row.Length != names.Length) throw Error($"第 {i+2} 条记录列数不符");
            return names.Zip(row).ToDictionary(p => p.First, p => p.Second);
        }));
    }

    private static AiToolResult RecordsCsv(JsonElement a)
    {
        var rows = Rows(a);
        var cols = a.TryGetProperty("columns", out _) ? Names(a) : Columns(rows);
        if (cols.Length == 0) return TextResult("");
        var body = rows.Select(row => cols.Select(col => CsvCell(Optional(row, col))));
        return EncodeCsv(body.Prepend(cols.AsEnumerable()), Separator(a));
    }

    private static XDocument ReadXml(string text)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxText };
        XmlReader Open() => XmlReader.Create(new StringReader(text), settings);
        // Limit depth before constructing any recursive tree or formatting it.
        using (var check = Open())
            while (check.Read()) if (check.Depth>48) throw Error("XML 文档深度超过 48 层");
        using var reader = Open();
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    private static AiToolResult ValidateXml(string text)
    {
        try { ReadXml(text); return JsonResult(new { valid = true }); }
        catch (XmlException ex) { return JsonResult(new { valid = false, line = ex.LineNumber, column = ex.LinePosition, error = ex.Message }); }
        catch (ArgumentException ex) { return JsonResult(new { valid = false, error = ex.Message }); }
    }

    private static AiToolResult XmlOutline(string text)
    {
        var counts = new Dictionary<string, int>();
        void Visit(XElement element, string parent)
        {
            string path = parent + "/" + element.Name;
            if (path.Length>4096) throw Error("元素路径过长");
            counts[path] = counts.GetValueOrDefault(path) + 1;
            foreach (var child in element.Elements()) Visit(child, path);
        }
        Visit(ReadXml(text).Root!, "");
        return JsonResult(counts);
    }

    private static AiToolResult XmlSelect(JsonElement a, bool attributes)
    {
        var root = ReadXml(StringArg(a, "text")).Root!;
        XName name = XName.Get(StringArg(a, "name"));
        var elements = root.DescendantsAndSelf(name).Take(IntArg(a, "limit", 20, 1, 100));
        if (attributes) return JsonResult(elements.Select(e => e.Attributes().ToDictionary(p => p.Name.ToString(), p => p.Value)));
        return JsonResult(elements.Select(e => e.ToString(SaveOptions.DisableFormatting)));
    }

    private static object XmlTree(XElement element)
    {
        var contents = new List<object>();
        foreach (var node in element.Nodes())
        {
            if (node is XElement child) contents.Add(XmlTree(child));
            else if (node is XText text) contents.Add(text.Value);
        }
        return new { name = element.Name.ToString(), attributes = element.Attributes().ToDictionary(p => p.Name.ToString(), p => p.Value), contents };
    }

    private static Dictionary<string, Dictionary<string, string>> ParseIni(string input)
    {
        var result = new Dictionary<string, Dictionary<string, string>>();
        string section = "";
        using var reader = new StringReader(input);
        string? raw;
        int n = 0;
        while ((raw = reader.ReadLine()) != null)
        {
            n++;
            string line = raw.Trim();
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            if (line[0] == '[' && line.EndsWith(']'))
            {
                section = line[1..^1].Trim();
                if (section.Length == 0) throw Error($"第 {n} 行节名为空");
                result.TryAdd(section, new Dictionary<string, string>()); continue;
            }
            int eq = line.IndexOf('=');
            if (eq <= 0) throw Error($"第 {n} 行缺少键或等号");
            string key = line[..eq].Trim(), value = line[(eq + 1)..].Trim();
            if (!result.TryGetValue(section, out var entries)) result[section] = entries = new Dictionary<string, string>();
            entries[key] = value;
        }
        return result;
    }

    private static JsonElement ObjectArg(JsonElement a, string key)
    {
        var obj = a.GetProperty(key);
        if (obj.ValueKind != JsonValueKind.Object || obj.GetRawText().Length>MaxText) throw Error(key + " 需要 65536 字符以内的对象");
        return obj;
    }

    private static AiToolResult WriteIni(JsonElement a)
    {
        var sections = ObjectArg(a, "sections");
        var output = new StringBuilder();
        foreach (var section in sections.EnumerateObject().OrderBy(s => s.Name.Length != 0))
        {
            if (section.Name.Trim() != section.Name || section.Name.IndexOfAny(new[] { '[', ']', '\r', '\n'}) >= 0 || section.Value.ValueKind != JsonValueKind.Object)
                throw Error("节名或节内容无效");
            if (section.Name.Length != 0)
            {
                if (output.Length != 0) output.AppendLine();
                output.Append('[').Append(section.Name).AppendLine("]");
            }
            foreach (var entry in section.Value.EnumerateObject())
            {
                string key = entry.Name, value = StringValue(entry.Value, key);
                if (key.Length == 0 || key.Trim() != key || key[0] is ';' or '#' or '[' || key.IndexOfAny(new[] { '=', '\r', '\n'}) >= 0)
                    throw Error("INI 键包含无法编码的字符");
                if (value.Trim() != value || value.IndexOfAny(new[] { '\r', '\n'}) >= 0) throw Error("INI 值仅支持无首尾空白的单行文本");
                output.Append(key).Append('=').AppendLine(value);
            }
        }
        return TextResult(output.ToString());
    }

    private static bool PropSpace(char ch) => ch is ' ' or '\t' or '\f';
    private static Dictionary<string, string> ParseProperties(string text)
    {
        var result = new Dictionary<string, string>();
        using var reader = new StringReader(text);
        string? raw;
        while ((raw = reader.ReadLine()) != null)
        {
            string first = raw.TrimStart(' ', '\t', '\f');
            if (first.Length == 0 || first[0] is '#' or '!') continue;
            var logical = new StringBuilder();
            string part = first;
            while (true)
            {
                int slashes = 0;
                for (int i = part.Length - 1; i >= 0 && part[i] == '\\'; i--) slashes++;
                bool continuation = (slashes%2) == 1;
                logical.Append(continuation ? part[..^1] : part);
                if (!continuation || (raw = reader.ReadLine()) == null) break;
                part = raw.TrimStart(' ', '\t', '\f');
            }
            string line = logical.ToString();
            int end = 0;
            while (end<line.Length)
            {
                char ch = line[end];
                if (ch == '\\' && end + 1<line.Length) { end += 2; continue; }
                if (PropSpace(ch) || ch is ':' or '=') break;
                end++;
            }
            int start = end;
            while (start<line.Length && PropSpace(line[start])) start++;
            if (start<line.Length && line[start] is ':' or '=') start++;
            while (start<line.Length && PropSpace(line[start])) start++;
            result[DecodeProperty(line[..end])] = DecodeProperty(line[start..]);
        }
        return result;
    }

    private static string DecodeProperty(string raw)
    {
        var output = new StringBuilder();
        for (int i = 0; i<raw.Length; i++)
        {
            char ch = raw[i];
            if (ch != '\\') { output.Append(ch); continue; }
            if (++i == raw.Length) break;
            ch = raw[i];
            if (ch == 'u')
            {
                if (i + 4 >= raw.Length || !ushort.TryParse(raw.AsSpan(i + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
                    throw Error("properties 中的 Unicode 转义需要 4 位十六进制数");
                output.Append((char)code); i += 4;
            }
            else output.Append(ch switch {'t' => '\t', 'f' => '\f', 'r' => '\r', 'n' => '\n', _ => ch });
        }
        return output.ToString();
    }

    private static string EncodeProperty(string raw, bool key)
    {
        var output = new StringBuilder();
        for (int i = 0; i<raw.Length; i++)
        {
            char ch = raw[i];
            switch (ch)
            {
                case '\t': output.Append("\\t"); break;
                case '\f': output.Append("\\f"); break;
                case '\r': output.Append("\\r"); break;
                case '\n': output.Append("\\n"); break;
                case '\\': case '=': case ':': case '#': case '!': output.Append('\\').Append(ch); break;
                case ' ' when key || i == 0: output.Append("\\ "); break;
                default:
                    if (ch<' ' || ch>'~') output.Append("\\u").Append(((int)ch).ToString("X4", CultureInfo.InvariantCulture));
                    else output.Append(ch);
                    break;
            }
        }
        return output.ToString();
    }

    private static AiToolResult WriteProperties(JsonElement a)
    {
        var entries = ObjectArg(a, "entries");
        var output = new StringBuilder();
        foreach (var p in entries.EnumerateObject())
        {
            output.Append(EncodeProperty(p.Name, true)).Append('=').AppendLine(EncodeProperty(StringValue(p.Value, p.Name), false));
            if (output.Length>MaxOutput) throw Error("properties 结果过大");
        }
        return TextResult(output.ToString());
    }
}
