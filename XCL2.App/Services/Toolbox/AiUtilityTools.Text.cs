using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XCL2.App.Services;

internal static partial class AiUtilityTools
{
    private static readonly Regex Words = new(@"[\p{L}\p{M}\p{N}]+", RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(250));

    private static void RegisterText(AiToolRegistry r)
    {
        r.Add("text_measure", "utility", "统计文本的 UTF-8 字节、UTF-16 长度、Unicode 码点、字素、连续字母数字词组和行数。", "text:string", AiToolScope.Pure,
            (c, a, ct) => Measure(Str(a, "text")));
        r.Add("text_find_literal", "utility", "查找不重叠的字面匹配，返回总数和前 limit 个位置（UTF-16 下标从 0 开始）。", "text:string find:string ignore_case?:bool limit?:int", AiToolScope.Pure,
            (c, a, ct) => FindLiteral(a));
        r.Add("text_replace_literal", "utility", "按字面量替换所有不重叠的匹配，保留其余文本。", "text:string find:string replacement:string ignore_case?:bool", AiToolScope.Pure,
            (c, a, ct) => ReplaceLiteral(a));
        r.Add("text_excerpt", "utility", "从文本中摘取连续的指定行。start_line 从 1 开始。", "text:string start_line:int count:int", AiToolScope.Pure,
            (c, a, ct) => Excerpt(a));
        r.Add("text_split_chunks", "utility", "按 Unicode 字素边界切块，可用 overlap 指定相邻块的重复字素数。最多 512 块。", "text:string size:int overlap?:int", AiToolScope.Pure,
            (c, a, ct) => SplitChunks(a));
        r.Add("text_diff_lines", "utility", "按行比较前后文本，返回增删行及其行号，每段最多 500 行。", "before:string after:string", AiToolScope.Pure,
            (c, a, ct) => DiffLines(a, ct));
        r.Add("text_filter_lines", "utility", "筛选包含指定片段的行。invert=true 时保留不匹配的行。", "text:string contains:string invert?:bool ignore_case?:bool", AiToolScope.Pure,
            (c, a, ct) => AiToolResult.Text(string.Join("\n", FilterLines(a))));
        r.Add("text_sort_lines", "utility", "按 ordinal 顺序对文本行稳定排序，可降序或忽略大小写。", "text:string descending?:bool ignore_case?:bool", AiToolScope.Pure,
            (c, a, ct) => SortLines(a));
        r.Add("text_unique_lines", "utility", "删除重复行并保留首次出现的顺序。", "text:string ignore_case?:bool", AiToolScope.Pure,
            (c, a, ct) => AiToolResult.Text(string.Join("\n", Lines(Str(a, "text")).Distinct(LineComparer(a)))));
        r.Add("text_normalize_whitespace", "utility", "逐行折叠连续空白并移除行首尾空白，可删除空白行。", "text:string remove_blank_lines?:bool", AiToolScope.Pure,
            (c, a, ct) => NormalizeWhitespace(a));
        r.Add("text_indent", "utility", "给每行增加 spaces 个空格。spaces 为负数时最多移除相应数量的前导空格。", "text:string spaces:int", AiToolScope.Pure,
            (c, a, ct) => Indent(a));
        r.Add("text_word_frequency", "utility", "按出现次数统计连续 Unicode 字母数字词组，默认返回前 20 个。", "text:string ignore_case?:bool limit?:int", AiToolScope.Pure,
            (c, a, ct) => WordFrequency(a));
        r.Add("text_wrap", "utility", "按指定字素数硬换行，保留现有换行，适合控制长行长度。", "text:string width:int", AiToolScope.Pure,
            (c, a, ct) => Wrap(a));
        r.Add("text_unicode_info", "utility", "列出文本的 Unicode 码点、字符、类别和 UTF-16 起始下标。默认前 100 个。", "text:string limit?:int", AiToolScope.Pure,
            (c, a, ct) => UnicodeInfo(a));
        r.Add("text_unicode_normalize", "utility", "将文本按 NFC、NFD、NFKC 或 NFKD 规格正规化。", "text:string form:string", AiToolScope.Pure,
            (c, a, ct) => UnicodeNormalize(a));
        r.Add("text_compare_similarity", "utility", "按 Unicode 码点计算两个短文本的 Levenshtein 编辑距离及归一化相似度，每段最多 1024 个码点。", "left:string right:string", AiToolScope.Pure,
            (c, a, ct) => Similarity(a, ct));
        r.Add("text_extract_between", "utility", "提取成对字面分隔符之间的非嵌套文本，默认最多 50 段。", "text:string open:string close:string limit?:int", AiToolScope.Pure,
            (c, a, ct) => Between(a));
        r.Add("text_number_lines", "utility", "为文本添加对齐的行号，可设置起始行号。", "text:string start?:int", AiToolScope.Pure,
            (c, a, ct) => NumberLines(a));
        r.Add("text_regex_matches", "utility", "使用 .NET 线性时间正则子集查找文本，返回匹配值、UTF-16 下标和长度；不支持回溯引用、前后断言。", "text:string pattern:string ignore_case?:bool limit?:int", AiToolScope.Pure,
            (c, a, ct) => RegexMatches(a, ct));
        r.Add("text_change_case", "utility", "按 invariant 规则转换字符串大小写，mode 为 upper 或 lower。", "text:string mode:string", AiToolScope.Pure,
            (c, a, ct) => ChangeCase(a));
    }

