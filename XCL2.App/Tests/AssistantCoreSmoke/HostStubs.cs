// Only WPF/host boundaries are substituted. Diagnostics, parsers, streaming, replay,
// preferences, registry validation, activity view-model and timeline are linked production files.
using System.Text.Json;
namespace XCL2.App.Models
{
 public enum AiWorkMode{Chat,Plan,Build}
 public sealed class AiAssistantConfig
 {
  public Dictionary<string,AiToolPreference> ToolPreferences{get;set;}=new();
  public AiWorkMode WorkMode{get;set;}=AiWorkMode.Build;
  public long ActivityRetentionSeconds{get;set;}
  public bool ShowSubAgents{get;set;}=true;public bool ShowCodeChanges{get;set;}=true;public bool ShowEditingFiles{get;set;}=true;public bool ShowCommands{get;set;}=true;public bool ShowReasoningSummary{get;set;}=true;public bool ShowReasoning{get;set;}=true;
 }
}
namespace XCL2.App.Services
{
 internal static class AiMediaTools{internal record CaptureTarget;internal static void Register(AiToolRegistry r){}}
 internal static class AiWorkspaceTools{internal static void Register(AiToolRegistry r){}}
 internal static class AiMinecraftTools{internal static void Register(AiToolRegistry r){}}
 internal static class AiDataTools{internal static void Register(AiToolRegistry r){}}
 internal static class AiUtilityTools{internal static void Register(AiToolRegistry r){}}
 internal static class AiAttachmentService
 {
  internal const int MaxImageBytes=8*1024*1024;
  internal static bool IsUnsafeComponent(string s)=>s.Length==0||s==".."||s.Contains(':')||s.Contains('\\')||s.EndsWith(' ')||s.EndsWith('.');
  internal static bool IsManagedAttachmentPath(string s)=>false;
 }
 internal static class AiAuthorizationSnapshot{internal static void DemandCurrent(){}}
 internal sealed class ConfigService
 {
  internal static ConfigService? Active{get;set;}=new();internal AppConfig Config{get;}=new();
  internal sealed class AppConfig{internal XCL2.App.Models.AiAssistantConfig AiAssistant{get;}=new();}
 }
 internal static class AiWorkModeContext{internal static XCL2.App.Models.AiWorkMode ResolveCurrentMode(XCL2.App.Models.AiWorkMode mode)=>mode;}
 internal static class AiWorkModePolicy
 {
  internal static bool Allows(XCL2.App.Models.AiWorkMode mode,string action)=>mode==XCL2.App.Models.AiWorkMode.Build||mode==XCL2.App.Models.AiWorkMode.Plan&&action=="read_workspace_file";
  internal static string GetDeniedMessage(XCL2.App.Models.AiWorkMode mode)=>"denied";
 }
 internal static class AiFileAccessService
 {
  internal static string Root="";internal static IReadOnlyList<string> GetApprovedRoots()=>new[]{Root};internal static bool IsProtectedForWrite(string path)=>false;
 }
 internal static class AiCommandPermissionService{internal static string? GetAccessDenial(XCL2.App.Models.AiAssistantConfig config,string action,string path,XCL2.App.Models.AiWorkMode mode)=>null;}
 internal static class AiWorkspacePathPolicy
 {
  internal static void EnsureNoLinks(string path)
  {for(var node=path;!string.IsNullOrEmpty(node);node=System.IO.Path.GetDirectoryName(node)){if(System.IO.File.Exists(node)||System.IO.Directory.Exists(node))if((System.IO.File.GetAttributes(node)&System.IO.FileAttributes.ReparsePoint)!=0)throw new UnauthorizedAccessException("link");}}
 }
 internal static class Loc{internal static string T(string key,string fallback)=>fallback;internal static string F(string key,string fallback,params object?[] args)=>string.Format(fallback,args);}
 internal static class AiUsageAccounting{internal record Usage;internal static Usage? Parse(JsonElement e)=>null;}
 internal static class AiAssistantService{internal static object ToolExchangeContent(AiLookupExchange exchange,string text)=>text;}
}
