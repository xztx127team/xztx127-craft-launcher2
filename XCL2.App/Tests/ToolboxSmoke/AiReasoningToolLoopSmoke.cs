using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using XCL2.App.Models;
using XCL2.App.Services;

/// <summary>In-memory full-service checks, including native thinking continuation and live tool opt-out.</summary>
internal static class AiReasoningToolLoopSmoke
{
    internal static async Task RunAsync(string workspace)
    {
        foreach (var protocol in new[] { AiApiProtocol.OpenAI, AiApiProtocol.Anthropic })
        {
            var config = new AiAssistantConfig
            {
                Enabled=true, WorkMode=AiWorkMode.Build, TokenSaverMode=false, StreamResponses=false,
                UseCustomApiKey=true, MixBuiltInApi=false, BaseUrl="https://offline.invalid/v1", ApiKey="unused-fixture",
                ApiProtocol=protocol, ReasoningLevel=AiReasoningLevel.High, RoutingMode=AiRoutingMode.SpecificModel,
                SelectedModel="reasoning-loop-fixture", CustomModels=new(){new(){Id="reasoning-loop-fixture",DisplayName="Fixture"}}
            };
            using var handler=new Stub(protocol);
            using var service=new AiAssistantService(config,Path.Combine(workspace,"reasoning-loop-"+protocol),new HttpClient(handler));
            var reply=await service.SendMessageAsync(new AiChatSession{TaskTrackingEnabled=false},"请连续检查两组 JVM 参数并汇总。",forcedModel:config.SelectedModel,reasoningLevel:AiReasoningLevel.High);
            if(handler.Rounds!=3||!reply.Content.Contains("两次调用完成")||reply.Activities.Count(a=>a.Kind==AiActivityKind.Tool&&a.Status==AiActivityStatus.Completed)!=2)
                throw new InvalidOperationException("Thinking tool loop failed: "+protocol);
            if(Directory.EnumerateFiles(Path.Combine(workspace,"reasoning-loop-"+protocol,"ai_chat")).Any(path=>File.ReadAllText(path).Contains("opaque-fixture-signature")))
                throw new InvalidOperationException("Opaque continuation entered persisted history.");
        }
    }
    private sealed class Stub(AiApiProtocol protocol):HttpMessageHandler
    {
        internal int Rounds;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            using var doc=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));var messages=doc.RootElement.GetProperty("messages");
            if(Rounds>0)
            {
                var assistants=messages.EnumerateArray().Where(m=>m.GetProperty("role").GetString()=="assistant").ToList();
                if(protocol==AiApiProtocol.Anthropic)
                {
                    if(!assistants.Any(m=>m.GetProperty("content").ValueKind==JsonValueKind.Array&&m.GetProperty("content").EnumerateArray().Any(b=>b.TryGetProperty("signature",out var sig)&&sig.GetString()=="opaque-fixture-signature")))
                        throw new InvalidOperationException("Anthropic continuation lost signature.");
                }
                else if(!assistants.Any(m=>m.TryGetProperty("reasoning_content",out var r)&&r.GetString()=="public-fixture-reasoning"))
                    throw new InvalidOperationException("OpenAI continuation lost required reasoning field.");
            }
            int round=Rounds++;object payload;
            if(protocol==AiApiProtocol.Anthropic)
                payload=round<2?new {stop_reason="tool_use",content=new object[]{new{type="thinking",thinking="public-fixture-reasoning",signature="opaque-fixture-signature"},new{type="text",text="检查第 "+round+" 组。"},new{type="tool_use",id="call-"+round,name="xcl2_tool_run",input=new{name="mc_jvm_arguments_audit",arguments=new{arguments=new[]{"-Xmx2G"}}}}}}:
                    new {stop_reason="end_turn",content=new object[]{new{type="text",text="两次调用完成。"}}};
            else
                payload=round<2?new {choices=new[]{new {finish_reason="tool_calls",message=new {role="assistant",content="检查第 "+round+" 组。",reasoning_content="public-fixture-reasoning",tool_calls=new[]{new{id="call-"+round,type="function",function=new{name="xcl2_tool_run",arguments="{\"name\":\"mc_jvm_arguments_audit\",\"arguments\":{\"arguments\":[\"-Xmx2G\"]}}"}}}}}}}:
                    new {choices=new[]{new {finish_reason="stop",message=new {role="assistant",content="两次调用完成。"}}}};
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(payload),Encoding.UTF8,"application/json")};
        }
    }
}