    private static AiToolResult Measure(string text) => AiToolResult.Json(new
    {
        utf8_bytes = StrictUtf8.GetByteCount(text), utf16_units = text.Length,
        code_points = text.EnumerateRunes().Count(), graphemes = new StringInfo(text).LengthInTextElements,
        word_groups = Words.Count(text), lines = text.Length == 0 ? 0 : Lines(text).Length
    });

    private static AiToolResult FindLiteral(JsonElement a)
    {
        var text = Str(a, "text");
        var find = Nonempty(a, "find");
        var mode = Comparison(a);
        var limit = IntIn(a, "limit", 1, 512, 100);
        var offsets = new List<int>();
        int count = 0, offset = 0;
        while ((offset = text.IndexOf(find, offset, mode)) >= 0)
        {
            if (count++ < limit) offsets.Add(offset);
            offset += find.Length;
        }
        return AiToolResult.Json(new { count, offsets, truncated = count > offsets.Count });
    }

    private static AiToolResult ReplaceLiteral(JsonElement a)
    {
        var text = Str(a, "text");
        var find = Nonempty(a, "find");
        var replacement = Str(a, "replacement");
        var mode = Comparison(a);
        int next = 0, index;
        var output = new StringBuilder();
        while ((index = text.IndexOf(find, next, mode)) >= 0)
        {
            if ((long)output.Length + index - next + replacement.Length > TextLimit)
                throw new ArgumentException("替换结果过大，请分段操作。");
            output.Append(text, next, index - next).Append(replacement);
            next = index + find.Length;
        }
        return AiToolResult.Text(Bounded(output.Append(text, next, text.Length - next).ToString()));
    }

    private static AiToolResult Excerpt(JsonElement a)
    {
        var lines = Lines(Str(a, "text"));
        var start = IntIn(a, "start_line", 1, lines.Length);
        var count = IntIn(a, "count", 1, TextLimit + 1);
        return AiToolResult.Text(string.Join("\n", lines, start - 1, Math.Min(count, lines.Length - start + 1)));
    }

    private static AiToolResult SplitChunks(JsonElement a)
    {
        var text = Str(a, "text");
        var size = IntIn(a, "size", 1, TextLimit);
        var overlap = IntIn(a, "overlap", 0, size - 1, 0);
        var starts = StringInfo.ParseCombiningCharacters(text);
        var chunks = new List<string>();
        int emitted = 0;
        for (int i = 0; i < starts.Length; i += size - overlap)
        {
            int end = i + size < starts.Length ? starts[i + size] : text.Length;
            emitted += end - starts[i];
            if (chunks.Count >= 512 || emitted > 2 * TextLimit)
                throw new ArgumentException("切块结果过多，请增大 size 或减少 overlap。");
            chunks.Add(text[starts[i]..end]);
            if (end == text.Length) break;
        }
        return AiToolResult.Json(chunks);
    }

