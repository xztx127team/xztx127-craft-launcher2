using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using XCL2.App.Models;
using XCL2.App.Services;

// Offline checks against the assembled launcher. Use an in-memory config without loading
// the user's credentials, migrating production settings, contacting a model, or capturing a desktop.
var registry = AiToolRegistry.Default;
var temp = Directory.CreateTempSubdirectory("XCL2-toolbox-smoke-").FullName;
var settings = new AppConfig();
var config = settings.AiAssistant;
config.Enabled = true;
config.WorkMode = AiWorkMode.Build;
config.WorkingDirectory = temp;
var host = (ConfigService)RuntimeHelpers.GetUninitializedObject(typeof(ConfigService));
typeof(ConfigService).GetProperty(nameof(ConfigService.Config))!.SetValue(host, settings);
typeof(ConfigService).GetProperty(nameof(ConfigService.Active))!.SetValue(null, host);

void Check(bool condition, string check)
{
    if (!condition) throw new InvalidOperationException("FAILED: " + check);
}
async Task Rejected(Func<Task> action, string check)
{
    try { await action(); }
    catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or OperationCanceledException) { return; }
    throw new InvalidOperationException("Unexpected success: " + check);
}
Task<AiToolResult> Run(string name, object args, CancellationToken ct = default)
{
    if (!registry.TryGet(name, out var tool)) throw new InvalidOperationException(name);
    return tool.ExecuteAsync(new AiToolContext(temp), JsonSerializer.SerializeToElement(args), ct);
}

