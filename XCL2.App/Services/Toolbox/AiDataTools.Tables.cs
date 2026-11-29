using System.Globalization;
using System.Text.Json;

namespace XCL2.App.Services;

internal static partial class AiDataTools
{
    private static void RegisterTables(AiToolRegistry r)
    {
        r.Add("table_columns", "data", "合并对象行的字段名，按首次出现顺序列出列名。", "rows:array", AiToolScope.Pure,
            (c, a, ct) => JsonResult(Columns(Rows(a))));
        r.Add("table_select", "data", "从对象行投影 columns 指定的列；某行缺少的列以 null 填充。", "rows:array columns:array", AiToolScope.Pure,
            (c, a, ct) => SelectRows(a));
        r.Add("table_filter", "data", "按列筛选；op 可为 eq/ne/lt/le/gt/ge/contains。value 写 JSON 文本，例 12 或 \"forge\"。缺失列跳过。", "rows:array column:string op:string value:string", AiToolScope.Pure,
            (c, a, ct) => FilterRows(a));
        r.Add("table_sort", "data", "按一个标量列稳定排序，null 在升序中排在最前。可设置 descending。", "rows:array column:string descending?:bool", AiToolScope.Pure,
            (c, a, ct) => SortRows(a));
        r.Add("table_distinct", "data", "按 columns 指定的一个或多个标量字段去重，保留每组首行。", "rows:array columns:array", AiToolScope.Pure,
            (c, a, ct) => DistinctRows(a));
        r.Add("table_group_count", "data", "统计指定列的各值出现次数，保留 null 和原始标量类型。", "rows:array column:string", AiToolScope.Pure,
            (c, a, ct) => GroupCount(a));
        r.Add("table_aggregate", "data", "统计数值列的数量、和、平均值、最小值和最大值，忽略 null 与缺失，支持可选 group 列。", "rows:array column:string group?:string", AiToolScope.Pure,
            (c, a, ct) => Aggregate(a));
        r.Add("table_join", "data", "按 left_key/right_key 等值连接两张对象表，mode 为 inner 或 left；每行返回 left、right 子对象，null 键不匹配。", "left:array right:array left_key:string right_key:string mode?:string", AiToolScope.Pure,
            (c, a, ct) => JoinRows(a));
        r.Add("table_pivot", "data", "以 index 标量列分组，将 header 字符串列的值作为新列名，单元格取 value 列；重复单元格报错。", "rows:array index:string header:string value:string", AiToolScope.Pure,
            (c, a, ct) => Pivot(a));
        r.Add("table_unpivot", "data", "宽表转长表，将 columns 展开成 field/value，其他字段保存在 id 对象中。", "rows:array columns:array", AiToolScope.Pure,
            (c, a, ct) => Unpivot(a));
        r.Add("table_slice", "data", "从零起点 offset 开始截取 count 行，适合预览或分页。", "rows:array offset:int count:int", AiToolScope.Pure,
            (c, a, ct) => JsonResult(Rows(a).Skip(IntArg(a, "offset", 0, 0, MaxRows)).Take(IntArg(a, "count", 50, 0, MaxRows))));
        r.Add("table_rename", "data", "批量重命名列，mapping 为旧名到新名的对象；检查产生冲突的列名。", "rows:array mapping:object", AiToolScope.Pure,
            (c, a, ct) => RenameColumns(a));
        r.Add("table_fill_missing", "data", "用 value 指定的 JSON 文本填充 column 中缺失或 null 的单元格，保留其他值。", "rows:array column:string value:string", AiToolScope.Pure,
            (c, a, ct) => FillMissing(a));
        r.Add("table_column_values", "data", "提取一列为按行排列的数组，缺失位置保留为 null。", "rows:array column:string", AiToolScope.Pure,
            (c, a, ct) => ColumnValues(a));
        r.Add("table_profile", "data", "统计每列存在、缺失、null 的数量和类型分布。", "rows:array", AiToolScope.Pure,
            (c, a, ct) => Profile(Rows(a)));
        r.Add("table_add_index", "data", "按行添加连续整数列，默认列名 index，默认从 0 开始。", "rows:array column?:string start?:int", AiToolScope.Pure,
            (c, a, ct) => AddIndex(a));
        r.Add("table_explode", "data", "将数组列的每个元素展开为独立行，重复其他字段，空数组产生零行。", "rows:array column:string", AiToolScope.Pure,
            (c, a, ct) => Explode(a));
        r.Add("table_cast", "data", "转换非 null 列值，type 可为 string/number/bool；数值使用小数点，布尔接受 true 或 false。", "rows:array column:string type:string", AiToolScope.Pure,
            (c, a, ct) => CastColumn(a));
        r.Add("table_diff", "data", "依据唯一标量 key 匹配前后两张表，返回 added、removed、changed 行及原值。", "before:array after:array key:string", AiToolScope.Pure,
            (c, a, ct) => DiffRows(a));
        r.Add("table_partition", "data", "按 chunk_size 把对象行分批，保留行顺序和最后一个不足整批的分组。", "rows:array chunk_size:int", AiToolScope.Pure,
            (c, a, ct) => JsonResult(Rows(a).Chunk(IntArg(a, "chunk_size", 50, 1, MaxRows))));
    }

