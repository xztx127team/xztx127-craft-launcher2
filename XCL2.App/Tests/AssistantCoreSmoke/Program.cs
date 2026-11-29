using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using XCL2.App.Models;
using XCL2.App.Services;
using XCL2.App.Views;

int assertions=0;
void Check(bool condition,string description){assertions++;if(!condition)throw new InvalidOperationException("FAILED: "+description);}
var temp=Directory.CreateTempSubdirectory("xcl-assistant-core-").FullName;
AiFileAccessService.Root=temp;
var registry=AiToolRegistry.Default;
var exercised=new HashSet<string>();
async Task<AiToolResult> Run(string name,object args)
{
 Check(registry.TryGet(name,out var tool),"registered "+name);exercised.Add(name);
 return await tool.ExecuteAsync(new AiToolContext(temp),JsonSerializer.SerializeToElement(args),default);
}
async Task<JsonElement> Result(string name,object args)=>JsonDocument.Parse((await Run(name,args)).Message).RootElement.Clone();
void Write(string path,string text){Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(temp,path))!);File.WriteAllText(Path.Combine(temp,path),text,new UTF8Encoding(false));}
void Zip(string path,params (string Name,byte[] Bytes)[] entries)
{
 using var zip=ZipFile.Open(Path.Combine(temp,path),ZipArchiveMode.Create);
 foreach(var (name,bytes) in entries){using var output=zip.CreateEntry(name).Open();output.Write(bytes);}
}
byte[] B(string value)=>Encoding.UTF8.GetBytes(value);
try
{
 Check(registry.All.Count==30,"exactly thirty new tools");
 Write("version.json","""{"javaVersion":{"majorVersion":21},"libraries":[{"downloads":{"artifact":{"path":"test.bin","sha1":"a9993e364706816aba3e25717850c26c9cd0d89d","size":3}}}]}""");
 Write("libs/test.bin","abc");Write("instance/mods/data.bin","abc");
 Write("objects/a9/a9993e364706816aba3e25717850c26c9cd0d89d","abc");
 Write("assets.json","""{"objects":{"test":{"hash":"a9993e364706816aba3e25717850c26c9cd0d89d","size":3}}}""");
 Check((await Result("mc_java_compatibility",new{path="version.json",java_major=17})).GetProperty("status").GetString()=="too_old","Java declaration");
 Check((await Result("mc_jvm_arguments_audit",new{arguments=new[]{"-Xms4G","-Xmx2G","-XX:+UseG1GC","-XX:+UseZGC"}})).GetProperty("issues").GetArrayLength()>=2,"heap and collector conflicts");
 Directory.CreateDirectory(Path.Combine(temp,"mods"));
 var metadata=B("""{"id":"sample","version":"1.0","environment":"client","depends":{"missing":"*"}}""");
 Zip("mods/a.jar",("fabric.mod.json",metadata),("A.class",new byte[]{0xca,0xfe,0xba,0xbe,0,0,0,61}));
 Zip("mods/b.jar",("fabric.mod.json",metadata));
 Check((await Result("mc_mod_dependency_check",new{path="mods"})).GetProperty("requirements")[0].GetProperty("resolvedId").GetBoolean()==false,"unresolved mod dependency");
 Check((await Result("mc_mod_duplicate_ids",new{path="mods"})).GetProperty("total").GetInt32()==1,"duplicate mod ID");
 Check((await Result("mc_mod_loader_audit",new{path="mods"})).GetProperty("total").GetInt32()==2,"loader inventory");
 Check((await Result("mc_mod_side_audit",new{path="mods"})).GetProperty("items")[0].GetProperty("environment").GetString()=="client","declared mod side");
 Check((await Result("mc_jar_class_version",new{path="mods/a.jar"})).GetProperty("requiredJavaMajor").GetInt32()==17,"class version");
 Zip("pack.zip",("pack.mcmeta",B("""{"pack":{"pack_format":15,"supported_formats":[15,18]}}""")));
 Check((await Result("mc_resourcepack_compatibility",new{path="pack.zip",format=18})).GetProperty("status").GetString()=="declared_supported","resource pack declared range");
 Write("lang-en.json","""{"a":"%s","b":"value"}""");Write("lang-zh.json","""{"a":"%d"}""");
 Check((await Result("mc_language_compare",new{path="lang-en.json",other="lang-zh.json"})).GetProperty("missingCount").GetInt32()==1,"language coverage");
 Write("server.properties","server-port=70000\nenable-rcon=true\nrcon.password=\n");
 Check((await Result("mc_server_properties_audit",new{path="server.properties"})).GetProperty("issues").GetArrayLength()==2,"server configuration issues");
 Write("whitelist.json","""[{"uuid":"bad","name":"Not a name"}]""");
 Check((await Result("mc_whitelist_validate",new{path="whitelist.json"})).GetProperty("issues").GetArrayLength()==2,"invalid whitelist");
 Write("latest.log","[12:00:00] [main/INFO]: Starting minecraft server\n[12:00:01] [main/INFO]: repeat\n[12:00:02] [main/INFO]: repeat\n[12:00:03] [main/INFO]: Done (3.0s)!\n");
 Check((await Result("mc_log_session_timeline",new{path="latest.log"})).GetProperty("total").GetInt32()==2,"log lifecycle");
 Check((await Result("mc_log_repeat_groups",new{path="latest.log"})).GetProperty("items")[0].GetProperty("count").GetInt32()==2,"log repetitions");
 Zip("modpack.mrpack",("modrinth.index.json",B("""{"files":[{"path":"mods/data.bin","hashes":{"sha1":"a9993e364706816aba3e25717850c26c9cd0d89d"},"fileSize":3}]}""")));
 Check((await Result("mc_mrpack_verify_local",new{path="modpack.mrpack",instance="instance"})).GetProperty("items")[0].GetProperty("status").GetString()=="ok","mrpack checksum");
 File.WriteAllBytes(Path.Combine(temp,"region.mca"),new byte[8192]);
 Check((await Result("mc_region_validate",new{path="region.mca"})).GetProperty("issueCount").GetInt32()==0,"empty region");
 var corrupt=new byte[8192];corrupt[2]=5;corrupt[3]=1;File.WriteAllBytes(Path.Combine(temp,"region-bad.mca"),corrupt);
 Check((await Result("mc_region_validate",new{path="region-bad.mca"})).GetProperty("issueCount").GetInt32()==1,"region out-of-bounds");
 Check((await Result("mc_library_verify_local",new{path="version.json",libraries="libs"})).GetProperty("items")[0].GetProperty("status").GetString()=="ok","library checksum");
 Check((await Result("mc_assets_verify_local",new{path="assets.json",objects="objects"})).GetProperty("verification").GetProperty("items")[0].GetProperty("status").GetString()=="ok","assets checksum");
 Write("scan/bad.json","{bad}");Write("scan/conflict.txt","<<<<<<< left\nx\n=======\ny\n>>>>>>> right");Write("scan/secrets.txt","api_key = fixture-secret-12345\n");
 Check((await Result("fs_find_broken_json",new{path="scan"})).GetProperty("issues").GetArrayLength()==1,"broken JSON discovery");
 Write("checksums.txt","a9993e364706816aba3e25717850c26c9cd0d89d  libs/test.bin");
 Check((await Result("fs_verify_checksum_manifest",new{path="checksums.txt",algorithm="SHA1"})).GetProperty("items")[0].GetProperty("status").GetString()=="ok","checksum manifest");
 Check((await Result("fs_detect_merge_conflicts",new{path="scan"})).GetProperty("issues").GetArrayLength()==3,"merge conflict detection");
 Zip("unsafe.zip",("../escape.txt",B("data")));
 Check((await Result("zip_validate_paths",new{path="unsafe.zip"})).GetProperty("issueCount").GetInt32()==1,"unsafe ZIP member");
 Check((await Result("zip_test_archive",new{path="mods/a.jar"})).GetProperty("checkedEntries").GetInt32()==2,"bounded archive decompression");
 Write("project/package.json","""{"dependencies":{"test":"1.0"}}""");Write("project/test.csproj","<Project><ItemGroup><PackageReference Include=\"Sample\" Version=\"1.0\"/></ItemGroup></Project>");
 Check((await Result("fs_dependency_inventory",new{path="project"})).GetProperty("items").GetArrayLength()==2,"manifest dependencies");
 var secrets=(await Run("fs_secret_scan",new{path="scan"})).Message;
 Check(!secrets.Contains("fixture-secret")&&secrets.Contains("credential_assignment"),"secret scanner emits locations only");
 Write("scan/CON.txt","test");
 Check((await Result("fs_filename_portability",new{path="scan"})).GetProperty("total").GetInt32()==1,"Windows portability");
 Check(!(await Result("json_schema_validate",new{text="{\"port\":70000}",schema=new{type="object",properties=new{port=new{type="integer",maximum=65535}}}})).GetProperty("valid").GetBoolean(),"schema detects invalid port");
 Check((await Result("json_three_way_merge",new{@base="{\"a\":1,\"b\":2}",left="{\"a\":3,\"b\":2}",right="{\"a\":1,\"b\":4}"})).GetProperty("merged").GetProperty("b").GetInt32()==4,"independent configuration edits");
 Check((await Result("json_three_way_merge",new{@base="{\"a\":1}",left="{\"a\":2}",right="{\"a\":3}"})).GetProperty("conflictCount").GetInt32()==1,"three-way conflict");
 Check((await Result("json_redact_keys",new{text="{\"apiKey\":\"fixture\",\"nested\":{\"APIKEY\":\"value\"}}",keys=new[]{"apikey"}})).GetProperty("redacted").GetInt32()==2,"recursive redaction");
 Check((await Run("properties_patch",new{text="# comment\nx=1\nx=2\ny=3\n",changes=new{x=9},remove=new[]{"y"}})).Message=="# comment\nx=9\n","properties comments, duplicates and removal");
 Check((await Result("xml_compare_structure",new{before="<root><a v=\"1\"/></root>",after="<root><a v=\"2\"/></root>"})).GetProperty("total").GetInt32()==1,"XML attribute comparison");
 Check((await Result("json_three_way_merge",new{@base="{\"a\":1,\"b\":2}",left="{\"b\":2}",right="{\"a\":1,\"b\":null}"})).GetProperty("merged").GetRawText()=="{\"b\":null}","three-way deletion and explicit null remain distinct");
 Check(exercised.Count==30,"all thirty handlers executed");
 await Rejections();await StreamingAndReplay();PreferencesAndTimeline();
 Console.WriteLine($"PASS: {assertions} assertions; all 30 new tools, streaming/replay, preferences and timeline.");
}
finally{Directory.Delete(temp,true);}

