using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace XCL2.App.Services;

internal static partial class AiPracticalTools
{
    private static void RegisterWorkspace(AiToolRegistry r)
    {
        r.Add("fs_find_broken_json", "workspace", "在目录中检查最多 128 份 JSON（每份 2 MiB、合计 16 MiB），返回语法错误的文件、行号、字节列；明确列出跳过数。", "path:string", AiToolScope.WorkspaceRead,
            (c,a,ct) => ScanTextFiles(c,a,ct,"json"));
        r.Add("fs_verify_checksum_manifest", "workspace", "读取 SHA-256/SHA-1/SHA-512 校验清单（哈希 空格 [*]相对文件名），文件名相对清单目录；最多 512 项/64 MiB。algorithm 默认为 SHA256。", "path:string algorithm?:string", AiToolScope.WorkspaceRead,
            (c,a,ct) =>
            {
                var manifest=S(a,"path");var folder=Path.GetDirectoryName(manifest)??"";var expected=new List<CheckFile>();
                foreach(var line in Lines(Text(c,manifest,ct)).Where(l=>!string.IsNullOrWhiteSpace(l)&&!l.TrimStart().StartsWith('#')))
                {
                    var match=Regex.Match(line,@"^([a-fA-F0-9]+)\s+\*?(.+)$");if(!match.Success)throw new ArgumentException("清单行格式无效。");
                    expected.Add(new(Path.Combine(folder,match.Groups[2].Value),Opt(a,"algorithm","SHA256").ToUpperInvariant().Replace("-",""),match.Groups[1].Value));
                }
                return Verify(c,expected,ct);
            });
        r.Add("fs_detect_merge_conflicts", "workspace", "在最多 128 个 UTF-8 文本文件中定位 Git 合并冲突标记（<<<<<<<、=======、>>>>>>>），只返回路径、行号和标记类型，合计最多 16 MiB。", "path:string", AiToolScope.WorkspaceRead,
            (c,a,ct) => ScanTextFiles(c,a,ct,"conflicts"));
        r.Add("zip_validate_paths", "workspace", "检查 ZIP 中绝对路径、../、盘符、反斜杠、符号链接、同名/大小写冲突、Windows 非法名称及高解压倍率；仅查看目录，不解压。", "path:string", AiToolScope.WorkspaceRead,
            (c,a,ct) =>
            {
                using var file=Open(c,S(a,"path"));using var zip=Archive(file);var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var issues=new List<object>();long inflated=0;
                foreach(var e in zip.Entries)
                {
                    ct.ThrowIfCancellationRequested();var name=e.FullName;var normalized=name.Replace('\\','/');
                    string? problem=normalized.StartsWith('/')||Regex.IsMatch(normalized,@"^[A-Za-z]:")||normalized.Split('/').Any(p=>p=="..")?"unsafe_path":
                        name.Contains('\\')?"nonportable_separator":((e.ExternalAttributes>>16)&0xf000)==0xa000?"symbolic_link":
                        !seen.Add(normalized.TrimEnd('/'))?"duplicate_or_case_collision":normalized.Split('/').Where(p=>p.Length>0).Any(NonPortable)?"nonportable_name":
                        e.Length>ByteBudget||e.Length/Math.Max(1d,e.CompressedLength)>1000?"high_expansion":null;
                    inflated=checked(inflated+e.Length);if(problem!=null)issues.Add(new {entry=Clip(name),issue=problem});
                }
                return AiToolResult.Json(new {entries=zip.Entries.Count,declaredUncompressedBytes=inflated,issueCount=issues.Count,issues=issues.Take(100)});
            });
        r.Add("zip_test_archive", "workspace", "逐项尝试解压读取 ZIP/Jar 并核对声明长度，最多 64 MiB 解压数据；不落盘。只验证解压与长度，不验证 ZIP CRC，跳过项会明确返回。", "path:string", AiToolScope.WorkspaceRead,
            (c,a,ct) =>
            {
                using var file=Open(c,S(a,"path"));using var zip=Archive(file);long budget=ByteBudget;int checkedEntries=0,skipped=0;var issues=new List<object>();var buffer=new byte[32768];
                foreach(var e in zip.Entries)
                {
                    ct.ThrowIfCancellationRequested();if(e.FullName.EndsWith('/'))continue;
                    if(e.Length>budget){skipped++;continue;}
                    try
                    {
                        using var input=e.Open();long bytes=0;int n;
                        while((n=input.Read(buffer))>0){ct.ThrowIfCancellationRequested();bytes+=n;budget-=n;if(budget<0)throw new IOException("解压数据超过累计 64 MiB 限制。");}
                        checkedEntries++;if(bytes!=e.Length)issues.Add(new {entry=Clip(e.FullName),issue="length_mismatch"});
                    }
                    catch(InvalidDataException){issues.Add(new {entry=Clip(e.FullName),issue="decompression_failed"});}
                }
                return AiToolResult.Json(new {entries=zip.Entries.Count,checkedEntries,skipped,crcVerified=false,issueCount=issues.Count,issues=issues.Take(80)});
            });
        r.Add("fs_dependency_inventory", "workspace", "只读汇总目录中的 package.json 与 .csproj 直接依赖，最多解析 128 份清单/16 MiB，包含开发依赖与版本声明；不安装、不执行脚本。", "path:string", AiToolScope.WorkspaceRead,
            (c,a,ct) => DependencyInventory(c,a,ct));
        r.Add("fs_secret_scan", "workspace", "在最多 128 个 UTF-8 文本文件中查找私钥头、Bearer、常见 token/API key/password 赋值；只返回路径、行号和类型，不返回匹配值。合计 16 MiB；启发式检查可能漏报或误报。", "path:string", AiToolScope.WorkspaceRead,
            (c,a,ct) => ScanTextFiles(c,a,ct,"secrets"));
        r.Add("fs_filename_portability", "workspace", "检查目录文件名的 Windows 保留名、非法字符、末尾空格/点、过长路径及忽略大小写冲突，帮助定位整合包解压问题。只读，跳过符号链接。", "path:string", AiToolScope.WorkspaceRead,
            (c,a,ct) =>
            {
                var files=Files(c,S(a,"path"),ct);var issues=files.Where(p=>p.Replace('\\','/').Split('/').Any(NonPortable)||p.Length>240)
                    .Select(p=>new {path=Clip(p),issue=p.Length>240?"long_relative_path":"nonportable_name"}).ToList();
                issues.AddRange(files.GroupBy(p=>p,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1).SelectMany(g=>g.Select(p=>new {path=Clip(p),issue="case_collision"})));
                return Rows(issues,100);
            });
    }
    private static bool NonPortable(string name)=>name.EndsWith(' ')||name.EndsWith('.')||name.Any(c=>c<32||"<>:\"|?*".Contains(c))||
        Regex.IsMatch(name,@"^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)",RegexOptions.IgnoreCase)||name.Length>255;

