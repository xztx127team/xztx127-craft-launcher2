using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace XCL2.App.Services;

/// <summary>Groups informational launcher actions; each member still uses the normal permission-checked dispatcher.</summary>
internal static class AiLauncherToolBatch
{
    internal const string Marker = "<<XCL2_LOOKUPS:";
    internal const string Function = "xcl2_lookup";
    internal const int MaxArgumentChars = 1_600_000;
    internal static readonly string[] Actions = { "read_config", "list_workspace", "read_workspace_file",
        "list_project_files", "read_file_range", "search_project", "read_log" };

    internal static bool Supports(string? action) => Array.IndexOf(Actions, action) >= 0;
    internal static string Invalid => Loc.T("Str_AiTools_InvalidBatch", "这组工具请求不完整或不受支持，组内操作均未执行。");
    internal static string Single(JsonElement request) => "<<XCL2_ACCESS:" + request.GetRawText() + ">>";

    internal static bool TryParse(string text, out string prefix, out List<JsonElement> calls, bool nativeCalls = false, Action<string>? invalid = null)
    {
        calls = new();
        int i = text.IndexOf(Marker, StringComparison.Ordinal);
        prefix = i < 0 ? text : text[..i].TrimEnd();
        if (i < 0) return false;
        var tail = text[(i + Marker.Length)..].TrimEnd();
        if (prefix.Contains("<<XCL2_", StringComparison.Ordinal) || !tail.EndsWith(">>", StringComparison.Ordinal)
            || tail.Length > MaxArgumentChars)
        {
            invalid?.Invoke("工具调用标记的 JSON 头或结尾不完整。全部未执行，请重新生成完整 JSON 数组。 ");
            return true;
        }
        try
        {
            using var json = JsonDocument.Parse(tail[..^2]);
            if (json.RootElement.ValueKind != JsonValueKind.Array)
            {
                invalid?.Invoke("工具调用必须是 JSON 数组，不接受对象或其他类型；全部未执行。");
                return true;
            }
            bool rejected = false;
            foreach (var item in json.RootElement.EnumerateArray())
            {
                var parsed = AiControlProtocol.Parse(Single(item));
                var action = AiControlProtocol.String(parsed.Request, "action");
                var error = !parsed.IsValid ? parsed.Error ?? Invalid
                    : !(Supports(action) || AiToolboxProtocol.Supports(action)) ? Invalid
                    : AiControlProtocol.ValidateAccessArguments(parsed.Request);
                if (error != null) { invalid?.Invoke(error); rejected = true; calls.Clear(); break; }
                calls.Add(parsed.Request);
                if (calls.Count > 48)
                {
                    invalid?.Invoke("单次最多提交 48 项工具请求。请拆分执行；本组均未执行。");
                    rejected = true;
                    calls.Clear();
                    break;
                }
            }
            if (calls.Count == 0 && !rejected)
                invalid?.Invoke("工具数组无有效请求；请使用非空 JSON 数组，所有请求均未执行。");
            if (calls.Count(r => AiControlProtocol.String(r, "action") == AiToolboxProtocol.Run &&
                AiControlProtocol.String(r, "name") is ("capture_screenshot" or "view_image")) > AiLookupExchange.MaxImages)
            {
                invalid?.Invoke($"一组调用最多获取 {AiLookupExchange.MaxImages} 张图像。请拆分批次，先观察并比较第一组；本组均未执行。");
                calls.Clear();
            }
        }
        catch (JsonException ex)
        {
            calls.Clear();
            invalid?.Invoke($"工具调用 JSON 语法错误：第 {(ex.LineNumber ?? 0) + 1} 行，字节列 {ex.BytePositionInLine ?? 0}。请重新生成合法数组；全部未执行。");
        }
        return true;
    }

    internal static void Advertise(Dictionary<string, JsonElement> payload, bool anthropic)
    {
        var properties = new Dictionary<string, object> { ["action"] = new { type = "string", @enum = Actions } };
        foreach (var name in new[] { "key", "path", "query", "glob" }) properties[name] = new { type = "string" };
        foreach (var name in new[] { "start_line", "line_count", "limit" }) properties[name] = new { type = "integer" };
        foreach (var name in new[] { "regex", "case_sensitive" }) properties[name] = new { type = "boolean" };
        var schema = new { type = "object", properties, required = new[] { "action" }, additionalProperties = false };
        const string description = "Ask the launcher for information. Supply one action per call. For read_config supply key; for project files supply path; for search_project also supply query. Scope and user permissions apply to each call.";
        var tools = payload.TryGetValue("tools", out var existing) && existing.ValueKind == JsonValueKind.Array
            ? existing.EnumerateArray().Select(e => e.Clone()).ToList() : new List<JsonElement>();
        tools.Add(anthropic ? JsonSerializer.SerializeToElement(new { name = Function, description, input_schema = schema })
            : JsonSerializer.SerializeToElement(new { type = "function", function = new { name = Function, description, parameters = schema } }));
        AiToolboxProtocol.Advertise(tools, anthropic);
        payload["tools"] = JsonSerializer.SerializeToElement(tools);
    }

    internal sealed record Outcome(IReadOnlyList<string> Results, string? Stop, bool SuggestReview = false);
    internal static async Task<Outcome> RunAsync(IReadOnlyList<JsonElement> requests, AiToolActionBudget budget,
        ProgressGuard guard, Func<string, string?> denial, Func<JsonElement, Task<(string Result, bool Declined)>> dispatch,
        CancellationToken ct)
    {
        var results = new List<string>();
        bool suggestReview = false;
        foreach (var request in requests)
        {
            ct.ThrowIfCancellationRequested();
            var action = AiControlProtocol.String(request, "action");
            if (!Supports(action) && !AiToolboxProtocol.Supports(action)) return new(results, Invalid);
            if (denial(action!) is { } reason) return new(results, reason);
            if (!budget.TryStart()) return new(results, Loc.F("Str_AiTools_Limit", "本轮已达到 {0} 次工具调用上限。可以发送新消息继续。", budget.Limit));
            var (result, declined) = await dispatch(request);
            ct.ThrowIfCancellationRequested();
            results.Add(result);
            if (declined) return new(results, result);
            suggestReview |= guard.ShouldSuggestReview(request.GetRawText(), result);
        }
        return new(results, null, suggestReview);
    }

    /// <summary>Offer one hint when a cycle returns unchanged data. Polling remains under caller control.</summary>
    internal sealed class ProgressGuard
    {
        private readonly Queue<string> _recent = new();
        private bool _hintIssued;
        internal bool ShouldSuggestReview(string args, string result)
        {
            if (_hintIssued) return false;
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(args + "\0" + result)));
            _recent.Enqueue(hash);
            if (_recent.Count > 12) _recent.Dequeue();
            var seen = _recent.ToArray();
            for (int size = 1; size <= seen.Length / 3; size++)
            {
                var end = seen.AsSpan(seen.Length - size);
                if (end.SequenceEqual(seen.AsSpan(seen.Length - size * 2, size))
                    && end.SequenceEqual(seen.AsSpan(seen.Length - size * 3, size)))
                {
                    _hintIssued = true;
                    return true;
                }
            }
            return false;
        }
    }
}