try
{
    var expectedCounts = new Dictionary<string,int> { ["media"]=24, ["workspace"]=46, ["minecraft"]=75, ["data"]=87, ["utility"]=248 };
    Check(registry.All.Count == 480, "480 registered tools");
    foreach (var (category, count) in expectedCounts)
    {
        var seen = new HashSet<string>();
        int offset = 0;
        while (true)
        {
            using var page = JsonDocument.Parse(registry.Search(null, category, offset, 7));
            Check(page.RootElement.GetProperty("total").GetInt32() == count, category + " count");
            foreach (var item in page.RootElement.GetProperty("tools").EnumerateArray())
                Check(seen.Add(item.GetProperty("name").GetString()!), category + " duplicate page item");
            var next = page.RootElement.GetProperty("next");
            if (next.ValueKind == JsonValueKind.Null) break;
            offset = next.GetInt32();
        }
        Check(seen.Count == count, category + " pagination");
    }
    var old = new Dictionary<string,JsonElement>();
    AiLauncherToolBatch.Advertise(old, false);
    var nativeNames = old["tools"].EnumerateArray().Select(x => x.GetProperty("function").GetProperty("name").GetString()).ToArray();
    Check(nativeNames.Contains("xcl2_lookup") && nativeNames.Contains("xcl2_tool_run") && nativeNames.Contains("xcl2_tool_search") && nativeNames.Contains("xcl2_tool_details"), "native functions");
    var request = AiToolboxProtocol.FromNative("xcl2_tool_run", JsonSerializer.SerializeToElement(new { name="view_image", arguments=new { path="tiny.png" } }));
    var anthropicCalls = new AiProviderToolCalls();
    anthropicCalls.AnthropicMessage(JsonSerializer.SerializeToElement(new
    {
        stop_reason = "tool_use", content = new[] { new { type = "tool_use", id = "vision-1",
            name = "xcl2_tool_run", input = new { name = "view_image", arguments = new { path = "tiny.png" } } } }
    }));
    Check(AiLauncherToolBatch.TryParse(anthropicCalls.Finish("", true), out _, out var requests, nativeCalls: true)
        && requests.Count == 1 && AiControlProtocol.String(requests[0], "name") == "view_image"
        && anthropicCalls.Ids.Single() == "vision-1", "Anthropic tool_use → checked run request");
    var fallback = AiControlProtocol.Parse(AiLauncherToolBatch.Single(request));
    Check(fallback.IsValid && AiControlProtocol.ValidateAccessArguments(fallback.Request) == null, "native/text requests agree");

    Check((await Run("text_replace_literal", new { text="床rock", find="床", replacement="Bed" })).Message == "Bedrock", "text replacement");
    var pointer = await Run("json_pointer_get", new { text="""{"a/b":[7]}""", pointer="/a~1b/0" });
    Check(pointer.Message == "7", "escaped JSON pointer");
    Check((await Run("calc_triangle_heron", new { a=3, b=4, c=5 })).Message == "6", "extended geometry");
    await Rejected(() => Run("calc_triangle_heron", new { a=1, b=1, c=3 }), "invalid triangle");
    using var chunk = JsonDocument.Parse((await Run("mc_plan_chunk_coordinates", new { x=-1, z=-17 })).Message);
    Check(chunk.RootElement.GetProperty("chunk_x").GetInt32() == -1 && chunk.RootElement.GetProperty("local_z").GetInt32() == 15, "negative chunk coordinates");
    Check((await Run("records_column_sum", new { records=new[] { new { count=2 }, new { count=3 } }, field="count" })).Message == "5", "extended record aggregation");
    config.WorkingDirectory = null;
    var systemDirectory = AiCommandPermissionService.ResolveShellDirectory(config);
    Check(Directory.Exists(systemDirectory), "default Shell launch directory");
    Check(AiCommandPermissionService.GetCommandApprovalDenial(config, "cmd", "echo hello", systemDirectory, AiWorkMode.Build) == null, "Shell can request approval without workspace");
    Check(AiCommandPermissionService.GetCommandApprovalDenial(config, "cmd", "echo hello", systemDirectory, AiWorkMode.Plan) != null, "Plan still forbids Shell");
    config.WorkingDirectory = temp;
    await Rejected(() => Run("record_screen", new { seconds="wrong" }), "typed arguments before capture");
    await Rejected(() => Run("text_measure", new { text="abc", path="hidden" }), "unknown argument");
    await Rejected(() => Run("text_measure", new { text="abc" }, new CancellationToken(true)), "cancelled call");

    File.WriteAllText(Path.Combine(temp, "sample.txt"), "abc", new System.Text.UTF8Encoding(false));
    var hash = await Run("fs_sha256", new { path="sample.txt" });
    Check(hash.Message.Contains("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"), "file read");
    await Run("fs_replace_literal", new { path="sample.txt", output="modified.txt", find="b", replacement="B" });
    Check(File.ReadAllText(Path.Combine(temp,"modified.txt")) == "aBc", "new-file edit");
    await Rejected(() => Run("fs_replace_literal", new { path="sample.txt", output="sample.txt", find="a", replacement="z" }), "no overwrite");
    await Rejected(() => Run("fs_sha256", new { path="../sample.txt" }), "parent traversal");
    await Rejected(() => Run("fs_sha256", new { path="sample.txt:stream" }), "NTFS alternate stream");
    config.WorkMode = AiWorkMode.Plan;
    await Rejected(() => Run("fs_replace_literal", new { path="sample.txt", output="plan.txt", find="a", replacement="z" }), "Plan forbids writes");
    await Run("fs_sha256", new { path="sample.txt" });
    config.WorkMode = AiWorkMode.Build;

    File.WriteAllText(Path.Combine(temp,"version.json"), """{"id":"test-1.0","javaVersion":{"majorVersion":17}}""");
    var profile = await Run("mc_version_profile", new { path="version.json" });
    using var version = JsonDocument.Parse(profile.Message);
    Check(version.RootElement.GetProperty("java").GetProperty("majorVersion").GetInt32()==17, "Minecraft metadata");
    var pixel = BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,new byte[]{0,0,255,255},4);
    var png = new PngBitmapEncoder();
    png.Frames.Add(BitmapFrame.Create(pixel));
    using (var file = File.Create(Path.Combine(temp,"tiny.png"))) png.Save(file);
    var image = await Run("view_image", new { path="tiny.png" });
    Check(image.MimeType == "image/png" && image.ImageBytes is { Length: > 8 } && image.ImageBytes[0] == 0x89, "actual visual observation");
    var exchange = new AiLookupExchange("", new[] { request }, new[] { image.Message }, new[] { "call-1" });
    exchange.Images.Add(0, image);
    foreach (var anthropic in new[] { true, false })
    {
        string wire = JsonSerializer.Serialize(exchange.NativeMessages(anthropic));
        Check(wire.Contains("call-1") && wire.Contains("xcl2_tool_run") && wire.Contains(Convert.ToBase64String(image.ImageBytes!)[..12]), "image feedback and correlation");
    }
    OnlineBetaLocaleSmoke.Run();
    BuiltInLocaleSmoke.Run();
    AiConversationPresentationSmoke.Run();
    LegacyReplyRenderingSmoke.Run();
    await ToolConversationSmoke.RunAsync(temp);
    await AdvancedToolProtocolSmoke.RunAsync(temp);
    await TimelineToolOrderingSmoke.RunAsync(temp);
    await AiReasoningToolLoopSmoke.RunAsync(temp);
    await AiModeEnvironmentSmoke.RunAsync(temp);
    config.CommandPermissions!.Read = false;
    await Rejected(() => Run("fs_sha256", new { path="sample.txt" }), "live read permission");
    Console.WriteLine("Passed: registry, pagination, provider requests, text, JSON, scoped files, Minecraft data, image feedback and denial paths.");
}
finally
{
    typeof(ConfigService).GetProperty(nameof(ConfigService.Active))!.SetValue(null, null);
    Directory.Delete(temp, true);
}