async Task Rejections()
{
 async Task Reject(string tool,object args)
 {
  bool rejected=false;try{await Run(tool,args);}catch(Exception e)when(e is ArgumentException or IOException or UnauthorizedAccessException or System.Xml.XmlException){rejected=true;}
  Check(rejected,"reject "+tool);
 }
 await Reject("mc_java_compatibility",new{path="../version.json",java_major=17});
 await Reject("mc_java_compatibility",new{path="version.json",java_major="17"});
 await Reject("json_schema_validate",new{text="{}",schema=new{allOf=new[]{new{type="object"}}}});
 await Reject("properties_patch",new{text="x=one\\\n two",changes=new{x="changed"}});
 await Reject("xml_compare_structure",new{before="<!DOCTYPE root [<!ENTITY x SYSTEM 'file:///not-accessed'>]><root>&x;</root>",after="<root/>"});
 Write("bad-checksums.txt","a9993e364706816aba3e25717850c26c9cd0d89d ../escape.txt");
 await Reject("fs_verify_checksum_manifest",new{path="bad-checksums.txt",algorithm="SHA1"});
 bool cancelled=false;registry.TryGet("json_redact_keys",out var def);
 try{await def.ExecuteAsync(new AiToolContext(temp),JsonSerializer.SerializeToElement(new{text="{}",keys=new[]{"token"}}),new CancellationToken(true));}catch(OperationCanceledException){cancelled=true;}
 Check(cancelled,"cancel before execution");
}