    private static AiToolResult ScanTextFiles(AiToolContext c,JsonElement a,CancellationToken ct,string kind)
    {
        var files=Files(c,S(a,"path"),ct);var issues=new List<object>();long budget=16*1024*1024;int checkedFiles=0,skipped=0;
        foreach(var path in files)
        {
            ct.ThrowIfCancellationRequested();if(kind=="json"&&!path.EndsWith(".json",StringComparison.OrdinalIgnoreCase))continue;
            var info=new FileInfo(c.ReadPath(path));if(checkedFiles>=128||info.Length>Math.Min(budget,TextLimit)){skipped++;continue;}
            string text;
            try{text=Text(c,path,ct);}catch(System.Text.DecoderFallbackException){skipped++;continue;}
            if(text.Contains('\0')){skipped++;continue;}checkedFiles++;budget-=info.Length;
            if(kind=="json")
            {
                try{using var doc=JsonDocument.Parse(text);}
                catch(JsonException ex){issues.Add(new {path=Clip(path),line=(ex.LineNumber??0)+1,byteColumn=(ex.BytePositionInLine??0)+1,issue="invalid_json"});}
                continue;
            }
            var lines=Lines(text);
            for(int i=0;i<lines.Length;i++)
            {
                ct.ThrowIfCancellationRequested();string? issue=null;var line=lines[i];
                if(kind=="conflicts")issue=line.StartsWith("<<<<<<<",StringComparison.Ordinal)?"conflict_start":line=="======="?"conflict_separator":line.StartsWith(">>>>>>>",StringComparison.Ordinal)?"conflict_end":null;
                else if(line.Contains("-----BEGIN ",StringComparison.Ordinal)&&line.Contains("PRIVATE KEY-----",StringComparison.Ordinal))issue="private_key_header";
                else if(Regex.IsMatch(line,@"\bBearer\s+[A-Za-z0-9._~+/=-]{8,}",RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(100)))issue="bearer_token";
                else if(Regex.IsMatch(line,"(?:api[_-]?key|access[_-]?token|secret|password)\\s*[\"']?\\s*[:=]\\s*[\"']?[^\\s\"',;]{6,}",RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(100)))issue="credential_assignment";
                if(issue!=null&&issues.Count<200)issues.Add(new {path=Clip(path),line=i+1,issue});
            }
        }
        return AiToolResult.Json(new {checkedFiles,skipped,resultsCapped=issues.Count>=200,issues});
    }
    private static AiToolResult DependencyInventory(AiToolContext c,JsonElement a,CancellationToken ct)
    {
        var files=Files(c,S(a,"path"),ct).Where(p=>Path.GetFileName(p).Equals("package.json",StringComparison.OrdinalIgnoreCase)||p.EndsWith(".csproj",StringComparison.OrdinalIgnoreCase)).ToList();
        var results=new List<object>();long budget=16*1024*1024;int parsed=0,skipped=0;
        foreach(var path in files)
        {
            ct.ThrowIfCancellationRequested();var info=new FileInfo(c.ReadPath(path));if(parsed>=128||info.Length>Math.Min(TextLimit,budget)){skipped++;continue;}
            var text=Text(c,path,ct);budget-=info.Length;parsed++;
            if(path.EndsWith(".csproj",StringComparison.OrdinalIgnoreCase))
            {
                var xml=SecureXml(text);foreach(var p in xml.Descendants().Where(e=>e.Name.LocalName=="PackageReference"))
                    if(results.Count<200)results.Add(new {path=Clip(path),name=Clip((string?)p.Attribute("Include")??(string?)p.Attribute("Update")),version=Clip((string?)p.Attribute("Version")??p.Elements().FirstOrDefault(e=>e.Name.LocalName=="Version")?.Value),kind="nuget"});
            }
            else
            {
                var json=Json(text);foreach(var kind in new[]{"dependencies","devDependencies","peerDependencies","optionalDependencies"})
                    foreach(var p in Child(json,kind).PropertiesSafe())if(results.Count<200)results.Add(new {path=Clip(path),name=Clip(p.Name),version=Clip(p.Value.ToString()),kind});
            }
        }
        return AiToolResult.Json(new {manifests=files.Count,parsed,skipped,resultsCapped=results.Count>=200,items=results});
    }
}
