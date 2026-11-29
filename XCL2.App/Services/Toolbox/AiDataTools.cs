using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace XCL2.App.Services;

internal static partial class AiDataTools
{
    private const int MaxText = 65_536, MaxRows = 2_000, MaxColumns = 128, MaxOutput = 131_072;
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, MaxDepth = 128 };
    private static readonly JsonSerializerOptions Pretty = new(Compact) { WriteIndented = true };

    internal static void Register(AiToolRegistry r)
    {
        r.Add("json_validate", "data", "检查 JSON 语法，返回有效性以及首个错误的行号和字节列号（从 1 开始）。", "text:string", AiToolScope.Pure,
            (c, a, ct) => ValidateJson(StringArg(a, "text")));
        r.Add("json_format", "data", "重新排版 JSON；compact 为 true 时去除多余空格和换行。", "text:string compact?:bool", AiToolScope.Pure,
            (c, a, ct) => JsonResult(Parse(StringArg(a, "text")), !BoolArg(a, "compact")));
        r.Add("json_pointer_get", "data", "按 RFC 6901 指针读取 JSON 值，例如 /mods/0/id，空指针表示根。", "text:string pointer:string", AiToolScope.Pure,
            (c, a, ct) => JsonResult(GetAtPointer(ParseNode(a), Pointer(StringArg(a, "pointer")))));
        r.Add("json_pointer_set", "data", "替换 JSON 指针的值或添加对象属性，value 需填写 JSON 文本，例如字符串值写作 \"abc\"。", "text:string pointer:string value:string", AiToolScope.Pure,
            (c, a, ct) => JsonResult(EditAtPointer(ParseNode(a), Pointer(StringArg(a, "pointer")), ParseNode(a, "value"), "set")));
        r.Add("json_pointer_remove", "data", "移除指定指针的对象属性或数组元素。", "text:string pointer:string", AiToolScope.Pure,
            (c, a, ct) => JsonResult(EditAtPointer(ParseNode(a), Pointer(StringArg(a, "pointer")), null, "remove")));
        r.Add("json_keys", "data", "枚举对象的直接属性名，可选 pointer 指定嵌套对象。", "text:string pointer?:string", AiToolScope.Pure,
            (c, a, ct) => JsonResult((GetAtPointer(ParseNode(a), Pointer(StringArg(a, "pointer", ""))) as JsonObject ?? throw Error("指针必须指向对象")).Select(x => x.Key)));
        r.Add("json_merge_patch", "data", "按 RFC 7396 合并补丁；对象中的 null 删除属性，数组整体替换。", "text:string patch:string", AiToolScope.Pure,
            (c, a, ct) => JsonResult(Merge(ParseNode(a), ParseNode(a, "patch"))));
        r.Add("json_diff", "data", "比较两份 JSON，产生 add、remove、replace 补丁。数组发生变化时整体替换。", "before:string after:string", AiToolScope.Pure,
            (c, a, ct) => JsonResult(Diff(ParseNode(a, "before"), ParseNode(a, "after"), "")));
        r.Add("json_flatten", "data", "将 JSON 叶值和空容器列为 pointer/value 记录，保留键中的斜杠和波浪号。", "text:string", AiToolScope.Pure,
            (c, a, ct) => JsonResult(Walk(Parse(StringArg(a, "text"))).Where(x => !Children(x.Value).Any()).Select(x => new { pointer = x.Path, value = x.Value })));
        r.Add("json_find_key", "data", "递归查找名称精确匹配的对象属性，返回指针和值。", "text:string key:string", AiToolScope.Pure,
            (c, a, ct) => FindKey(a));
        r.Add("json_structure", "data", "统计 JSON 的节点数、最大嵌套深度、各类型数量。", "text:string", AiToolScope.Pure,
            (c, a, ct) => Structure(Parse(StringArg(a, "text"))));
        r.Add("ndjson_parse", "data", "逐行解析 NDJSON 为 JSON 数组，跳过空白行；失败时返回出错行号。", "text:string", AiToolScope.Pure,
            (c, a, ct) => NdjsonParse(StringArg(a, "text")));
        r.Add("ndjson_write", "data", "将数组转成 NDJSON，每个元素占一行。", "items:array", AiToolScope.Pure,
            (c, a, ct) => NdjsonWrite(ArrayArg(a, "items")));
        r.Add("json_sort_keys", "data", "按序号逐层排序对象属性，保留数组顺序，便于审阅差异。", "text:string", AiToolScope.Pure,
            (c, a, ct) => JsonResult(Sorted(ParseNode(a)), true));
        r.Add("json_apply_patch", "data", "按顺序执行 add/remove/replace/test 补丁。operations 为含 op、path 及所需 value 的数组。", "text:string operations:array", AiToolScope.Pure,
            (c, a, ct) => ApplyPatch(a));
        RegisterTables(r);
        RegisterFormats(r);
    }

    private static ArgumentException Error(string detail) => new(detail);
    private static string StringArg(JsonElement a, string name, string? fallback = null)
    {
        if (!a.TryGetProperty(name, out var v)) return fallback ?? throw Error("缺少参数 " + name);
        return StringValue(v, name);
    }

    private static string StringValue(JsonElement v, string name)
    {
        if (v.ValueKind != JsonValueKind.String) throw Error(name + " 必须为字符串");
        string s = v.GetString()!;
        return s.Length <= MaxText ? s : throw Error(name + " 超过 65536 字符");
    }

    private static bool BoolArg(JsonElement a, string key) => a.TryGetProperty(key, out var v) && v.GetBoolean();
    private static int IntArg(JsonElement a, string key, int fallback, int min, int max)
    {
        int n = a.TryGetProperty(key, out var v) ? v.GetInt32() : fallback;
        return n >= min && n <= max ? n : throw Error($"{key} 范围为 {min} 至 {max}");
    }

    private static JsonElement[] ArrayArg(JsonElement a, string key)
    {
        var v = a.GetProperty(key);
        if (v.ValueKind != JsonValueKind.Array || v.GetArrayLength() > MaxRows || v.GetRawText().Length > MaxText)
            throw Error(key + " 需为不超过 2000 项、65536 字符的数组");
        return v.EnumerateArray().ToArray();
    }

    private static string SerializeBounded(object? value, bool indent = false)
    {
        // Fixed capacity also bounds repeated content from joins, pivoting and nested XML queries.
        var buffer = new byte[MaxOutput];
        using var stream = new MemoryStream(buffer, 0, buffer.Length, true, true);
        stream.SetLength(0);
        try { JsonSerializer.Serialize(stream, value, indent ? Pretty : Compact); }
        catch (NotSupportedException) when (stream.Length <= MaxOutput) { throw Error("结果超出容量或无法序列化，请缩小输入"); }
        return Encoding.UTF8.GetString(buffer, 0, (int)stream.Length);
    }

    private static AiToolResult JsonResult(object? value, bool indent = false) => TextResult(SerializeBounded(value, indent));
    private static AiToolResult TextResult(string value) => value.Length <= 48_000 ? AiToolResult.Text(value) : throw Error("结果超过 48000 字符，请缩小输入");
    private static JsonElement Parse(string s) => JsonSerializer.Deserialize<JsonElement>(s);
    private static JsonNode? ParseNode(JsonElement a, string key = "text") => JsonNode.Parse(StringArg(a, key));
    private static AiToolResult ValidateJson(string text)
    {
        try { Parse(text); return JsonResult(new { valid = true }); }
        catch (JsonException e) { return JsonResult(new { valid = false, line = e.LineNumber + 1, byteColumn = e.BytePositionInLine + 1, error = e.Message }); }
    }

    private static string Escape(string key) => key.Replace("~", "~0").Replace("/", "~1");
    private static string[] Pointer(string pointer)
    {
        if (pointer.Length == 0) return Array.Empty<string>();
        if (pointer[0] != '/') throw Error("JSON 指针应为空或以 / 开头");
        var tokens = pointer[1..].Split('/');
        if (tokens.Length > 64) throw Error("JSON 指针层级过深");
        foreach (var token in tokens)
            for (int i = 0; i<token.Length; i++)
                if (token[i] == '~' && (++i == token.Length || token[i] is not ('0' or '1'))) throw Error("JSON 指针转义无效");
        return tokens.Select(t => t.Replace("~1", "/").Replace("~0", "~")).ToArray();
    }

    private static int Index(string key, int exclusive)
    {
        if (key.Length == 0 || key.Length > 1 && key[0] == '0' ||
            !int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out int i) || i<0 || i >= exclusive)
            throw Error("数组下标无效或越界：" + key);
        return i;
    }

    private static JsonNode? GetAtPointer(JsonNode? value, IEnumerable<string> path)
    {
        foreach (string part in path)
        {
            if (value is JsonObject obj && obj.TryGetPropertyValue(part, out var child)) value = child;
            else if (value is JsonArray arr) value = arr[Index(part, arr.Count)];
            else throw Error("JSON 指针路径不存在：" + part);
        }
        return value;
    }

    private static JsonNode? EditAtPointer(JsonNode? root, string[] path, JsonNode? value, string mode)
    {
        if (path.Length == 0)
            return mode == "remove" ? throw Error("无法移除整个文档") : value;
        string last = path[^1];
        var parent = GetAtPointer(root, path.SkipLast(1));
        if (parent is JsonObject obj)
        {
            if ((mode is "replace" or "remove") && !obj.ContainsKey(last)) throw Error("属性不存在：" + last);
            if (mode == "remove") obj.Remove(last); else obj[last] = value;
        }
        else if (parent is JsonArray arr)
        {
            bool insert = mode == "add";
            int index = insert && last == "-" ? arr.Count : Index(last, arr.Count + (insert?1:0));
            if (mode == "remove") arr.RemoveAt(index);
            else if (insert) arr.Insert(index, value);
            else arr[index] = value;
        }
        else throw Error("JSON 指针的父节点必须是对象或数组");
        return root;
    }

    private static JsonNode? Merge(JsonNode? existing, JsonNode? patch)
    {
        if (patch is not JsonObject changes) return patch?.DeepClone();
        var dest = existing as JsonObject ?? new JsonObject();
        foreach (var (key, value) in changes)
        {
            if (value is null) dest.Remove(key);
            else
            {
                var child = dest[key];
                var merged = Merge(child, value);
                if (!ReferenceEquals(child, merged)) dest[key] = merged;
            }
        }
        return dest;
    }

    private static IEnumerable<object> Diff(JsonNode? before, JsonNode? after, string path)
    {
        if (before is JsonObject a && after is JsonObject b)
        {
            foreach (var (key, _) in a)
                if (!b.ContainsKey(key)) yield return new { op = "remove", path = path + "/" + Escape(key) };
            foreach (var (key, v) in b)
            {
                string next = path + "/" + Escape(key);
                if (!a.TryGetPropertyValue(key, out var old)) yield return new { op = "add", path = next, value = v };
                else foreach (var change in Diff(old, v, next)) yield return change;
            }
        }
        else if (!JsonNode.DeepEquals(before, after)) yield return new { op = "replace", path, value = after };
    }

    private static IEnumerable<(string Key, JsonElement Value)> Children(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
            foreach (var p in value.EnumerateObject()) yield return (p.Name, p.Value);
        if (value.ValueKind == JsonValueKind.Array)
        {
            int i = 0;
            foreach (var item in value.EnumerateArray()) yield return ((i++).ToString(CultureInfo.InvariantCulture), item);
        }
    }

    private static IEnumerable<(string Path, string? Name, JsonElement Value, int Depth)> Walk(JsonElement value, string path = "", string? name = null, int depth = 0)
    {
        if (path.Length > 4096) throw Error("JSON 指针长度超过 4096 字符");
        yield return (path, name, value, depth);
        foreach (var child in Children(value))
            foreach (var item in Walk(child.Value, path + "/" + Escape(child.Key), value.ValueKind == JsonValueKind.Object ? child.Key : null, depth + 1))
                yield return item;
    }

    private static AiToolResult FindKey(JsonElement a)
    {
        string key = StringArg(a, "key");
        return JsonResult(Walk(Parse(StringArg(a, "text"))).Where(v => v.Name == key).Select(v => new { pointer = v.Path, value = v.Value }));
    }

    private static AiToolResult Structure(JsonElement root)
    {
        var kinds = new Dictionary<string, int>();
        int nodes = 0, maxDepth = 0;
        foreach (var (_, _, value, depth) in Walk(root))
        {
            string kind = value.ValueKind.ToString();
            kinds[kind] = kinds.GetValueOrDefault(kind) + 1;
            nodes++;
            maxDepth = Math.Max(maxDepth, depth);
        }
        return JsonResult(new { nodes, maxDepth, kinds });
    }

    private static AiToolResult NdjsonParse(string text)
    {
        var rows = new List<JsonElement>();
        using var reader = new StringReader(text);
        string? line;
        int lineNumber = 0;
        while ((line = reader.ReadLine()) != null)
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (rows.Count == MaxRows) throw Error("超过 2000 条记录");
            try { rows.Add(Parse(line)); }
            catch (JsonException e) { throw Error($"第 {lineNumber} 行无效：{e.Message}"); }
        }
        return JsonResult(rows);
    }

    private static AiToolResult NdjsonWrite(JsonElement[] items)
    {
        var output = new StringBuilder();
        foreach (var item in items)
        {
            output.AppendLine(JsonSerializer.Serialize(item, Compact));
            if (output.Length>MaxOutput) throw Error("输出过大");
        }
        return TextResult(output.ToString());
    }

    private static JsonNode? Sorted(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            var result = new JsonObject();
            foreach (var (k, v) in obj.OrderBy(p => p.Key, StringComparer.Ordinal)) result[k] = Sorted(v);
            return result;
        }
        if (node is JsonArray arr) return new JsonArray(arr.Select(Sorted).ToArray());
        return node?.DeepClone();
    }

    private static AiToolResult ApplyPatch(JsonElement a)
    {
        var root = ParseNode(a);
        var ops = ArrayArg(a, "operations");
        if (ops.Length>128) throw Error("补丁最多 128 项");
        foreach (var op in ops)
        {
            string mode = StringArg(op, "op");
            string[] path = Pointer(StringArg(op, "path"));
            if (mode == "remove") { root = EditAtPointer(root, path, null, mode); continue; }
            var value = JsonNode.Parse(op.GetProperty("value").GetRawText());
            if (mode == "test")
            {
                if (!JsonNode.DeepEquals(GetAtPointer(root, path), value)) throw Error("test 条件不成立：" + StringArg(op, "path"));
            }
            else if (mode is "add" or "replace") root = EditAtPointer(root, path, value, mode);
            else throw Error("支持 add、replace、remove 和 test");
        }
        return JsonResult(root);
    }
}