async Task StreamingAndReplay()
{
 string Frame(object value)=>"data: "+JsonSerializer.Serialize(value)+"\n\n";
 string Delta(string? text=null,string? reason=null)=>Frame(new{choices=new[]{new{delta=new{content=text,reasoning_content=reason},finish_reason=(string?)null}}});
 var frames=Delta(text:"开头😊")+Delta(reason:"第一段思考")+Delta(text:"中间")+Delta(reason:"第二段思考")+Delta(text:"结尾")+"data: [DONE]\n\n";
 var segments=new List<AiReasoningSegment>();var outputs=new List<string>();
 using(var stream=new MemoryStream(B(frames)))
 {
  var text=await AiStreamingCompletion.ReadAsync(stream,outputs.Add,null,default,reasoningSegment:segments.Add);
  Check(text=="开头😊中间结尾","stream preserves answer once");
 }
 var completed=segments.Where(s=>s.Completed).ToArray();
 Check(completed.Length==2&&completed[0].TextOffset=="开头😊".Length&&completed[1].TextOffset=="开头😊中间".Length,"each thought below preceding UTF-16 text");
 Check(completed[0].Reasoning=="第一段思考"&&completed[1].Reasoning=="第二段思考","thought phases do not accumulate into each other");
 var splitter=new AiPublicContentSplitter();
 var split=splitter.Feed("正文<thi").Concat(splitter.Feed("nk>公开内容</th")).Concat(splitter.Feed("ink>继续",true)).ToArray();
 Check(string.Concat(split.Where(p=>!p.Reasoning).Select(p=>p.Text))=="正文继续"&&string.Concat(split.Where(p=>p.Reasoning).Select(p=>p.Text))=="公开内容","fragmented public think tags");
 var literal="`<think>` and ```xml\n<think>example</think>\n```";
 var example=new AiPublicContentSplitter().Feed(literal,true);
 Check(example.All(p=>!p.Reasoning)&&string.Concat(example.Select(p=>p.Text))==literal,"Markdown tag examples remain literal");
 var tagEvents=new List<AiReasoningSegment>();
 using(var tagged=new MemoryStream(B(Delta(text:"开头<think>公开</think>结尾")+Frame(new{choices=new[]{new{delta=new{},finish_reason="stop"}}})+"data: [DONE]\n\n")))
 {
  var answer=await AiStreamingCompletion.ReadAsync(tagged,null,null,default,reasoningSegment:tagEvents.Add);
  Check(answer=="开头结尾"&&tagEvents.Last().Completed&&tagEvents.Last().TextOffset==2,"tag-encoded thoughts stay out of visible answer and actions");
 }
 using(var snapshots=new MemoryStream(B(Delta(text:"Hello")+Frame(new{choices=new[]{new{message=new{content="Hello world"},finish_reason="stop"}}})+"data: [DONE]\n\n")))
  Check(await AiStreamingCompletion.ReadAsync(snapshots,null,null,default)=="Hello world","cumulative message snapshot does not duplicate prior deltas");
 using(var snapshotWithoutReason=new MemoryStream(B(Delta(reason:"thinking")+Delta(text:"answer")+Frame(new{choices=new[]{new{message=new{content="answer"},finish_reason="stop"}}})+"data: [DONE]\n\n")))
  Check(await AiStreamingCompletion.ReadAsync(snapshotWithoutReason,null,null,default)=="answer","a final snapshot may omit the already streamed reasoning field");
 var calls=new AiProviderToolCalls{ProviderScope="origin"};
 calls.OpenAI(JsonSerializer.SerializeToElement(new{content="先计算",reasoning_content="provider-public-state",tool_calls=new[]{new{id="one",function=new{name="xcl2_tool_run",arguments="{\"name\":\"mc_jvm_arguments_audit\",\"arguments\":{\"arguments\":[]}}"}}}}),"tool_calls",false);
 var finished=calls.Finish("先计算",false);
 Check(AiLauncherToolBatch.TryParse(finished,out _,out var parsed,nativeCalls:true)&&parsed.Count==1,"native call accepted");
 var exchange=new AiLookupExchange("先计算",parsed,new[]{"{}"},calls.Ids){AssistantMessage=calls.ReplayMessage,ProviderScope=calls.ProviderScope};
 Check(exchange.NativeMessages(false).First().GetProperty("reasoning_content").GetString()=="provider-public-state","native continuation retains required reasoning field");
 var anthropic=new AiProviderToolCalls();
 anthropic.AnthropicMessage(JsonSerializer.SerializeToElement(new{stop_reason="tool_use",content=new object[]{new{type="thinking",thinking="public",signature="opaque-signature"},new{type="redacted_thinking",data="opaque-block"},new{type="tool_use",id="a",name="xcl2_tool_run",input=new{name="mc_jvm_arguments_audit",arguments=new{arguments=System.Array.Empty<string>()}}}}}));
 anthropic.Finish("",true);var blocks=anthropic.ReplayMessage!.Value.GetProperty("content");
 Check(blocks[0].GetProperty("signature").GetString()=="opaque-signature"&&blocks[1].GetProperty("data").GetString()=="opaque-block","opaque Anthropic blocks preserved");
 var messages=new List<(string role,object content)>{("system","system"),("user","request"),("assistant","先计算"),("user",exchange)};
 var payload=new Dictionary<string,JsonElement>{{"messages",JsonSerializer.SerializeToElement(messages.Select(m=>new{role=m.role,content=m.content is AiLookupExchange?"result":m.content}))}};
 AiLookupExchange.Apply(payload,messages,false,"other-endpoint");
 Check(!payload["messages"].GetRawText().Contains("opaque")&&!payload["messages"].GetRawText().Contains("reasoning_content"),"native state never crosses endpoint scope");
 var streamingCalls=new AiProviderToolCalls();
 streamingCalls.OpenAI(JsonSerializer.SerializeToElement(new{reasoning_content="first ",tool_calls=new[]{new{index=0,id="stream",function=new{name="xcl2_tool_run",arguments="{\"name\":\"mc_jvm_arguments_audit\","}}}}),null,true);
 streamingCalls.OpenAI(JsonSerializer.SerializeToElement(new{reasoning_content="second",tool_calls=new[]{new{index=0,function=new{arguments="\"arguments\":{\"arguments\":[]}}"}}}}),"tool_calls",true);
 streamingCalls.Finish("",false);
 Check(streamingCalls.ReplayMessage!.Value.GetProperty("reasoning_content").GetString()=="first second","streamed native reasoning reassembled once");
 var anthroStream=new AiProviderToolCalls();
 foreach(var frame in new object[]{new{type="content_block_start",index=0,content_block=new{type="thinking",thinking=""}},new{type="content_block_delta",index=0,delta=new{type="thinking_delta",thinking="public"}},new{type="content_block_delta",index=0,delta=new{type="signature_delta",signature="sig-part-1"}},new{type="content_block_delta",index=0,delta=new{type="signature_delta",signature="-part-2"}},new{type="content_block_stop",index=0},new{type="content_block_start",index=1,content_block=new{type="tool_use",id="tool-1",name="xcl2_tool_run",input=new{}}},new{type="content_block_delta",index=1,delta=new{type="input_json_delta",partial_json="{\"name\":\"mc_jvm_arguments_audit\",\"arguments\":{\"arguments\":[]}}"}},new{type="content_block_stop",index=1},new{type="message_delta",delta=new{stop_reason="tool_use"}}})anthroStream.Anthropic(JsonSerializer.SerializeToElement(frame));
 anthroStream.Finish("",true);
 Check(anthroStream.ReplayMessage!.Value.GetProperty("content")[0].GetProperty("signature").GetString()=="sig-part-1-part-2","streamed Anthropic signature preserved exactly");
 var invalid=new AiProviderToolCalls();invalid.OpenAI(JsonSerializer.SerializeToElement(new{tool_calls=new[]{new{id="bad",function=new{name="xcl2_tool_run",arguments="{"}}}}),"tool_calls",false);
 Check(invalid.Finish("",false).Contains("INVALID_NATIVE_TOOL_ARGUMENTS"),"truncated native JSON cannot execute");
 int dispatched=0;var many=Enumerable.Repeat(parsed.Single(),20).ToList();
 var outcome=await AiLauncherToolBatch.RunAsync(many,new AiToolActionBudget(0),new(),_=>null,_=>{dispatched++;return Task.FromResult(("ok",false));},default);
 Check(dispatched==20&&outcome.Stop==null,"unlimited sequential calls have no hidden cap");
}

