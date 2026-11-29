using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using XCL2.App.Models;
using XCL2.App.Services;
using XCL2.App.Views;

/// <summary>
/// In-memory HTTP integration: proves human-readable prose comes BEFORE its own
/// tool card in the same assistant turn, and the following prose follows the card.
/// Also checks a malformed control header is corrected without execution.
/// Neither test contacts any external endpoint or executes commands.
/// </summary>
internal static class TimelineToolOrderingSmoke
{
    private const string Intro = "我先查看工具的详细说明。";
    private const string Middle = "已经拿到说明，现在执行计算。";
    private const string End = "计算已完成。";

    internal static async Task RunAsync(string workspace)
    {
        static void Check(bool expected, string label)
        {
            if (!expected) throw new InvalidOperationException("FAILED: " + label);
        }

        var config = new AiAssistantConfig
        {
            WorkingDirectory = workspace,
            WorkMode = AiWorkMode.Build,
            UseCustomApiKey = true,
            MixBuiltInApi = false,
            BaseUrl = "https://offline.local.invalid/v1",
            ApiKey = "unused-offline-test",
            TokenSaverMode = true,
            StreamResponses = false,
            ReasoningLevel = AiReasoningLevel.Off,
            RoutingMode = AiRoutingMode.SpecificModel,
            SelectedModel = "offline-timeline-model",
            CustomModels = new() { new() { Id = "offline-timeline-model", DisplayName = "Offline timeline" } }
        };
        using (var stub = new TimelineStub())
        using (var service = new AiAssistantService(config, Path.Combine(workspace, "timeline-history"), new HttpClient(stub)))
        {
            var session = new AiChatSession { TaskTrackingEnabled = false };
            var response = await service.SendMessageAsync(session, "先描述工作，再执行工具。",
                forcedModel: "offline-timeline-model");
            Check(stub.Count == 3, "three offline provider rounds");
            var expected = Intro + "\n\n" + Middle + "\n\n" + End;
            Check(response.Content == expected, "human-facing response contains only three prose paragraphs");
            var tools = response.Activities.Where(a => a.Kind == AiActivityKind.Tool).ToArray();
            Check(tools.Length == 2, "tool documentation and actual execution have separate activities");
            Check(tools[0].ReplyTextOffset == Intro.Length && tools[1].ReplyTextOffset ==
                Intro.Length + 2 + Middle.Length, "each operation is anchored to its preceding prose");
            Check(tools.All(a => a.Status == AiActivityStatus.Completed), "no false unfinished tool statuses");
            Check(response.Activities.Count(a => a.Kind == AiActivityKind.RequestParameters) == 3,
                "model parameters for separate rounds are not collapsed into one record");

            var bubble = BubbleVm.From(response, config);
            var actualText = string.Concat(bubble.ReplyParts.OfType<AiReplyTextVm>().Select(p => p.Text));
            Check(actualText == expected, "interleaving does not drop or duplicate visible text");
            foreach (var tool in tools)
            {
                var group = bubble.ReplyParts.OfType<AiExecutionGroupVm>().Single(g => g.Activities.Any(a => a.Id == tool.Id));
                var card = group.Activities.Single(a => a.Id == tool.Id);
                var position = bubble.ReplyParts.IndexOf(group);
                Check(!group.IsExpanded && !card.IsExpanded, "execution group and tool both start folded in conversation timeline");
                Check(string.Concat(bubble.ReplyParts.Take(position).OfType<AiReplyTextVm>().Select(t => t.Text)).Length
                    == tool.ReplyTextOffset, "card appears immediately below the correct text segment");
            }
        }

        using (var stub = new HeaderRepairStub())
        using (var service = new AiAssistantService(config, Path.Combine(workspace, "header-history"), new HttpClient(stub)))
        {
            var response = await service.SendMessageAsync(new AiChatSession { TaskTrackingEnabled = false },
                "检测错误标记，但不得执行错误请求。", forcedModel: "offline-timeline-model");
            Check(stub.Count == 2, "malformed header recovers in the same user turn");
            Check(response.Content.StartsWith("准备查询。", StringComparison.Ordinal)
                  && response.Content.Contains("未执行", StringComparison.Ordinal)
                  && !response.Content.Contains("<<XCL2_", StringComparison.Ordinal),
                "malformed header stays hidden and model continues safely");
            var correction = response.Activities.Single(a => a.Kind == AiActivityKind.ParameterCorrection);
            Check(correction.Status == AiActivityStatus.Completed
                  && correction.ReplyTextOffset == "准备查询。".Length,
                "correction card is folded after preceding human-readable text");
            Check(response.Activities.All(a => a.Kind != AiActivityKind.Command && a.Kind != AiActivityKind.Tool),
                "a malformed header cannot trigger a real tool");
        }
    }

    private abstract class OfflineStub : HttpMessageHandler
    {
        internal int Count { get; private set; }
        protected sealed override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var _ = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            return Next(Count++);
        }
        protected abstract HttpResponseMessage Next(int index);
        protected static HttpResponseMessage Text(string content)
            => Json(new { choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content } } } });
        protected static HttpResponseMessage Calls(string content, string id, string function, string arguments)
            => Json(new { choices = new[] { new { finish_reason = "tool_calls", message = new
            {
                role = "assistant", content, tool_calls = new[] { new { id, type = "function",
                    function = new { name = function, arguments } } }
            } } } });
        private static HttpResponseMessage Json(object payload)
            => new(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
    }

    private sealed class TimelineStub : OfflineStub
    {
        protected override HttpResponseMessage Next(int index) => index switch
        {
            0 => Calls(Intro, "timeline-detail", "xcl2_tool_details", "{\"name\":\"math_gcd\"}"),
            1 => Calls(Middle, "timeline-run", "xcl2_tool_run",
                "{\"name\":\"math_gcd\",\"arguments\":{\"a\":84,\"b\":30}}"),
            2 => Text(End),
            _ => throw new InvalidOperationException("Unexpected request in offline timeline test")
        };
    }

    private sealed class HeaderRepairStub : OfflineStub
    {
        protected override HttpResponseMessage Next(int index) => index switch
        {
            0 => Text("准备查询。\n<<XCL2_ACESS:{\"action\":\"read_log\"}>>"),
            1 => Text("识别到错误标记，因此该请求未执行。"),
            _ => throw new InvalidOperationException("Unexpected request in offline header test")
        };
    }
}
