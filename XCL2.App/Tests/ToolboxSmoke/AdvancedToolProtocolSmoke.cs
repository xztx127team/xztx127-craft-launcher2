using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using XCL2.App.Models;
using XCL2.App.Services;

/// <summary>Offline contract checks: malformed headers, native JSON repair, detail-before-run, parallel tool calls.</summary>
internal static class AdvancedToolProtocolSmoke
{
    internal static async Task RunAsync(string workspace)
    {
        var registry = AiToolRegistry.Default;
        Check(AiPersonas.All.Count == 35, "15 additional personas");
        Check(LocalizationService.SupportedLanguages.Length == 204, "104 offline choices plus 100 online beta choices");
        Check(AiWorkModePolicy.Allows(AiWorkMode.Plan, AiToolboxProtocol.Detail), "Plan permits documentation lookup");
        Check(!AiWorkModePolicy.Allows(AiWorkMode.Chat, AiToolboxProtocol.Detail), "Chat cannot access toolbox");
        Check(AiToolboxProtocol.BuildPrompt(true).Contains("xcl2_tool_details(math_gcd)")
            && !AiToolboxProtocol.BuildPrompt(false).Contains("math_gcd |", StringComparison.Ordinal), "compact catalog gated by token saver");
        using (var item = JsonDocument.Parse(registry.Detail("math_gcd")))
        {
            Check(item.RootElement.GetProperty("parameters").GetString() == "a:int b:int", "full signature via detail");
            Check(item.RootElement.GetProperty("execution_path").GetString()!.Contains("xcl2_tool_run"), "documented execution path");
        }
        using (var search = JsonDocument.Parse(registry.Search("math_gcd", null, 0, 12, compact: true)))
        {
            var first = search.RootElement.GetProperty("tools")[0];
            Check(first.GetProperty("name").GetString() == "math_gcd", "compact tool selection");
            Check(first.TryGetProperty("request_path", out _) && !first.TryGetProperty("parameters", out _),
                "compact mode does not leak full parameters");
        }
        var ctx = new AiToolContext(workspace);
        async Task<string> Execute(string name, object args)
        {
            Check(registry.TryGet(name, out var definition), "registered " + name);
            return (await definition.ExecuteAsync(ctx, JsonSerializer.SerializeToElement(args), CancellationToken.None)).Message;
        }
        Check((await Execute("text_slugify", new { text = "A B" })) == "a-b", "slugify executes");
        Check((await Execute("math_gcd", new { a = 84, b = 30 })).Contains("\"gcd\":6"), "GCD executes");
        Check((await Execute("date_difference", new { start = "2026-11-20", end = "2026-11-21" })).Contains("\"days\":1"), "date difference executes");
        Check((await Execute("text_nonempty_line_count", new { text = "a\n\nb" })).Contains("\"nonempty\":2"), "line stats execute");

        string malformedHeader = "Before request\n<<XCL2_ACESS:{\"action\":\"read_log\"}>>";
        Check(AiControlProtocol.TryFindMalformedHeader(malformedHeader, out var display) && display == "Before request",
            "misspelled marker header gets repair attempt");
        Check(!AiControlProtocol.TryFindMalformedHeader("```\n<<XCL2_ACESS:{bad}>>\n```", out _),
            "code samples must not become tool requests");
        string? batchError = null;
        var badBatch = AiLauncherToolBatch.Marker + "[{\"action\":\"tool_run\",bad}]>>";
        Check(AiLauncherToolBatch.TryParse(badBatch, out _, out var badCalls, invalid: m => batchError = m)
            && badCalls.Count == 0 && batchError != null, "malformed text batch rejected atomically");
        var multi = AiLauncherToolBatch.Marker + JsonSerializer.Serialize(new object[] {
            new { action = "tool_search", query = "math_gcd" }, new { action = "tool_detail", name = "math_gcd" }
        }) + ">>";
        Check(AiLauncherToolBatch.TryParse(multi, out _, out var parsed) && parsed.Count == 2,
            "multiple text-protocol toolbox requests parsed");

        var config = new AiAssistantConfig {
            WorkingDirectory = workspace, WorkMode = AiWorkMode.Build, UseCustomApiKey = true, MixBuiltInApi = false,
            BaseUrl = "https://model.invalid/v1", ApiKey = "unused-test-value", TokenSaverMode = true,
            StreamResponses = false, ReasoningLevel = AiReasoningLevel.Off, RoutingMode = AiRoutingMode.SpecificModel,
            SelectedModel = "offline-advanced-tool-test", CustomModels = new() {
                new() { Id = "offline-advanced-tool-test", DisplayName = "Offline test" }
            }
        };
        using var stub = new RepairAndMultiToolStub();
        using var service = new AiAssistantService(config, Path.Combine(workspace, "advanced-history"), new HttpClient(stub));
        var session = new AiChatSession { TaskTrackingEnabled = false };
        var response = await service.SendMessageAsync(session, "请修正格式后计算 84 和 30 的最大公约数，并将 A B 转成短标识。",
            forcedModel: "offline-advanced-tool-test");
        Check(stub.Requests == 4 && response.Content.Contains("two tools complete"),
            "recover malformed native JSON and finish two tool calls in the same user turn");
        Check(response.Activities.Any(a => a.Kind == AiActivityKind.ParameterCorrection
            && a.Status == AiActivityStatus.Completed && a.ReplyTextOffset.HasValue),
            "invalid tool JSON has a durable collapsed correction activity in the timeline");
        Check(response.Activities.Count(a => a.Kind == AiActivityKind.Tool && a.Status == AiActivityStatus.Completed) >= 4,
            "all four documentation and execution calls are recorded separately");
    }