    private static AiToolResult DiffLines(JsonElement a, CancellationToken ct)
    {
        var beforeText = Str(a, "before");
        var afterText = Str(a, "after");
        var before = beforeText.Length == 0 ? Array.Empty<string>() : Lines(beforeText);
        var after = afterText.Length == 0 ? Array.Empty<string>() : Lines(afterText);
        if (before.Length > 500 || after.Length > 500)
            throw new ArgumentException("逐行比较每段最多 500 行。");
        var common = new ushort[before.Length + 1, after.Length + 1];
        for (var i = before.Length - 1; i >= 0; i--)
        {
            ct.ThrowIfCancellationRequested();
            for (var j = after.Length - 1; j >= 0; j--)
                common[i, j] = before[i] == after[j]
                    ? (ushort)(1 + common[i + 1, j + 1]) : Math.Max(common[i, j + 1], common[i + 1, j]);
        }
        var edits = new List<object>();
        int x = 0, y = 0;
        while (x < before.Length || y < after.Length)
        {
            if (x < before.Length && y < after.Length && before[x] == after[y]) { x++; y++; }
            else if (x < before.Length && (y == after.Length || common[x + 1, y] >= common[x, y + 1]))
                edits.Add(new { kind = "remove", old_line = x + 1, text = before[x++] });
            else edits.Add(new { kind = "add", new_line = y + 1, text = after[y++] });
        }
        return AiToolResult.Json(edits);
    }

    private static IEnumerable<string> FilterLines(JsonElement a)
    {
        var fragment = Str(a, "contains");
        var mode = Comparison(a);
        bool invert = Flag(a, "invert");
        return Lines(Str(a, "text")).Where(line => line.Contains(fragment, mode) != invert);
    }

    private static StringComparer LineComparer(JsonElement a) => Flag(a, "ignore_case")
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static AiToolResult SortLines(JsonElement a)
    {
        var comparer = LineComparer(a);
        var lines = Lines(Str(a, "text"));
        var sorted = Flag(a, "descending") ? lines.OrderByDescending(l => l, comparer) : lines.OrderBy(l => l, comparer);
        return AiToolResult.Text(string.Join("\n", sorted));
    }

    private static AiToolResult NormalizeWhitespace(JsonElement a)
    {
        var lines = Lines(Str(a, "text")).Select(l => string.Join(" ", l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
        if (Flag(a, "remove_blank_lines")) lines = lines.Where(l => l.Length != 0);
        return AiToolResult.Text(string.Join("\n", lines));
    }

    private static AiToolResult Indent(JsonElement a)
    {
        var text = Str(a, "text");
        var lines = Lines(text);
        var spaces = IntIn(a, "spaces", -128, 128);
        if (spaces > 0 && text.Length + (long)lines.Length * spaces > TextLimit)
            throw new ArgumentException("缩进结果过长。");
        var prefix = new string(' ', Math.Max(spaces, 0));
        return AiToolResult.Text(string.Join("\n", lines.Select(l => spaces >= 0 ? prefix + l :
            l[Math.Min(-spaces, l.Length - l.TrimStart(' ').Length)..])));
    }

    private static AiToolResult WordFrequency(JsonElement a)
    {
        var text = Str(a, "text");
        var comparer = LineComparer(a);
        var limit = IntIn(a, "limit", 1, 200, 20);
        var counts = new Dictionary<string, int>(comparer);
        foreach (var match in Words.EnumerateMatches(text))
        {
            var word = text.Substring(match.Index, match.Length);
            counts[word] = counts.GetValueOrDefault(word) + 1;
        }
        return AiToolResult.Json(counts.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.Ordinal)
            .Take(limit).Select(k => new { word = k.Key, count = k.Value }));
    }

    private static AiToolResult Wrap(JsonElement a)
    {
        var width = IntIn(a, "width", 1, 4096);
        var output = new List<string>();
        foreach (var line in Lines(Str(a, "text")))
        {
            var starts = StringInfo.ParseCombiningCharacters(line);
            if (starts.Length == 0) output.Add("");
            for (var i = 0; i < starts.Length; i += width)
            {
                var end = i + width < starts.Length ? starts[i + width] : line.Length;
                output.Add(line[starts[i]..end]);
            }
        }
        return AiToolResult.Text(Bounded(string.Join("\n", output)));
    }

    private static AiToolResult UnicodeInfo(JsonElement a)
    {
        var text = Str(a, "text");
        var limit = IntIn(a, "limit", 1, 256, 100);
        var items = new List<object>();
        int offset = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (items.Count == limit) break;
            items.Add(new { offset, character = rune.ToString(), code = $"U+{rune.Value:X4}", category = Rune.GetUnicodeCategory(rune).ToString() });
            offset += rune.Utf16SequenceLength;
        }
        return AiToolResult.Json(new { items, truncated = offset < text.Length });
    }

