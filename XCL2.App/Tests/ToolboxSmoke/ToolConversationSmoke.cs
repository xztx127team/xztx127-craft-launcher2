using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using XCL2.App.Models;
using XCL2.App.Services;

internal static class ToolConversationSmoke
{
    internal static async Task RunAsync(string workspace)
    {
        CheckObservationWindow();
        foreach (bool native in new[] { true, false })
        {
            var config = new AiAssistantConfig
            {
                WorkingDirectory = workspace, WorkMode = AiWorkMode.Build, UseCustomApiKey = true, MixBuiltInApi = false,
                BaseUrl = "https://model.invalid/v1", ApiKey = "unused-test-value", TokenSaverMode = false,
                StreamResponses = false, ReasoningLevel = AiReasoningLevel.Off, RoutingMode = AiRoutingMode.SpecificModel,
                SelectedModel = "offline-tool-test", CustomModels = new() { new() { Id = "offline-tool-test", DisplayName = "Offline test" } }
            };
            var responder = new ModelStub(native);
            using var service = new AiAssistantService(config, Path.Combine(workspace, "test-history"), new HttpClient(responder));
            int approvals = 0;
            service.ConfirmAccessRequest = (_, message) =>
            {
                if (!message.Contains("tiny.png") || !message.Contains("model.invalid") || !message.Contains("像素"))
                    throw new InvalidOperationException("Missing approval path, recipient or image disclosure.");
                approvals++;
                return true;
            };
            var session = new AiChatSession { TaskTrackingEnabled = false };
            var reply = await service.SendMessageAsync(session, "查看样例图片。", forcedModel: "offline-tool-test");
            if (responder.Accepted != 4 || approvals != 2 || !reply.Content.Contains("image received"))
                throw new InvalidOperationException("Tool-backed conversation did not reach the final answer.");
            if (File.ReadAllText(Path.Combine(workspace, "test-history", "ai_chat", session.Id + ".json")).Contains("iVBORw0KGgo"))
                throw new InvalidOperationException("Tool image bytes entered persisted history.");
        }
    }

    private static void CheckObservationWindow()
    {
        var request = JsonSerializer.SerializeToElement(new { action = "tool_run", name = "view_image", arguments = new { path = "tiny.png" } });
        var five = Enumerable.Repeat(request, 5).ToArray();
        var batch = AiLauncherToolBatch.Marker + JsonSerializer.Serialize(five) + ">>";
        string? error = null;
        if (!AiLauncherToolBatch.TryParse(batch, out _, out var calls, nativeCalls: true, invalid: e => error = e)
            || calls.Count != 0 || error == null || !error.Contains("拆分"))
            throw new InvalidOperationException("An oversized image batch did not fail before execution.");
        var previous = new List<AiLookupExchange>();
        var sample = AiToolResult.Image("preview", "image/png", new byte[] { 1 });
        for (int i = 0; i < 5; i++)
        {
            var exchange = new AiLookupExchange("", new[] { request }, new[] { "preview" }, Array.Empty<string>());
            exchange.AttachImages(new Dictionary<int, AiToolResult> { [0] = sample }, previous);
            previous.Add(exchange);
        }
        if (previous[0].Images.Count != 0 || !previous[0].AsText().Contains("移出")
            || previous.Skip(1).Any(exchange => exchange.Images.Count != 1))
            throw new InvalidOperationException("The image window evicted more than the oldest observation.");
    }

    private sealed class ModelStub(bool native) : HttpMessageHandler
    {
        internal int Accepted { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var payload = doc.RootElement;
            if (!native && payload.TryGetProperty("tools", out _))
                return Json(HttpStatusCode.BadRequest, new { error = new { message = "tools are not supported" } });
            if (native && !payload.GetProperty("tools").EnumerateArray().Any(t => t.GetProperty("function").GetProperty("name").GetString() == "xcl2_tool_search"))
                throw new InvalidOperationException("Native toolbox was not advertised.");
            var messages = payload.GetProperty("messages");
            switch (Accepted++)
            {
                case 0:
                    return Ask("xcl2_tool_search", "search-call", new { query = "view_image" });
                case 1:
                    if (!messages.EnumerateArray().Any(m =>
                        (m.GetProperty("role").GetString() == (native ? "tool" : "user")) &&
                        m.GetProperty("content").ValueKind == JsonValueKind.String &&
                        m.GetProperty("content").GetString()!.Contains("WorkspaceRead")))
                        throw new InvalidOperationException("Discovery results did not reach the next model call.");
                    return Ask("xcl2_tool_run", "image-call", new { name = "view_image", arguments = new { path = "tiny.png" } });
                case 2:
                    if (!messages.EnumerateArray().Any(m => m.GetProperty("role").GetString() == "user"
                        && m.GetProperty("content").ValueKind == JsonValueKind.Array
                        && m.GetProperty("content").EnumerateArray().Any(block => block.GetProperty("type").GetString() == "image_url"
                            && block.GetProperty("image_url").GetProperty("url").GetString()!.StartsWith("data:image/png;base64,iVBOR", StringComparison.Ordinal))))
                        throw new InvalidOperationException("Image result did not reach the model.");
                    if (native && !messages.EnumerateArray().Any(m => m.TryGetProperty("tool_call_id", out var id) && id.GetString() == "image-call"))
                        throw new InvalidOperationException("Image result lost its provider call ID.");
                    return Ask("xcl2_tool_run", "second-image", new { name = "view_image", arguments = new { path = "tiny.png" } });
                case 3:
                    int images = messages.EnumerateArray().Where(m => m.GetProperty("role").GetString() == "user")
                        .Select(m => m.GetProperty("content")).Where(content => content.ValueKind == JsonValueKind.Array)
                        .Sum(content => content.EnumerateArray().Count(block => block.GetProperty("type").GetString() == "image_url"));
                    if (images != 2) throw new InvalidOperationException("Sequential observations could not be compared.");
                    return Text("image received");
                default: throw new InvalidOperationException("Unexpected extra model request.");
            }
        }

        private HttpResponseMessage Ask(string name, string id, object input)
        {
            if (!native)
                return Text(AiLauncherToolBatch.Single(AiToolboxProtocol.FromNative(name, JsonSerializer.SerializeToElement(input))));
            return Json(HttpStatusCode.OK, new { choices = new[] { new
            {
                finish_reason = "tool_calls", message = new { role = "assistant", content = "", tool_calls = new[] { new
                    { id, type = "function", function = new { name, arguments = JsonSerializer.Serialize(input) } } } }
            } } });
        }

        private static HttpResponseMessage Text(string text) => Json(HttpStatusCode.OK,
            new { choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content = text } } } });

        private static HttpResponseMessage Json(HttpStatusCode status, object value) => new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json")
        };
    }
}