    private static JsonElement[] Rows(JsonElement a, string key = "rows")
    {
        var rows = ArrayArg(a, key);
        foreach (var row in rows)
        {
            if (row.ValueKind != JsonValueKind.Object) throw Error(key + " 中每一行必须为对象");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in row.EnumerateObject())
                if (!seen.Add(field.Name) || seen.Count>MaxColumns) throw Error("每行最多 128 个列名且不得重复");
        }
        return rows;
    }

    private static string[] Names(JsonElement a, string name = "columns")
    {
        var arr = ArrayArg(a, name);
        var names = arr.Select(e => e.ValueKind == JsonValueKind.String ? e.GetString()! : throw Error("列名必须为字符串")).ToArray();
        if (names.Length is 0 or >MaxColumns || names.Distinct(StringComparer.Ordinal).Count() != names.Length)
            throw Error("请指定 1 到 128 个不同的列名");
        return names;
    }

    private static string[] Columns(JsonElement[] rows)
    {
        var cols = rows.SelectMany(x => x.EnumerateObject().Select(p => p.Name)).Distinct(StringComparer.Ordinal).Take(MaxColumns + 1).ToArray();
        return cols.Length <= MaxColumns ? cols : throw Error("列数超过 128");
    }

    private static Dictionary<string, JsonElement> Fields(JsonElement row) => row.EnumerateObject().ToDictionary(x => x.Name, x => x.Value, StringComparer.Ordinal);
    private static JsonElement Required(JsonElement row, string key) => row.TryGetProperty(key, out var v) ? v : throw Error("行内缺少列：" + key);
    private static JsonElement? Optional(JsonElement row, string key) => row.TryGetProperty(key, out var v) ? v : null;
    private static decimal DecimalValue(JsonElement v) => v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var n)
        ? n : throw Error("需要 Decimal 范围内的数值");
    // Keys are type-tagged so a string containing digits cannot match a numeric group or join key.
    private static string ScalarKey(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => "s" + v.GetString(),
        JsonValueKind.Number => "n" + DecimalValue(v).ToString("G29", CultureInfo.InvariantCulture),
        JsonValueKind.True => "b1", JsonValueKind.False => "b0", JsonValueKind.Null => "z",
        _ => throw Error("分组、匹配和排序的值必须是标量")
    };
    private static int Compare(JsonElement x, JsonElement y)
    {
        static int Rank(JsonElement v) => v.ValueKind switch
        {
            JsonValueKind.Null => 0, JsonValueKind.False or JsonValueKind.True => 1,
            JsonValueKind.Number => 2, JsonValueKind.String => 3, _ => throw Error("仅支持标量排序")
        };
        int rank = Rank(x).CompareTo(Rank(y));
        if (rank != 0) return rank;
        return x.ValueKind switch
        {
            JsonValueKind.Number => DecimalValue(x).CompareTo(DecimalValue(y)),
            JsonValueKind.String => string.CompareOrdinal(x.GetString(), y.GetString()),
            JsonValueKind.True or JsonValueKind.False => x.GetBoolean().CompareTo(y.GetBoolean()),
            _ => 0
        };
    }

    private static AiToolResult SelectRows(JsonElement a)
    {
        var names = Names(a);
        return JsonResult(Rows(a).Select(row => names.ToDictionary(k => k, k => Optional(row, k))));
    }

    private static AiToolResult FilterRows(JsonElement a)
    {
        string col = StringArg(a, "column"), op = StringArg(a, "op");
        var v = Parse(StringArg(a, "value"));
        if (op is not ("eq" or "ne" or "lt" or "le" or "gt" or "ge" or "contains")) throw Error("无法识别 op");
        bool Matches(JsonElement cell)
        {
            if (op == "contains")
                return cell.ValueKind == JsonValueKind.String && v.ValueKind == JsonValueKind.String &&
                    cell.GetString()!.Contains(v.GetString()!, StringComparison.Ordinal);
            int cmp = Compare(cell, v);
            return op switch {"eq" => cmp == 0, "ne" => cmp != 0, "lt" => cmp<0, "le" => cmp <= 0, "gt" => cmp>0, _ => cmp >= 0 };
        }
        return JsonResult(Rows(a).Where(row => row.TryGetProperty(col, out var cell) && Matches(cell)));
    }

    private static AiToolResult SortRows(JsonElement a)
    {
        string col = StringArg(a, "column");
        var comparer = Comparer<JsonElement>.Create(Compare);
        var rows = Rows(a);
        return JsonResult(BoolArg(a, "descending") ? rows.OrderByDescending(row => Required(row, col), comparer) : rows.OrderBy(row => Required(row, col), comparer));
    }

    private static AiToolResult DistinctRows(JsonElement a)
    {
        var columns = Names(a);
        return JsonResult(Rows(a).DistinctBy(row => JsonSerializer.Serialize(columns.Select(k => ScalarKey(Required(row, k))), Compact)));
    }

    private static AiToolResult GroupCount(JsonElement a)
    {
        string column = StringArg(a, "column");
        return JsonResult(Rows(a).GroupBy(row => ScalarKey(Required(row, column))).Select(g => new { key = Required(g.First(), column), count = g.Count() }));
    }

    private static AiToolResult Aggregate(JsonElement a)
    {
        string column = StringArg(a, "column");
        string? group = a.TryGetProperty("group", out _) ? StringArg(a, "group") : null;
        var rows = Rows(a);
        object Summarize(IEnumerable<JsonElement> items, JsonElement? key)
        {
            var numbers = items.Select(x => Optional(x, column)).Where(x => x.HasValue && x.Value.ValueKind != JsonValueKind.Null)
                .Select(x => DecimalValue(x!.Value)).ToArray();
            var sum = numbers.Sum();
            return new { key, count = numbers.Length, sum, mean = numbers.Length == 0 ? (decimal?)null : sum/numbers.Length,
                min = numbers.Length == 0 ? (decimal?)null : numbers.Min(), max = numbers.Length == 0 ? (decimal?)null : numbers.Max() };
        }
        if (group == null) return JsonResult(Summarize(rows, null));
        return JsonResult(rows.GroupBy(row => ScalarKey(Required(row, group))).Select(g => Summarize(g, Required(g.First(), group))));
    }

    private static AiToolResult JoinRows(JsonElement a)
    {
        var left = Rows(a, "left");
        var right = Rows(a, "right");
        string lk = StringArg(a, "left_key"), rk = StringArg(a, "right_key"), mode = StringArg(a, "mode", "inner");
        if (mode is not ("inner" or "left")) throw Error("mode 仅支持 inner 或 left");
        var lookup = right.Where(row => Required(row, rk).ValueKind != JsonValueKind.Null).ToLookup(row => ScalarKey(Required(row, rk)));
        IEnumerable<object> Joined()
        {
            int n = 0;
            foreach (var row in left)
            {
                var key = Required(row, lk);
                var matches = lookup[ScalarKey(key)];
                if (!matches.Any() && mode == "left")
                {
                    if (++n>MaxRows) throw Error("连接结果超过 2000 行");
                    yield return new { left = row, right = (JsonElement?)null };
                }
                foreach (var match in matches)
                {
                    if (++n>MaxRows) throw Error("连接结果超过 2000 行");
                    yield return new { left = row, right = match };
                }
            }
        }
        return JsonResult(Joined());
    }

    private static AiToolResult Pivot(JsonElement a)
    {
        string index = StringArg(a, "index"), header = StringArg(a, "header"), value = StringArg(a, "value");
        var groups = Rows(a).GroupBy(row => ScalarKey(Required(row, index)));
        return JsonResult(groups.Select(g =>
        {
            var result = new Dictionary<string, JsonElement> { [index] = Required(g.First(), index) };
            foreach (var row in g)
            {
                string name = StringArg(row, header);
                if (!result.TryAdd(name, Required(row, value)) || result.Count>MaxColumns) throw Error("透视表存在同名字段、重复单元格或超过 128 列");
            }
            return result;
        }));
    }

    private static AiToolResult Unpivot(JsonElement a)
    {
        var cols = Names(a);
        var names = cols.ToHashSet(StringComparer.Ordinal);
        var rows = Rows(a);
        if (rows.Length*cols.Length>MaxRows) throw Error("展开后超过 2000 行");
        return JsonResult(rows.SelectMany(row =>
        {
            var id = row.EnumerateObject().Where(p => !names.Contains(p.Name)).ToDictionary(p => p.Name, p => p.Value);
            return cols.Select(field => new { id, field, value = Required(row, field) });
        }));
    }

    private static AiToolResult RenameColumns(JsonElement a)
    {
        var mapping = a.GetProperty("mapping");
        if (mapping.ValueKind != JsonValueKind.Object || mapping.EnumerateObject().Count()>MaxColumns || mapping.GetRawText().Length>MaxText)
            throw Error("mapping 需为最多 128 项的对象");
        var renames = mapping.EnumerateObject().ToDictionary(p => p.Name, p => StringValue(p.Value, p.Name));
        return JsonResult(Rows(a).Select(row =>
        {
            var result = new Dictionary<string, JsonElement>();
            foreach (var p in row.EnumerateObject())
                if (!result.TryAdd(renames.GetValueOrDefault(p.Name, p.Name), p.Value)) throw Error("重命名字段冲突");
            return result;
        }));
    }

    private static AiToolResult FillMissing(JsonElement a)
    {
        string column = StringArg(a, "column");
        var replacement = Parse(StringArg(a, "value"));
        return JsonResult(Rows(a).Select(row =>
        {
            var fields = Fields(row);
            if (!fields.TryGetValue(column, out var v) || v.ValueKind == JsonValueKind.Null) fields[column] = replacement;
            return fields;
        }));
    }

    private static AiToolResult ColumnValues(JsonElement a)
    {
        string column = StringArg(a, "column");
        return JsonResult(Rows(a).Select(row => Optional(row, column)));
    }

    private static AiToolResult Profile(JsonElement[] rows)
    {
        return JsonResult(Columns(rows).Select(column =>
        {
            var kinds = new Dictionary<JsonValueKind, int>();
            int present = 0;
            foreach (var row in rows)
                if (row.TryGetProperty(column, out var cell)) { present++; kinds[cell.ValueKind] = kinds.GetValueOrDefault(cell.ValueKind) + 1; }
            return new { column, present, missing = rows.Length - present, nullCount = kinds.GetValueOrDefault(JsonValueKind.Null), kinds };
        }));
    }

    private static AiToolResult AddIndex(JsonElement a)
    {
        string column = StringArg(a, "column", "index");
        int start = IntArg(a, "start", 0, int.MinValue, int.MaxValue);
        return JsonResult(Rows(a).Select((row, i) =>
        {
            var fields = Fields(row);
            if (!fields.TryAdd(column, JsonSerializer.SerializeToElement(checked(start + i)))) throw Error("索引列已存在");
            return fields;
        }));
    }

    private static AiToolResult Explode(JsonElement a)
    {
        string col = StringArg(a, "column");
        IEnumerable<Dictionary<string, JsonElement>> Expanded()
        {
            int count = 0;
            foreach (var row in Rows(a))
            {
                var cell = Required(row, col);
                if (cell.ValueKind != JsonValueKind.Array) throw Error("展开列必须为数组");
                foreach (var item in cell.EnumerateArray())
                {
                    if (++count>MaxRows) throw Error("展开后超过 2000 行");
                    var fields = Fields(row);
                    fields[col] = item;
                    yield return fields;
                }
            }
        }
        return JsonResult(Expanded());
    }

    private static AiToolResult CastColumn(JsonElement a)
    {
        string col = StringArg(a, "column"), type = StringArg(a, "type");
        if (type is not ("string" or "number" or "bool")) throw Error("type 仅支持 string、number、bool");
        return JsonResult(Rows(a).Select(row =>
        {
            var fields = Fields(row);
            if (!fields.TryGetValue(col, out var v) || v.ValueKind == JsonValueKind.Null) return fields;
            string text = v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText();
            fields[col] = type switch
            {
                "string" => JsonSerializer.SerializeToElement(text),
                "number" when decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => JsonSerializer.SerializeToElement(number),
                "bool" when bool.TryParse(text, out bool b) => JsonSerializer.SerializeToElement(b),
                _ => throw Error("无法将单元格转换为 " + type)
            };
            return fields;
        }));
    }

    private static AiToolResult DiffRows(JsonElement a)
    {
        string key = StringArg(a, "key");
        Dictionary<string, JsonElement> Keyed(string name)
        {
            var map = new Dictionary<string, JsonElement>();
            foreach (var row in Rows(a, name))
                if (!map.TryAdd(ScalarKey(Required(row, key)), row)) throw Error(name + " 存在重复匹配键");
            return map;
        }
        var before = Keyed("before");
        var after = Keyed("after");
        var changed = after.Where(pair => before.TryGetValue(pair.Key, out var old) &&
            !System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(old.GetRawText()), System.Text.Json.Nodes.JsonNode.Parse(pair.Value.GetRawText())))
            .Select(pair => new { before = before[pair.Key], after = pair.Value });
        return JsonResult(new { added = after.Where(p => !before.ContainsKey(p.Key)).Select(p => p.Value),
            removed = before.Where(p => !after.ContainsKey(p.Key)).Select(p => p.Value), changed });
    }
}