    private static AiToolResult UnicodeNormalize(JsonElement a)
    {
        var form = Choice(a, "form", "") switch
        {
            "nfc" => NormalizationForm.FormC, "nfd" => NormalizationForm.FormD,
            "nfkc" => NormalizationForm.FormKC, "nfkd" => NormalizationForm.FormKD,
            _ => throw new ArgumentException("form 应为 NFC、NFD、NFKC 或 NFKD。")
        };
        return AiToolResult.Text(Bounded(Str(a, "text").Normalize(form)));
    }

    private static AiToolResult Similarity(JsonElement a, CancellationToken ct)
    {
        var left = Str(a, "left", 2048).EnumerateRunes().ToArray();
        var right = Str(a, "right", 2048).EnumerateRunes().ToArray();
        if (left.Length > 1024 || right.Length > 1024) throw new ArgumentException("每段最多 1024 个码点。");
        var previous = Enumerable.Range(0, right.Length + 1).ToArray();
        var next = new int[right.Length + 1];
        for (var i = 1; i <= left.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            next[0] = i;
            for (var j = 1; j <= right.Length; j++)
                next[j] = Math.Min(previous[j - 1] + (left[i - 1] == right[j - 1] ? 0 : 1), Math.Min(previous[j], next[j - 1]) + 1);
            (previous, next) = (next, previous);
        }
        int distance = previous[^1], length = Math.Max(left.Length, right.Length);
        return AiToolResult.Json(new { distance, similarity = length == 0 ? 1.0 : 1.0 - (double)distance / length });
    }

    private static AiToolResult Between(JsonElement a)
    {
        var text = Str(a, "text");
        var open = Nonempty(a, "open");
        var close = Nonempty(a, "close");
        int limit = IntIn(a, "limit", 1, 512, 50), pos = 0;
        var matches = new List<string>();
        while ((pos = text.IndexOf(open, pos, StringComparison.Ordinal)) >= 0)
        {
            pos += open.Length;
            var end = text.IndexOf(close, pos, StringComparison.Ordinal);
            if (end < 0) break;
            if (matches.Count == limit) return AiToolResult.Json(new { matches, truncated = true });
            matches.Add(text[pos..end]);
            pos = end + close.Length;
        }
        return AiToolResult.Json(new { matches, truncated = false });
    }

    private static AiToolResult NumberLines(JsonElement a)
    {
        int start = IntIn(a, "start", 0, 10_000_000, 1);
        var lines = Lines(Str(a, "text"));
        var width = (start + lines.Length - 1).ToString(Invariant).Length;
        return AiToolResult.Text(Bounded(string.Join("\n", lines.Select((l, i) => (start + i).ToString(Invariant).PadLeft(width) + " | " + l))));
    }

    private static AiToolResult RegexMatches(JsonElement a, CancellationToken ct)
    {
        var pattern = Nonempty(a, "pattern", 512);
        var text = Str(a, "text");
        var options = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;
        if (Flag(a, "ignore_case")) options |= RegexOptions.IgnoreCase;
        var regex = new Regex(pattern, options, TimeSpan.FromMilliseconds(250));
        var limit = IntIn(a, "limit", 1, 256, 50);
        var matches = new List<object>();
        foreach (var match in regex.EnumerateMatches(text))
        {
            ct.ThrowIfCancellationRequested();
            if (matches.Count == limit) return AiToolResult.Json(new { matches, truncated = true });
            matches.Add(new { offset = match.Index, length = match.Length, value = text.Substring(match.Index, match.Length) });
        }
        return AiToolResult.Json(new { matches, truncated = false });
    }

    private static AiToolResult ChangeCase(JsonElement a)
    {
        var text = Str(a, "text");
        return AiToolResult.Text(Choice(a, "mode", "") switch
        {
            "upper" => text.ToUpperInvariant(), "lower" => text.ToLowerInvariant(),
            _ => throw new ArgumentException("mode 应为 upper 或 lower。")
        });
    }
}