    private static void Check(bool condition, string msg)
    {
        if (!condition) throw new InvalidOperationException("FAILED: " + msg);
    }

    private sealed class RepairAndMultiToolStub : HttpMessageHandler
    {
        internal int Requests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var payload = json.RootElement;
            var system = payload.GetProperty("messages")[0].GetProperty("content").GetString() ?? "";
            Check(system.Contains("xcl2_tool_details(math_gcd)"), "token-saving catalog included in model instructions");
            var messages = payload.GetProperty("messages");
            switch (Requests++)
            {
                case 0:
                    // This is invalid JSON inside a structurally valid provider response.
                    return Calls(("gcd-malformed", "xcl2_tool_run", "{bad json"));
                case 1:
                    Check(messages.EnumerateArray().Any(x => x.GetProperty("role").GetString() == "user"
                        && x.GetProperty("content").ValueKind == JsonValueKind.String
                        && x.GetProperty("content").GetString()!.Contains("JSON", StringComparison.Ordinal)),
                        "invalid call diagnosed to model instead of ending conversation");
                    return Calls(("gcd-details", "xcl2_tool_details", "{\"name\":\"math_gcd\"}"),
                        ("slug-details", "xcl2_tool_details", "{\"name\":\"text_slugify\"}"));
                case 2:
                    Check(messages.EnumerateArray().Any(x => x.GetProperty("role").GetString() == "tool"
                        && x.GetProperty("content").GetString()!.Contains("a:int b:int")),
                        "full tool documentation arrived before any run");
                    return Calls(("gcd-run", "xcl2_tool_run", "{\"name\":\"math_gcd\",\"arguments\":{\"a\":84,\"b\":30}}"),
                        ("slug-run", "xcl2_tool_run", "{\"name\":\"text_slugify\",\"arguments\":{\"text\":\"A B\"}}"));
                case 3:
                    var tools = messages.EnumerateArray().Where(x => x.GetProperty("role").GetString() == "tool").ToArray();
                    Check(tools.Any(x => x.GetProperty("tool_call_id").GetString() == "gcd-run"
                            && x.GetProperty("content").GetString()!.Contains("\"gcd\":6")), "first native tool result");
                    Check(tools.Any(x => x.GetProperty("tool_call_id").GetString() == "slug-run"
                            && x.GetProperty("content").GetString()!.Contains("a-b")), "second native tool result");
                    return Json(new { choices = new[] { new { finish_reason = "stop",
                        message = new { role = "assistant", content = "two tools complete" } } } });
                default: throw new InvalidOperationException("Unexpected model request during recovery test");
            }
        }

        private static HttpResponseMessage Calls(params (string Id, string Name, string JsonArguments)[] calls)
            => Json(new { choices = new[] { new { finish_reason = "tool_calls",
                message = new { role = "assistant", content = "",
                    tool_calls = calls.Select(x => new { id = x.Id, type = "function",
                        function = new { name = x.Name, arguments = x.JsonArguments } }).ToArray() } } } });

        private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK) {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
    }
}
