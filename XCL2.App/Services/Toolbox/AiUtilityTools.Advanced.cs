using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XCL2.App.Services;

/// <summary>Fifty bounded, deterministic local utilities. No network, shell or implicit workspace access.</summary>
internal static partial class AiUtilityTools
{
    private static void RegisterAdvanced(AiToolRegistry r)
    {
        r.Add("text_slugify", "utility", "将文本转为 URL 友好短标识，空白变连字符。", "text:string", AiToolScope.Pure, (c, a, ct) => Advanced("text_slugify", a, ct));
        r.Add("text_strip_accents", "utility", "去除带音标的组合符号。", "text:string", AiToolScope.Pure, (c, a, ct) => Advanced("text_strip_accents", a, ct));
        r.Add("text_reverse_graphemes", "utility", "按 Unicode 字素倒序文本，避免拆开表情符号。", "text:string", AiToolScope.Pure, (c, a, ct) => Advanced("text_reverse_graphemes", a, ct));
        r.Add("text_common_prefix", "utility", "返回两个字符串最长相同的开头。", "left:string right:string", AiToolScope.Pure, (c, a, ct) => Advanced("text_common_prefix", a, ct));
        r.Add("text_common_suffix", "utility", "返回两个字符串最长相同的末尾。", "left:string right:string", AiToolScope.Pure, (c, a, ct) => Advanced("text_common_suffix", a, ct));
        r.Add("text_trim_lines", "utility", "逐行去掉首尾空白。", "text:string", AiToolScope.Pure, (c, a, ct) => Advanced("text_trim_lines", a, ct));
        r.Add("text_tabs_to_spaces", "utility", "展开 tab 字符为给定数量的空格。", "text:string spaces?:int", AiToolScope.Pure, (c, a, ct) => Advanced("text_tabs_to_spaces", a, ct));
        r.Add("text_quote_lines", "utility", "逐行添加引用标记（>）。", "text:string", AiToolScope.Pure, (c, a, ct) => Advanced("text_quote_lines", a, ct));
        r.Add("text_surround_lines", "utility", "为每行添加前后缀。", "text:string prefix:string suffix:string", AiToolScope.Pure, (c, a, ct) => Advanced("text_surround_lines", a, ct));
        r.Add("text_starts_with", "utility", "检查文本是否以前缀开头。", "text:string prefix:string ignore_case?:bool", AiToolScope.Pure, (c, a, ct) => Advanced("text_starts_with", a, ct));
        r.Add("text_ends_with", "utility", "检查文本是否以后缀结尾。", "text:string suffix:string ignore_case?:bool", AiToolScope.Pure, (c, a, ct) => Advanced("text_ends_with", a, ct));
        r.Add("text_extract_numbers", "utility", "提取文本中的有符号整数和小数。", "text:string limit?:int", AiToolScope.Pure, (c, a, ct) => Advanced("text_extract_numbers", a, ct));
        r.Add("text_extract_urls", "utility", "提取 http 和 https URL。", "text:string limit?:int", AiToolScope.Pure, (c, a, ct) => Advanced("text_extract_urls", a, ct));
        r.Add("text_extract_emails", "utility", "提取常见格式的电子邮件地址。", "text:string limit?:int", AiToolScope.Pure, (c, a, ct) => Advanced("text_extract_emails", a, ct));
        r.Add("text_mask_pattern", "utility", "使用替换文字遮蔽匹配正则的敏感片段。", "text:string pattern:string replacement?:string", AiToolScope.Pure, (c, a, ct) => Advanced("text_mask_pattern", a, ct));
        r.Add("text_regex_replace", "utility", "有限时间内执行正则替换（拒绝复杂回溯）。", "text:string pattern:string replacement:string", AiToolScope.Pure, (c, a, ct) => Advanced("text_regex_replace", a, ct));
        r.Add("text_markdown_headings", "utility", "提取 Markdown ATX 标题与行号。", "text:string", AiToolScope.Pure, (c, a, ct) => Advanced("text_markdown_headings", a, ct));
        r.Add("text_markdown_links", "utility", "提取 Markdown 行内链接及 URL。", "text:string limit?:int", AiToolScope.Pure, (c, a, ct) => Advanced("text_markdown_links", a, ct));
        r.Add("text_markdown_toc", "utility", "从 Markdown 标题生成缩进目录。", "text:string", AiToolScope.Pure, (c, a, ct) => Advanced("text_markdown_toc", a, ct));
        r.Add("text_sentence_count", "utility", "粗略统计句子数（标点分割）。", "text:string", AiToolScope.Pure, (c, a, ct) => Advanced("text_sentence_count", a, ct));
        r.Add("text_char_histogram", "utility", "按 Unicode 字符计数，取高频前 N 项。", "text:string limit?:int", AiToolScope.Pure, (c, a, ct) => Advanced("text_char_histogram", a, ct));
        r.Add("text_split_words", "utility", "按 Unicode 字母数字分词，返回前 N 项。", "text:string limit?:int", AiToolScope.Pure, (c, a, ct) => Advanced("text_split_words", a, ct));
        r.Add("text_pick_lines", "utility", "抽取指定的行号（从 1 开始）。", "text:string lines:array", AiToolScope.Pure, (c, a, ct) => Advanced("text_pick_lines", a, ct));
        r.Add("text_duplicate_lines", "utility", "把每行重复 N 次（有数量上限）。", "text:string times:int", AiToolScope.Pure, (c, a, ct) => Advanced("text_duplicate_lines", a, ct));
        r.Add("text_nonempty_line_count", "utility", "统计有内容行数及空白行数。", "text:string", AiToolScope.Pure, (c, a, ct) => Advanced("text_nonempty_line_count", a, ct));
        r.Add("math_gcd", "utility", "计算两个整数最大公约数。", "a:int b:int", AiToolScope.Pure, (c, a, ct) => Advanced("math_gcd", a, ct));
        r.Add("math_lcm", "utility", "计算两个整数最小公倍数。", "a:int b:int", AiToolScope.Pure, (c, a, ct) => Advanced("math_lcm", a, ct));
        r.Add("math_factorize", "utility", "分解正整数为质因子。", "value:int", AiToolScope.Pure, (c, a, ct) => Advanced("math_factorize", a, ct));
        r.Add("math_prime_check", "utility", "判断正整数是否质数。", "value:int", AiToolScope.Pure, (c, a, ct) => Advanced("math_prime_check", a, ct));
        r.Add("math_divisors", "utility", "枚举正整数的所有约数。", "value:int", AiToolScope.Pure, (c, a, ct) => Advanced("math_divisors", a, ct));
        r.Add("math_percent_change", "utility", "计算从 old 到 current 的百分比变化。", "old:number current:number", AiToolScope.Pure, (c, a, ct) => Advanced("math_percent_change", a, ct));
        r.Add("math_harmonic_mean", "utility", "计算正数序列的调和平均数。", "values:array", AiToolScope.Pure, (c, a, ct) => Advanced("math_harmonic_mean", a, ct));
        r.Add("math_median_absolute_deviation", "utility", "计算数值样本的中位数绝对偏差。", "values:array", AiToolScope.Pure, (c, a, ct) => Advanced("math_median_absolute_deviation", a, ct));
        r.Add("math_interquartile_range", "utility", "计算数值序列的四分位距（Q3 减 Q1）。", "values:array", AiToolScope.Pure, (c, a, ct) => Advanced("math_interquartile_range", a, ct));
        r.Add("math_interpolate", "utility", "在两个端点之间作线性插值。", "start:number end:number fraction:number", AiToolScope.Pure, (c, a, ct) => Advanced("math_interpolate", a, ct));
        r.Add("math_clamp", "utility", "将数值限制在最小、最大值之间。", "value:number min:number max:number", AiToolScope.Pure, (c, a, ct) => Advanced("math_clamp", a, ct));
        r.Add("math_sequence", "utility", "产生有上限的等差数列。", "start:number step:number count:int", AiToolScope.Pure, (c, a, ct) => Advanced("math_sequence", a, ct));
        r.Add("math_round_to_step", "utility", "将数值舍入到最接近的正步长倍数。", "value:number step:number", AiToolScope.Pure, (c, a, ct) => Advanced("math_round_to_step", a, ct));
        r.Add("math_base_convert", "utility", "转换十进制整数到 2–36 进制字符串。", "value:int radix:int", AiToolScope.Pure, (c, a, ct) => Advanced("math_base_convert", a, ct));
        r.Add("math_cumulative_sum", "utility", "输出数值序列的逐项累计和。", "values:array", AiToolScope.Pure, (c, a, ct) => Advanced("math_cumulative_sum", a, ct));
        r.Add("date_weekday", "utility", "获得 ISO 日期的星期、星期序号。", "date:string", AiToolScope.Pure, (c, a, ct) => Advanced("date_weekday", a, ct));
        r.Add("date_difference", "utility", "计算两个 ISO 日期相差的整天数。", "start:string end:string", AiToolScope.Pure, (c, a, ct) => Advanced("date_difference", a, ct));
        r.Add("date_shift", "utility", "将 ISO 日期移动给定天数。", "date:string days:int", AiToolScope.Pure, (c, a, ct) => Advanced("date_shift", a, ct));
        r.Add("date_iso_week", "utility", "查询 ISO-8601 周数和周所在年份。", "date:string", AiToolScope.Pure, (c, a, ct) => Advanced("date_iso_week", a, ct));
        r.Add("time_unix_to_iso", "utility", "Unix 秒时间戳转换为 ISO UTC 时间。", "seconds:number", AiToolScope.Pure, (c, a, ct) => Advanced("time_unix_to_iso", a, ct));
        r.Add("time_iso_to_unix", "utility", "ISO 带时区时间转换为 Unix 秒。", "timestamp:string", AiToolScope.Pure, (c, a, ct) => Advanced("time_iso_to_unix", a, ct));
        r.Add("mc_ticks_to_clock", "utility", "Minecraft 世界时间刻转换为游戏钟点。", "ticks:int", AiToolScope.Pure, (c, a, ct) => Advanced("mc_ticks_to_clock", a, ct));
        r.Add("mc_clock_to_ticks", "utility", "Minecraft 小时分钟转换为世界时间刻。", "hour:int minute:int", AiToolScope.Pure, (c, a, ct) => Advanced("mc_clock_to_ticks", a, ct));
        r.Add("data_object_keys", "data", "返回 JSON 对象的属性名列表。", "value:object", AiToolScope.Pure, (c, a, ct) => Advanced("data_object_keys", a, ct));
        r.Add("data_array_sample", "data", "按可复现随机种子从 JSON 数组选取 N 项。", "items:array count:int seed?:int", AiToolScope.Pure, (c, a, ct) => Advanced("data_array_sample", a, ct));
    }

