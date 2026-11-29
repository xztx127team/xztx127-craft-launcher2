using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XCL2.App.Services;

internal static partial class AiMinecraftTools
{
    private static void RegisterDiagnostics(AiToolRegistry r)
    {
        r.Add("mc_crash_findings","minecraft","用启动器的崩溃规则分析 Java 版日志/报告，返回脱敏诊断和置信度。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithLog(c,a,ct,text => CrashAnalyzerService.AnalyzeText(text).Take(30).Select(f => new { confidence = f.Confidence.ToString(), finding = Short(f.Text,1000) }).ToArray()));
        r.Add("mc_log_exceptions","minecraft","从日志片段定位 Java 异常类型及 Caused by / Suppressed 层级线索。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithLog(c,a,ct,ExceptionChain));
        r.Add("mc_log_counts","minecraft","统计所读日志片段的 WARN、ERROR、FATAL 记录与末尾错误聚集情况。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithLog(c,a,ct,LogCounts));
        r.Add("mc_log_lag","minecraft","分析服务端日志片段中 Can't keep up 警告的发生次数、最大与平均落后毫秒数。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithLog(c,a,ct,LagSummary));
        r.Add("mc_crash_environment","minecraft","从崩溃报告中提取 Minecraft、Java、内存、CPU、显卡和操作系统条目。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithLog(c,a,ct,CrashEnvironment));
        r.Add("mc_server_properties","minecraft","查看 server.properties 的玩法、视距与容量等非敏感设置。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => AiToolResult.Json(SelectSettings(ReadSettings(c,a,ct,'='),"gamemode","difficulty","hardcore","pvp","max-players","view-distance","simulation-distance","max-tick-time","spawn-protection","allow-flight","online-mode","enforce-secure-profile","white-list","allow-nether","generate-structures","max-world-size","entity-broadcast-range-percentage")));
        r.Add("mc_key_conflicts","minecraft","按键值汇总 options.txt 里同时占用同一按键的操作，跳过未绑定项。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => AiToolResult.Json(ReadSettings(c,a,ct,':').Where(IsAssignedKey).GroupBy(p => p.Value,StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1).OrderByDescending(g => g.Count()).Take(80)
                .Select(g => new { key = Short(g.Key), bindings = g.Take(40).Select(p => Short(p.Key)).ToArray() }).ToArray()));
        r.Add("mc_options_graphics","minecraft","读取 options.txt 中的渲染距离、帧率、垂直同步、图形模式和画面选项。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => AiToolResult.Json(SelectSettings(ReadSettings(c,a,ct,':'),"renderDistance","simulationDistance","maxFps","enableVsync","graphicsMode","fancyGraphics","ao","mipmapLevels","particles","entityDistanceScaling","fullscreen","fov","gamma","renderClouds","biomeBlendRadius")));
        r.Add("mc_options_keymap","minecraft","在 options.txt 中按动作名或绑定按键检索游戏及模组快捷键。","path:string query?:string offset?:int",AiToolScope.WorkspaceRead,
            (c,a,ct) => AiToolResult.Json(Page(ReadSettings(c,a,ct,':').Where(p => p.Key.StartsWith("key_",StringComparison.Ordinal) &&
                (Matches(p.Key,Query(a)) || Matches(p.Value,Query(a)))).Select(p => new { action = Short(p.Key), key = Short(p.Value) }),a)));
        r.Add("mc_options_packs","minecraft","读取 options.txt 记录的资源包启用顺序和不兼容列表。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => AiToolResult.Json(ResourcePackOptions(ReadSettings(c,a,ct,':'))));
    }

    private static AiToolResult WithLog(AiToolContext c,JsonElement a,CancellationToken ct,Func<string,object> fn)
    {
        var path = c.ReadPath(Arg(a,"path"));
        ct.ThrowIfCancellationRequested();
        var raw = DiagnosticLogReader.Read(path,includeHead:true);
        var redacted = DiagnosticRedactionService.Sanitize(raw);
        ct.ThrowIfCancellationRequested();
        return AiToolResult.Json(new {
            sampled = raw.Contains(DiagnosticLogReader.TruncationNotice,StringComparison.Ordinal) || raw.Length > DiagnosticRedactionService.MaxEntryChars,
            analysis = fn(GameLogDiagnostics.WithoutChatLines(redacted)) });
    }

    private static readonly Regex ExceptionType = new(
        @"^\s*(?:(?<kind>Caused by|Suppressed):\s*|Exception in thread\s+""[^""]*""\s+)?(?<type>(?:[\w$]+\.)+[\w$]*(?:Exception|Error|Throwable))(?=:|\s|$)",
        RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(250));
    private static object ExceptionChain(string text) => text.Split('\n')
        .Select((s,i) => (match:ExceptionType.Match(s), sampledLine:i+1)).Where(x => x.match.Success).Take(80)
        .Select(x => new { x.sampledLine, kind = x.match.Groups["kind"].Success ? x.match.Groups["kind"].Value : "exception", exception = Short(x.match.Groups["type"].Value) }).ToArray();

    private static readonly Regex LogLevel = new(@"(?:\[(?:[^\]\r\n]*/)?(?<level>WARN(?:ING)?|ERROR|FATAL)\]|^\s*(?:\d{4}-\d{2}-\d{2}[ T]\d{2}:\d{2}:\d{2}(?:[.,]\d+)?\s+)?(?<level>WARN(?:ING)?|ERROR|FATAL)(?=\s|:|$))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(250));
    private static object LogCounts(string text)
    {
        var levels = new Dictionary<string,int> { ["WARN"] = 0, ["ERROR"] = 0, ["FATAL"] = 0 };
        foreach (var line in text.Split('\n'))
        {
            var match = LogLevel.Match(line);
            if (!match.Success) continue;
            string level = match.Groups["level"].Value.ToUpperInvariant();
            levels[level == "WARNING" ? "WARN" : level]++;
        }
        return new { totals = levels, terminalErrorBurst = GameLogDiagnostics.HasTerminalErrorBurst(text) };
    }

    private static readonly Regex Behind = new(@"\b(?<ms>\d{1,12})\s*ms\b",RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(250));
    private static object LagSummary(string text)
    {
        var delays = new List<long>();
        int warnings = 0;
        foreach (var line in text.Split('\n').Where(x => Matches(x,"Can't keep up!")))
        {
            warnings++;
            var m = Behind.Match(line);
            if (m.Success && long.TryParse(m.Groups["ms"].Value,NumberStyles.None,CultureInfo.InvariantCulture,out var delay)) delays.Add(delay);
        }
        return new { warnings, measured = delays.Count, peakMs = delays.Count > 0 ? (long?)delays.Max() : null,
            averageMs = delays.Count > 0 ? (double?)Math.Round(delays.Average(),1) : null };
    }

    private static object CrashEnvironment(string text)
    {
        var keys = new HashSet<string>(new[]{"Minecraft Version","Minecraft Version ID","Operating System","Java Version","Java VM Version","Memory","CPUs","Processor Name","Processor Vendor","Graphics card #0 name","Graphics card #0 vendor","OpenGL","Backend library","Backend API","ModLauncher","Launched Version"}, StringComparer.OrdinalIgnoreCase);
        var fields = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n'))
        {
            int split = line.IndexOf(':');
            if (split < 0) continue;
            string key = line[..split].Trim();
            if (keys.Contains(key)) fields.TryAdd(key,Short(line[(split+1)..].Trim(),480));
        }
        return fields;
    }

    // options.txt uses colon, server.properties uses equals. Output is always projected
    // to a family-specific allowlist; unrecognized server properties never leave memory.
    private static Dictionary<string,string> ReadSettings(AiToolContext c,JsonElement a,CancellationToken ct,char separator)
    {
        using var file = File.OpenRead(c.ReadPath(Arg(a,"path")));
        var map = new Dictionary<string,string>(StringComparer.Ordinal);
        string text = Encoding.UTF8.GetString(ReadLimited(file,1024*1024,ct)).TrimStart('\ufeff');
        foreach (var raw in text.Split('\n'))
        {
            ct.ThrowIfCancellationRequested();
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or '!') continue;
            int split = line.IndexOf(separator);
            if (split <= 0 || split > 220) continue;
            map[line[..split].Trim()] = line[(split+1)..].Trim();
        }
        return map;
    }
    private static bool IsAssignedKey(KeyValuePair<string,string> p) =>
        p.Key.StartsWith("key_",StringComparison.Ordinal) && !string.IsNullOrEmpty(p.Value) && p.Value is not ("key.keyboard.unknown" or "0" or "-1");
    private static object SelectSettings(Dictionary<string,string> map,params string[] keys) => keys
        .Where(map.ContainsKey).ToDictionary(k => k,k => Short(map[k]));

    private static object ResourcePackOptions(Dictionary<string,string> map)
    {
        string[] List(string key)
        {
            if (!map.TryGetValue(key,out var text)) return Array.Empty<string>();
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException(key + " 应为 JSON 列表。");
            return Elements(doc.RootElement).Where(x => x.ValueKind == JsonValueKind.String).Take(150).Select(x => Short(x.GetString())).ToArray();
        }
        return new { enabledInFileOrder = List("resourcePacks"), incompatible = List("incompatibleResourcePacks") };
    }
}