void PreferencesAndTimeline()
{
 var config=new AiAssistantConfig();
 Check(AiToolPreferences.SendsFull(config,"mc_java_compatibility")&&!AiToolPreferences.SendsFull(config,"xml_compare_structure"),"mixed defaults");
 config.ToolPreferences["mc_java_compatibility"]=new(){Enabled=false};
 var catalog=AiToolPreferences.Catalog(config);
 Check(!catalog.Contains("mc_java_compatibility"),"disabled tool absent from catalog");
 var search=JsonDocument.Parse(registry.Search("mc_java_compatibility",null,0,12,config:config)).RootElement;
 Check(search.GetProperty("total").GetInt32()==0,"disabled tool absent from discovery");
 config.ToolPreferences["xml_compare_structure"]=new(){DescriptionMode=AiToolDescriptionMode.Full};
 Check(AiToolPreferences.FullTools(config).Contains("xml_compare_structure"),"per-tool full disclosure");
 var snap=new AiAssistantActivity{Kind=AiActivityKind.Reasoning,Details="public",ReplyTextOffset=3};var view=new AiActivityVm(snap);
 Check(view.HeaderLabel=="正在思考"&&!view.IsExpanded,"reasoning starts folded with live label");
 var timeline=new AiReplyTimeline();timeline.Refresh("前文。后文。",new[]{view},true);
 Check(timeline.ReplyParts.Count==3&&((AiReplyTextVm)timeline.ReplyParts[0]).Text=="前文。","reasoning interleaved below visible prose");
 var group=(AiExecutionGroupVm)timeline.ReplyParts[1];
 Check(!group.IsExpanded&&group.Activities.Single()==view,"execution group starts collapsed and contains only activities");
 group.IsExpanded=true;view.IsExpanded=true;
 var done=snap.Clone();done.Status=AiActivityStatus.Completed;view.Update(done);
 AiActivityVm Activity(AiActivityKind kind,string title,int offset,AiActivityStatus status=AiActivityStatus.Completed)
  =>new(new AiAssistantActivity{Kind=kind,Title=title,ReplyTextOffset=offset,Status=status});
 var searchActivity=Activity(AiActivityKind.Tool,"AI 工具 · search_project",3);
 var commandActivity=Activity(AiActivityKind.Command,"执行命令",3);
 var fileActivity=Activity(AiActivityKind.CodeChange,"已应用 · example.txt",6);
 var failedCommand=Activity(AiActivityKind.Command,"执行命令",6,AiActivityStatus.Failed);
 timeline.Refresh("前文。后文。结尾。",new[]{searchActivity,view,commandActivity,fileActivity,failedCommand},true);
 Check(timeline.ReplyParts.Count==5&&ReferenceEquals(timeline.ReplyParts[1],group),"contiguous activities share a group even when an earlier card arrives late");
 Check(group.IsExpanded&&view.IsExpanded&&view.HeaderLabel=="已思考"&&group.Activities.Count==3&&group.Activities[1]==view,"streaming preserves both disclosure levels");
 Check(group.Header.Contains("搜索")&&group.Header.Contains("执行了命令"),"summary comes from actual completed activity types");
 var secondGroup=(AiExecutionGroupVm)timeline.ReplyParts[3];
 Check(secondGroup.Activities.Count==2&&secondGroup.Header.Contains("修改了文件")&&secondGroup.Header.Contains("失败")&&!secondGroup.Header.Contains("执行了命令"),"separate group after visible text; failed command not reported as successful");
 group.IsExpanded=false;
 Check(view.IsExpanded&&!group.IsExpanded&&!secondGroup.IsExpanded,"outer disclosure does not change individual or neighboring disclosures");
 Check(string.Concat(timeline.ReplyParts.OfType<AiReplyTextVm>().Select(p=>p.Text))=="前文。后文。结尾。","timeline never drops answer text");
 timeline.Refresh("前文。后文。结尾。",new[]{view,commandActivity,fileActivity,failedCommand},false);
 Check(ReferenceEquals(group,timeline.ReplyParts[1])&&!group.IsExpanded&&group.Activities.Count==2&&view.IsExpanded,"filtering a group member does not reset remaining group/card state");
}