    private static AiToolResult Advanced(string name, JsonElement a, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return name switch
        {
            "text_slugify" => AiToolResult.Text(Slug(Str(a, "text"))),
            "text_strip_accents" => AiToolResult.Text(StripAccents(Str(a, "text"))),
            "text_reverse_graphemes" => AiToolResult.Text(string.Concat(System.Linq.Enumerable.Reverse(TextElements(Str(a, "text"))))),
            "text_common_prefix" => AiToolResult.Text(Common(Str(a,"left"), Str(a,"right"), false)),
            "text_common_suffix" => AiToolResult.Text(Common(Str(a,"left"), Str(a,"right"), true)),
            "text_trim_lines" => AiToolResult.Text(string.Join("\n", Lines(Str(a,"text")).Select(x => x.Trim()))),
            "text_tabs_to_spaces" => AiToolResult.Text(Str(a,"text").Replace("\t", new string(' ', IntIn(a,"spaces",1,16,4)))),
            "text_quote_lines" => AiToolResult.Text(string.Join("\n", Lines(Str(a,"text")).Select(x => "> " + x))),
            "text_surround_lines" => AiToolResult.Text(Bounded(string.Join("\n", Lines(Str(a,"text")).Select(x => Str(a,"prefix",128)+x+Str(a,"suffix",128))))),
            "text_starts_with" => AiToolResult.Json(new { matches = Str(a,"text").StartsWith(Str(a,"prefix"), Comparison(a)) }),
            "text_ends_with" => AiToolResult.Json(new { matches = Str(a,"text").EndsWith(Str(a,"suffix"), Comparison(a)) }),
            "text_extract_numbers" => AiToolResult.Json(Matches(a, @"[-+]?(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)", IntIn(a,"limit",1,500,100))),
            "text_extract_urls" => AiToolResult.Json(Matches(a, @"https?://[^\s<>()]+", IntIn(a,"limit",1,500,100))),
            "text_extract_emails" => AiToolResult.Json(Matches(a, @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", IntIn(a,"limit",1,500,100))),
            "text_mask_pattern" => AiToolResult.Text(ReplaceRegex(a,true)),
            "text_regex_replace" => AiToolResult.Text(ReplaceRegex(a,false)),
            "text_markdown_headings" => AiToolResult.Json(Headings(Str(a,"text"))),
            "text_markdown_links" => AiToolResult.Json(MarkdownLinks(a)),
            "text_markdown_toc" => AiToolResult.Text(string.Join("\n", Headings(Str(a,"text")).Select(h => new string(' ', (h.Level-1)*2) + "- " + h.Title))),
            "text_sentence_count" => AiToolResult.Json(new { sentences = Regex.Split(Str(a,"text"), @"[.!?。！？]+", RegexOptions.NonBacktracking, RegexTimeout).Count(x => !string.IsNullOrWhiteSpace(x)) }),
            "text_char_histogram" => AiToolResult.Json(Codepoints(Str(a,"text")).GroupBy(x=>x).OrderByDescending(g=>g.Count()).ThenBy(g=>g.Key).Take(IntIn(a,"limit",1,100,20)).Select(g=>new{character=char.ConvertFromUtf32(g.Key),count=g.Count()}).ToArray()),
            "text_split_words" => AiToolResult.Json(Regex.Matches(Str(a,"text"), @"[\p{L}\p{N}]+", RegexOptions.NonBacktracking,RegexTimeout).Cast<Match>().Take(IntIn(a,"limit",1,500,100)).Select(m=>m.Value).ToArray()),
            "text_pick_lines" => AiToolResult.Text(PickLines(a)),
            "text_duplicate_lines" => AiToolResult.Text(Bounded(string.Join("\n", Lines(Str(a,"text")).SelectMany(x=>Enumerable.Repeat(x,IntIn(a,"times",1,20))))) ),
            "text_nonempty_line_count" => AiToolResult.Json(LineStats(Str(a,"text"))),
            "math_gcd" => AiToolResult.Json(new{ gcd=Gcd(RequiredInt(a,"a"), RequiredInt(a,"b")) }),
            "math_lcm" => AiToolResult.Json(new{ lcm=Lcm(RequiredInt(a,"a"), RequiredInt(a,"b")) }),
            "math_factorize" => AiToolResult.Json(Factors(Positive(a,"value"))),
            "math_prime_check" => AiToolResult.Json(new { is_prime=IsPrime(Positive(a,"value")) }),
            "math_divisors" => AiToolResult.Json(Divisors(Positive(a,"value"))),
            "math_percent_change" => AiToolResult.Json(new { percentage=PercentChange(Number(a,"old"), Number(a,"current")) }),
            "math_harmonic_mean" => AiToolResult.Json(new { harmonic_mean=Harmonic(NumericArray(a,"values")) }),
            "math_median_absolute_deviation" => AiToolResult.Json(new{ mad=Mad(NumericArray(a,"values")) }),
            "math_interquartile_range" => AiToolResult.Json(new { iqr=Iqr(NumericArray(a,"values")) }),
            "math_interpolate" => AiToolResult.Json(new{ value=Finite(Number(a,"start")+(Number(a,"end")-Number(a,"start"))*Number(a,"fraction")) }),
            "math_clamp" => AiToolResult.Json(new{ value=Clamp(a) }),
            "math_sequence" => AiToolResult.Json(Sequence(a)),
            "math_round_to_step" => AiToolResult.Json(new { value=RoundStep(a) }),
            "math_base_convert" => AiToolResult.Json(new { digits=ConvertBase(a) }),
            "math_cumulative_sum" => AiToolResult.Json(RunningTotal(NumericArray(a,"values"))),
            "date_weekday" => AiToolResult.Json(new { day=IsoDate(a,"date").DayOfWeek.ToString(), iso_day=(int)IsoDate(a,"date").DayOfWeek==0?7:(int)IsoDate(a,"date").DayOfWeek }),
            "date_difference" => AiToolResult.Json(new { days=(IsoDate(a,"end").DayNumber - IsoDate(a,"start").DayNumber) }),
            "date_shift" => AiToolResult.Json(new { date=ShiftDate(a) }),
            "date_iso_week" => AiToolResult.Json(new{week=ISOWeek.GetWeekOfYear(IsoDate(a,"date").ToDateTime(TimeOnly.MinValue)),year=ISOWeek.GetYear(IsoDate(a,"date").ToDateTime(TimeOnly.MinValue)) }),
            "time_unix_to_iso" => AiToolResult.Json(new { timestamp=UnixToDate(a) }),
            "time_iso_to_unix" => AiToolResult.Json(new { seconds=DateToUnix(a) }),
            "mc_ticks_to_clock" => AiToolResult.Json(McTicksToClock(a)),
            "mc_clock_to_ticks" => AiToolResult.Json(McClockToTicks(a)),
            "data_object_keys" => AiToolResult.Json(a.GetProperty("value").EnumerateObject().Select(p=>p.Name).ToArray()),
            "data_array_sample" => AiToolResult.Json(Sample(a)),
            _ => throw new ArgumentException("未知工具：" + name)
        };
    }

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);
    private static int RequiredInt(JsonElement a, string key) => a.GetProperty(key).GetInt32();
    private static int Positive(JsonElement a,string key)
    {
        var v=RequiredInt(a,key);
        if (v<1 || v>1_000_000_000) throw new ArgumentOutOfRangeException(key,"必须是 1–1000000000 的整数");
        return v;
    }
    private static int[] Codepoints(string text)
    {
        var values = new List<int>();
        foreach (var rune in text.EnumerateRunes()) values.Add(rune.Value);
        return values.ToArray();
    }
    private static string[] TextElements(string s)
    {
        var array=new List<string>();
        var it=StringInfo.GetTextElementEnumerator(s);
        while(it.MoveNext()) array.Add((string)it.Current!);
        return array.ToArray();
    }
    private static string Slug(string s)
    {
        s=StripAccents(s).ToLowerInvariant();
        var result=new StringBuilder();
        foreach(var ch in s)
        {
            if(char.IsLetterOrDigit(ch)) result.Append(ch);
            else if (result.Length>0 && result[result.Length-1]!='-') result.Append('-');
        }
        return result.ToString().Trim('-');
    }
    private static string StripAccents(string s) => new string(s.Normalize(NormalizationForm.FormD)
        .Where(c=>CharUnicodeInfo.GetUnicodeCategory(c)!=UnicodeCategory.NonSpacingMark).ToArray()).Normalize(NormalizationForm.FormC);
    private static string Common(string a, string b, bool suffix)
    {
        int count=0, limit=Math.Min(a.Length,b.Length);
        while(count<limit && (suffix?a[^(count+1)]==b[^(count+1)]:a[count]==b[count])) count++;
        return suffix ? a[^count..] : a[..count];
    }
    private static string[] Matches(JsonElement a,string pattern,int limit) => Regex.Matches(Str(a,"text"),pattern,RegexOptions.NonBacktracking,RegexTimeout)
        .Cast<Match>().Take(limit).Select(m=>m.Value.TrimEnd('.',',',';',':')).ToArray();
    private static string ReplaceRegex(JsonElement a,bool masking)
    {
        var pattern=Nonempty(a,"pattern",200);
        var replacement=masking ? (a.TryGetProperty("replacement",out _)?Str(a,"replacement",128):"***") : Str(a,"replacement",4096);
        var r=new Regex(pattern,RegexOptions.NonBacktracking,RegexTimeout);
        return Bounded(r.Replace(Str(a,"text"), _ => replacement));
    }
    private sealed record Heading(int Line,int Level,string Title);
    private static Heading[] Headings(string text)
    {
        var rows=Lines(text); var results=new List<Heading>();
        for(int i=0;i<rows.Length && results.Count<500;i++)
        {
            var m=Regex.Match(rows[i],@"^(#{1,6})\s+(.+?)(?:\s+#+)?\s*$",RegexOptions.NonBacktracking,RegexTimeout);
            if(m.Success) results.Add(new Heading(i+1,m.Groups[1].Length,m.Groups[2].Value));
        }
        return results.ToArray();
    }
    private static object[] MarkdownLinks(JsonElement a)
    {
        return Regex.Matches(Str(a,"text"),@"\[([^]\r\n]{1,200})\]\((https?://[^)\s]{1,2000})\)",RegexOptions.NonBacktracking,RegexTimeout)
            .Cast<Match>().Take(IntIn(a,"limit",1,200,50)).Select(m=>(object)new{ text=m.Groups[1].Value, url=m.Groups[2].Value }).ToArray();
    }
    private static string PickLines(JsonElement a)
    {
        var rows=Lines(Str(a,"text")); var keys=a.GetProperty("lines");
        if(keys.GetArrayLength()>500) throw new ArgumentException("lines 最多 500 个行号。");
        var output=new List<string>();
        foreach(var v in keys.EnumerateArray())
        {
            if(v.ValueKind!=JsonValueKind.Number || !v.TryGetInt32(out var number) || number<1 || number>rows.Length)
                throw new ArgumentException("行号超出 1.."+rows.Length);
            output.Add(rows[number-1]);
        }
        return Bounded(string.Join("\n",output));
    }
    private static object LineStats(string text)
    {
        var lines=Lines(text);
        return new{nonempty=lines.Count(x=>!string.IsNullOrWhiteSpace(x)), blank=lines.Count(string.IsNullOrWhiteSpace)};
    }
    private static long Gcd(long a,long b)
    {
        a=Math.Abs(a); b=Math.Abs(b);
        while(b!=0) (a,b)=(b,a%b);
        return a;
    }
    private static long Lcm(int a,int b) => a==0||b==0?0:Math.Abs((a/Gcd(a,b))*(long)b);
    private static int[] Factors(int n)
    {
        var result=new List<int>();
        for(int p=2;(long)p*p<=n;p+=(p==2?1:2))
            while(n%p==0){result.Add(p);n/=p;}
        if(n>1)result.Add(n);
        return result.ToArray();
    }
    private static bool IsPrime(int n)
    {
        if(n<2)return false;
        for(int i=2;(long)i*i<=n;i++)if(n%i==0)return false;
        return true;
    }
    private static int[] Divisors(int n)
    {
        var set=new SortedSet<int>();
        for(int i=1;(long)i*i<=n;i++)if(n%i==0){set.Add(i);set.Add(n/i);}
        return set.ToArray();
    }
    private static double PercentChange(double old,double current)
    {
        if(old==0)throw new ArgumentException("old 不能为零。");
        return Finite((current-old)/Math.Abs(old)*100);
    }
    private static double[] NumericArray(JsonElement a,string key)
    {
        var values=a.GetProperty(key);
        if(values.ValueKind!=JsonValueKind.Array || values.GetArrayLength() is < 1 or > 4096)
            throw new ArgumentException(key+" 必须为 1–4096 项数组。");
        return values.EnumerateArray().Select(v=>v.ValueKind==JsonValueKind.Number?Finite(v.GetDouble()):throw new ArgumentException(key+" 有非数字项目。")).ToArray();
    }
    private static double Harmonic(double[] values)
    {
        if (values.Any(v => v <= 0)) throw new ArgumentException("values 必须全部为正数。");
        var denominator = values.Sum(v => 1 / v);
        return Finite(values.Length / Finite(denominator));
    }
    private static double Iqr(double[] values)
    {
        var lower = Percentile((double[])values.Clone(), 25);
        var upper = Percentile(values, 75);
        return Finite(upper - lower);
    }
    private static double Percentile(double[] values,double p)
    {
        if(p<0||p>100)throw new ArgumentException("percentile 取值 0–100。");
        Array.Sort(values);
        var index=p/100*(values.Length-1);var low=(int)Math.Floor(index);var high=(int)Math.Ceiling(index);
        return Finite(values[low]+(values[high]-values[low])*(index-low));
    }
    private static double Mad(double[] values)
    {
        var median=Percentile((double[])values.Clone(),50);
        return Percentile(values.Select(x=>Math.Abs(x-median)).ToArray(),50);
    }
    private static double Clamp(JsonElement a)
    {
        var min=Number(a,"min");var max=Number(a,"max");
        if(min>max)throw new ArgumentException("min 不能大于 max。");
        return Math.Clamp(Number(a,"value"),min,max);
    }
    private static double[] Sequence(JsonElement a)
    {
        var n=IntIn(a,"count",0,1024);var x=Number(a,"start");var step=Number(a,"step");
        return Enumerable.Range(0,n).Select(i=>Finite(x+step*i)).ToArray();
    }
    private static double RoundStep(JsonElement a)
    {
        var step=Number(a,"step");if(step<=0)throw new ArgumentException("step 必须大于零。");
        return Finite(Math.Round(Number(a,"value")/step,MidpointRounding.AwayFromZero)*step);
    }
    private static string ConvertBase(JsonElement a)
    {
        var n=(long)RequiredInt(a,"value");int radix=IntIn(a,"radix",2,36);
        const string digits="0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        if(n==0)return "0";bool minus=n<0;n=Math.Abs(n);
        var s="";while(n>0){s=digits[(int)(n%radix)]+s;n/=radix;}
        return minus?"-"+s:s;
    }
    private static double[] RunningTotal(double[] values)
    {
        double sum=0;return values.Select(v=>{sum=Finite(sum+v);return sum;}).ToArray();
    }
    private static DateOnly IsoDate(JsonElement a,string key)
    {
        if(!DateOnly.TryParseExact(Str(a,key,24),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))
            throw new ArgumentException(key+" 必须是 yyyy-MM-dd。");
        return date;
    }
    private static string ShiftDate(JsonElement a)
    {
        var days=RequiredInt(a,"days");
        if(days is < -365000 or > 365000)throw new ArgumentException("days 超过允许范围。");
        return IsoDate(a,"date").AddDays(days).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    }
    private static string UnixToDate(JsonElement a)
    {
        double seconds=Number(a,"seconds");
        if(seconds < -62135596800 || seconds > 253402300799) throw new ArgumentException("时间戳超出日期支持范围。");
        return DateTimeOffset.FromUnixTimeMilliseconds(checked((long)Math.Round(seconds*1000))).UtcDateTime.ToString("O",CultureInfo.InvariantCulture);
    }
    private static long DateToUnix(JsonElement a)
    {
        var text=Str(a,"timestamp",128);
        if(!DateTimeOffset.TryParse(text,CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)
            || !(text.EndsWith('Z') || Regex.IsMatch(text,@"[+-]\d\d:\d\d$",RegexOptions.NonBacktracking,RegexTimeout)))
            throw new ArgumentException("timestamp 必须包含时区偏移或 Z。");
        return date.ToUnixTimeSeconds();
    }
    private static object McTicksToClock(JsonElement a)
    {
        var ticks=RequiredInt(a,"ticks");
        var daytime=((ticks%24000)+24000)%24000;
        var minuteOfDay=(daytime*1440L/24000+360)%1440;
        return new{hour=(int)(minuteOfDay/60),minute=(int)(minuteOfDay%60),day=(long)Math.Floor(ticks/24000.0)};
    }
    private static object McClockToTicks(JsonElement a)
    {
        var h=IntIn(a,"hour",0,23);var m=IntIn(a,"minute",0,59);
        return new{ticks=((h*60+m-360+1440)%1440)*1000/60};
    }
    private static JsonElement[] Sample(JsonElement a)
    {
        var all=a.GetProperty("items");if(all.GetArrayLength()>4096)throw new ArgumentException("items 最多 4096 条。");
        var n=IntIn(a,"count",0,Math.Min(100,all.GetArrayLength()));
        var seed=a.TryGetProperty("seed",out var val)?val.GetInt32():0;
        var src=all.EnumerateArray().Select(e=>e.Clone()).ToArray();var random=new Random(seed);
        for(int i=0;i<n;i++){var j=random.Next(i,src.Length);(src[i],src[j])=(src[j],src[i]);}
        return src.Take(n).ToArray();
    }
}
