using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XCL2.App.Services;

internal static partial class AiPracticalTools
{
    private static void RegisterMinecraft(AiToolRegistry r)
    {
        r.Add("mc_java_compatibility", "minecraft", "将版本 JSON 明确声明的 javaVersion.majorVersion 与 java_major 比较；继承链或声明缺失时返回 unknown，不猜测。", "path:string java_major:int", AiToolScope.WorkspaceRead,
            (c,a,ct) =>
            {
                int actual = a.GetProperty("java_major").GetInt32();
                if (actual < 1 || actual > 200) throw new ArgumentException("java_major 无效。");
                var root = JsonFile(c, S(a,"path"), ct); var declared = Child(Child(root,"javaVersion"),"majorVersion");
                int? required = declared.TryInt();
                return AiToolResult.Json(new { installed = actual, required, status = required == null ? "unknown" : actual < required ? "too_old" : actual == required ? "matches_declared" : "newer_than_declared",
                    inheritsFrom = Field(root,"inheritsFrom"), note = "较新的 Java 不保证与旧加载器或模组兼容；未解析继承链。" });
            });
        r.Add("mc_jvm_arguments_audit", "minecraft", "检查 JVM 参数数组的堆内存格式、Xms/Xmx 大小关系、重复系统属性及互斥垃圾回收器；不执行 Java。", "arguments:array", AiToolScope.Pure,
            (_,a,ct) => AuditJvm(a,ct));
        r.Add("mc_mod_dependency_check", "minecraft", "扫描目录中最多 256 个 Jar 的 Fabric 硬依赖 ID 和 provides，返回未解析依赖及版本约束。environment 可提供 minecraft/java/fabricloader 等已知 ID；不计算版本约束，不展开嵌套 Jar。", "path:string environment?:object", AiToolScope.WorkspaceRead,
            (c,a,ct) =>
            {
                var mods = Mods(c,S(a,"path"),ct); var available = mods.SelectMany(m => m.Provides.Prepend(m.Id)).Where(x=>x.Length>0).ToHashSet(StringComparer.Ordinal);
                foreach (var p in Child(a,"environment").PropertiesSafe()) available.Add(p.Name);
                var requirements = mods.Where(m=>m.Loader=="fabric").SelectMany(m => m.Depends.PropertiesSafe().Select(d=>new
                    { mod = Clip(m.Id), dependency = Clip(d.Name), constraint = Clip(d.Value.ToString()), resolvedId = available.Contains(d.Name), versionChecked = false })).ToArray();
                return AiToolResult.Json(new { files = mods.Count, requirements = requirements.Take(120), total = requirements.Length,
                    truncated = requirements.Length>120, note = "未解析 ID 不等同于确定缺失；游戏/加载器环境和嵌套 Jar 可能提供该 ID。版本兼容性尚未验证。" });
            });
        r.Add("mc_mod_duplicate_ids", "minecraft", "扫描模组目录，查找多个 Fabric/Quilt Jar 声明相同 ID 的情况，列出版本和文件名。Forge 元数据不推测 ID。", "path:string", AiToolScope.WorkspaceRead,
            (c,a,ct) => Rows(Mods(c,S(a,"path"),ct).Where(m=>m.Id.Length>0).GroupBy(m=>m.Id,StringComparer.Ordinal).Where(g=>g.Count()>1)
                .Select(g=>new { id = Clip(g.Key), files = g.Take(20).Select(m=>new { path=Clip(m.Path), version=Clip(m.Version) }) })));
        r.Add("mc_mod_loader_audit", "minecraft", "汇总模组目录中 Fabric、Quilt、Forge、NeoForge 元数据与未知 Jar，定位混装加载器；多加载器 Jar 会分别列出。", "path:string", AiToolScope.WorkspaceRead,
            (c,a,ct) => Rows(Mods(c,S(a,"path"),ct).Select(m=>new { path=Clip(m.Path), loader=m.Loader, id=Clip(m.Id) }),100));
        r.Add("mc_mod_side_audit", "minecraft", "依据 Fabric environment 或 Quilt metadata 明确声明，列出 client/server/* 运行环境；未声明时返回 unknown，不猜测服务端兼容性。", "path:string", AiToolScope.WorkspaceRead,
            (c,a,ct) => Rows(Mods(c,S(a,"path"),ct).Select(m=>new { path=Clip(m.Path), id=Clip(m.Id), environment=m.Side }),100));
        r.Add("mc_jar_class_version", "minecraft", "检查 Jar 中 class 文件头的 Java 字节码 major，给出分布和最高要求，辅助定位 UnsupportedClassVersionError；多版本 Jar 单列，不把可选版本当成硬要求。", "path:string", AiToolScope.WorkspaceRead,
            (c,a,ct) => ClassVersions(c,a,ct));
        r.Add("mc_resourcepack_compatibility", "minecraft", "读取资源包 ZIP 的 pack.mcmeta，将目标 format 与 pack_format / supported_formats 区间比较。仅检查元数据，不保证所有资源兼容。", "path:string format:int", AiToolScope.WorkspaceRead,
            (c,a,ct) =>
            {
                using var file = Open(c,S(a,"path")); using var zip=Archive(file);
                var entry=zip.GetEntry("pack.mcmeta") ?? throw new InvalidDataException("没有 pack.mcmeta。");
                var pack=Child(Json(EntryText(entry,ct)),"pack"); int target=a.GetProperty("format").GetInt32();
                int? declared=Child(pack,"pack_format").TryInt(); int? min=declared,max=declared;
                var support=Child(pack,"supported_formats");
                if(support.ValueKind==JsonValueKind.Array && support.GetArrayLength()==2){min=support[0].TryInt();max=support[1].TryInt();}
                else if(support.ValueKind==JsonValueKind.Object){min=Child(support,"min_inclusive").TryInt();max=Child(support,"max_inclusive").TryInt();}
                else if(support.ValueKind==JsonValueKind.Number) min=max=support.TryInt();
                return AiToolResult.Json(new { target, declared, min, max, status=min==null||max==null?"unknown":target>=min&&target<=max?"declared_supported":"outside_declared_range" });
            });
        r.Add("mc_language_compare", "minecraft", "比较两份 Minecraft 语言 JSON，列出缺失、多余键及 %s/%d 等格式占位符序列不同的翻译；每类最多 40 项。", "path:string other:string", AiToolScope.WorkspaceRead,
            (c,a,ct) =>
            {
                var left=JsonFile(c,S(a,"path"),ct).PropertiesSafe().ToDictionary(p=>p.Name,p=>p.Value);
                var right=JsonFile(c,S(a,"other"),ct).PropertiesSafe().ToDictionary(p=>p.Name,p=>p.Value);
                string Tokens(JsonElement v)=>string.Join("|",Regex.Matches(v.ToString(), @"%(?:\d+\$)?[-#+ 0,(]*\d*(?:\.\d+)?[A-Za-z%]",RegexOptions.None,TimeSpan.FromMilliseconds(100)).Select(m=>m.Value));
                return AiToolResult.Json(new { missingCount=left.Keys.Except(right.Keys).Count(), extraCount=right.Keys.Except(left.Keys).Count(),
                    missing=left.Keys.Except(right.Keys).Take(40), extra=right.Keys.Except(left.Keys).Take(40),
                    placeholderDifferences=left.Keys.Intersect(right.Keys).Where(k=>Tokens(left[k])!=Tokens(right[k])).Take(40) });
            });
        r.Add("mc_server_properties_audit", "minecraft", "只读检查 server.properties 的端口、人数、视距、布尔值、重复键和 RCON 空密码；不返回密码内容。支持常规 key=value 行，转义/续行会标为待人工检查。", "path:string", AiToolScope.WorkspaceRead,
            (c,a,ct) => AuditServerProperties(Text(c,S(a,"path"),ct)));
        r.Add("mc_whitelist_validate", "minecraft", "检查 whitelist.json 的数组结构、UUID/名称格式及重复记录，不修改名单。", "path:string", AiToolScope.WorkspaceRead,
            (c,a,ct) =>
            {
                var root=JsonFile(c,S(a,"path"),ct); if(root.ValueKind!=JsonValueKind.Array)throw new ArgumentException("白名单必须为数组。");
                var ids=new HashSet<Guid>();var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var issues=new List<object>();int row=0;
                foreach(var item in root.EnumerateArray())
                {
                    ct.ThrowIfCancellationRequested(); row++;var name=Field(item,"name");var uuid=Field(item,"uuid");
                    if(!Guid.TryParseExact(uuid,"D",out var id))issues.Add(new {row,issue="invalid_uuid"});else if(!ids.Add(id))issues.Add(new {row,issue="duplicate_uuid"});
                    if(!Regex.IsMatch(name,"^[A-Za-z0-9_]{1,16}$"))issues.Add(new {row,issue="invalid_java_name"});else if(!names.Add(name))issues.Add(new {row,issue="duplicate_name"});
                }
                return AiToolResult.Json(new {rows=row,issueCount=issues.Count,issues=issues.Take(100)});
            });
        r.Add("mc_log_session_timeline", "minecraft", "按日志原始行序提取启动、服务端就绪、保存、停止、崩溃等生命周期事件与原始时间文本，不推测缺失日期。", "path:string limit?:int", AiToolScope.WorkspaceRead,
            (c,a,ct) => Rows(Lines(Text(c,S(a,"path"),ct)).Select((line,i)=>new {line=i+1,text=Clip(line,320)})
                .Where(x=>Regex.IsMatch(x.text,@"Starting minecraft|Starting Minecraft|Done \(|Stopping server|Saving (?:chunks|players|worlds)|Crash report saved|Minecraft has crashed|Preparing spawn",RegexOptions.IgnoreCase)),Limit(a)));
        r.Add("mc_log_repeat_groups", "minecraft", "归并日志中的重复消息，忽略开头时间和线程字段，统计次数及首次/末次行号，保留最常见的消息样例。", "path:string limit?:int", AiToolScope.WorkspaceRead,
            (c,a,ct) => Rows(Lines(Text(c,S(a,"path"),ct)).Select((line,i)=>new { text=Clip(Regex.Replace(line,@"^(?:\[[^\]\r\n]{1,100}\]\s*){1,3}","",RegexOptions.None,TimeSpan.FromMilliseconds(100)),400), line=i+1 })
                .Where(x=>x.text.Length>0).GroupBy(x=>x.text).Where(g=>g.Count()>1).OrderByDescending(g=>g.Count()).Select(g=>new {message=g.Key,count=g.Count(),firstLine=g.First().line,lastLine=g.Last().line}),Limit(a)));
        r.Add("mc_mrpack_verify_local", "minecraft", "将 mrpack 的 modrinth.index.json 声明的文件哈希与 instance 内文件比对，最多 512 项/64 MiB；不下载、不执行包内文件。", "path:string instance:string", AiToolScope.WorkspaceRead,
            (c,a,ct) =>
            {
                using var file=Open(c,S(a,"path"));using var zip=Archive(file);
                var index=Json(EntryText(zip.GetEntry("modrinth.index.json")??throw new InvalidDataException("缺少 modrinth.index.json。"),ct));
                return Verify(c,Array(Child(index,"files")).Select(f=>
                {var hashes=Child(f,"hashes");var sha=Field(hashes,"sha512");return new CheckFile(Path.Combine(S(a,"instance"),Field(f,"path")),sha.Length>0?"SHA512":"SHA1",sha.Length>0?sha:Field(hashes,"sha1"),Child(f,"fileSize").TryLong());}),ct);
            });
        r.Add("mc_region_validate", "minecraft", "只读检查 .mca 区域文件 1024 个位置表项的越界、头部占用、半空记录及扇区重叠，不解压、不修复世界。", "path:string", AiToolScope.WorkspaceRead,
            (c,a,ct) => ValidateRegion(c,a,ct));
        r.Add("mc_library_verify_local", "minecraft", "用版本 JSON libraries[].downloads 中的 SHA-1/size 检查本地 libraries；包含声明的 natives，最多 512 项/64 MiB，不解析继承链、不下载。", "path:string libraries:string", AiToolScope.WorkspaceRead,
            (c,a,ct) =>
            {
                var root=JsonFile(c,S(a,"path"),ct);var files=new List<CheckFile>();
                foreach(var lib in Array(Child(root,"libraries")))
                {
                    var downloads=Child(lib,"downloads");var entries=new[]{Child(downloads,"artifact")}.Concat(Child(downloads,"classifiers").PropertiesSafe().Select(p=>p.Value));
                    foreach(var artifact in entries)if(Field(artifact,"path").Length>0 && Field(artifact,"sha1").Length>0)
                        files.Add(new(Path.Combine(S(a,"libraries"),Field(artifact,"path")),"SHA1",Field(artifact,"sha1"),Child(artifact,"size").TryLong()));
                }
                return Verify(c,files.Distinct(),ct);
            });
        r.Add("mc_assets_verify_local", "minecraft", "按资源索引 SHA-1 抽查本地 objects，limit 默认 40、最大 100，共享内容去重；返回索引总数和本次检查范围，累计最多 64 MiB。", "path:string objects:string limit?:int", AiToolScope.WorkspaceRead,
            (c,a,ct) =>
            {
                var root=JsonFile(c,S(a,"path"),ct);var objects=Child(root,"objects").PropertiesSafe().Select(p=>p.Value).ToList();
                var selected=objects.Select(o=>new {hash=Field(o,"hash"),size=Child(o,"size").TryLong()}).DistinctBy(o=>o.hash).Take(Limit(a)).ToList();
                var result=Verify(c,selected.Select(o=>new CheckFile(Path.Combine(S(a,"objects"),o.hash.Length>=2?o.hash[..2]:"",o.hash),"SHA1",o.hash,o.size)),ct);
                return AiToolResult.Json(new {indexObjects=objects.Count,selected=selected.Count,sampled=true,verification=Json(result.Message)});
            });
    }

    private sealed record Mod(string Path,string Loader,string Id,string Version,string Side,JsonElement Depends,string[] Provides);
    private static List<Mod> Mods(AiToolContext c,string path,CancellationToken ct)
    {
        var jars=Files(c,path,ct).Where(p=>p.EndsWith(".jar",StringComparison.OrdinalIgnoreCase)).ToList();
        if(jars.Count>256)throw new IOException("模组超过 256 个，请选择更小的目录。");
        var mods=new List<Mod>();
        foreach(var jar in jars)
        {
            ct.ThrowIfCancellationRequested();using var file=Open(c,jar);using var zip=Archive(file);bool found=false;
            foreach(var (entryName,loader) in new[]{("fabric.mod.json","fabric"),("quilt.mod.json","quilt"),("META-INF/mods.toml","forge"),("META-INF/neoforge.mods.toml","neoforge")})
            {
                var entry=zip.GetEntry(entryName);if(entry==null)continue;found=true;
                if(loader is "forge" or "neoforge"){mods.Add(new(jar,loader,"","","unknown",default,System.Array.Empty<string>()));continue;}
                if(entry.Length>256*1024)throw new IOException("模组元数据超过 256 KiB。");
                var root=Json(EntryText(entry,ct));var data=loader=="quilt"?Child(root,"quilt_loader"):root;
                mods.Add(new(jar,loader,Field(data,"id"),Field(data,"version"),Field(root,"environment") is {Length:>0} side?side:"unknown",Child(data,"depends"),
                    Array(Child(data,"provides")).Where(v=>v.ValueKind==JsonValueKind.String).Select(v=>v.GetString()!).ToArray()));
            }
            if(!found)mods.Add(new(jar,"unknown","","","unknown",default,System.Array.Empty<string>()));
        }
        return mods;
    }
    private static AiToolResult AuditJvm(JsonElement a,CancellationToken ct)
    {
        var args=Array(a.GetProperty("arguments")).Select(v=>v.GetString()??throw new ArgumentException("arguments 只能包含字符串。")).ToArray();
        if(args.Length>512)throw new ArgumentException("最多 512 个参数。");
        var issues=new List<string>();long? min=null,max=null;
        foreach(var arg in args)
        {
            ct.ThrowIfCancellationRequested();if(!arg.StartsWith("-Xm",StringComparison.Ordinal))continue;
            if(!arg.StartsWith("-Xms",StringComparison.Ordinal)&&!arg.StartsWith("-Xmx",StringComparison.Ordinal))continue;
            var match=Regex.Match(arg,@"^-Xm([sx])([0-9]+)([kKmMgG]?)$");
            if(!match.Success){issues.Add("invalid_heap_argument: "+Clip(arg));continue;}
            try
            {
                long n=long.Parse(match.Groups[2].Value,CultureInfo.InvariantCulture);int power=match.Groups[3].Value.ToLowerInvariant() switch {"k"=>1,"m"=>2,"g"=>3,_=>0};
                for(int i=0;i<power;i++)n=checked(n*1024);if(n<=0)throw new OverflowException();
                if(match.Groups[1].Value=="s"){if(min!=null)issues.Add("duplicate_Xms");min=n;}else{if(max!=null)issues.Add("duplicate_Xmx");max=n;}
            }catch(OverflowException){issues.Add("heap_size_out_of_range");}
        }
        if(min>max)issues.Add("Xms_exceeds_Xmx");
        var collectors=args.Where(x=>Regex.IsMatch(x,@"^-XX:\+Use(?:G1|Z|Shenandoah|Parallel|Serial|ConcMarkSweep)GC$")).Distinct().ToArray();
        if(collectors.Length>1)issues.Add("conflicting_collectors");
        var duplicates=args.Where(x=>x.StartsWith("-D",StringComparison.Ordinal)).Select(x=>x.Split('=',2)[0]).GroupBy(x=>x).Where(g=>g.Count()>1).Select(g=>Clip(g.Key)).ToArray();
        return AiToolResult.Json(new {minHeapBytes=min,maxHeapBytes=max,collectors,duplicateProperties=duplicates,issues});
    }
    private static AiToolResult ClassVersions(AiToolContext c,JsonElement a,CancellationToken ct)
    {
        using var file=Open(c,S(a,"path"));using var zip=Archive(file);var counts=new Dictionary<int,int>();var optional=new Dictionary<int,int>();int invalid=0;
        var headerBytes = new byte[8];
        foreach(var entry in zip.Entries.Where(e=>e.FullName.EndsWith(".class",StringComparison.Ordinal)))
        {
            ct.ThrowIfCancellationRequested();using var stream=entry.Open();Span<byte> header=headerBytes;int read=0,n;
            while(read<8&&(n=stream.Read(header[read..]))>0)read+=n;
            if(read<8||System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header)!=0xcafebabe){invalid++;continue;}
            int major=System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(header[6..]);var map=entry.FullName.StartsWith("META-INF/versions/",StringComparison.Ordinal)?optional:counts;
            map[major]=map.GetValueOrDefault(major)+1;
        }
        return AiToolResult.Json(new {classes=counts.Values.Sum(),invalidHeaders=invalid,versions=counts.OrderBy(p=>p.Key).Select(p=>new {major=p.Key,javaMajor=p.Key>=45?p.Key-44:(int?)null,count=p.Value}),multiReleaseVersions=optional,
            requiredJavaMajor=counts.Count>0?Math.Max(1,counts.Keys.Max()-44):(int?)null});
    }
    private static AiToolResult AuditServerProperties(string text)
    {
        var properties=Properties(text);var issues=new List<string>();
        foreach(var (key,min,max) in new[]{("server-port",1,65535),("query.port",1,65535),("rcon.port",1,65535),("max-players",1,int.MaxValue),("view-distance",2,32),("simulation-distance",2,32),("max-tick-time",-1,int.MaxValue)})
            if(properties.TryGetValue(key,out var value)&&(!int.TryParse(value,out int n)||n<min||n>max))issues.Add("invalid_range: "+key);
        foreach(var key in new[]{"online-mode","enable-rcon","enable-query","pvp","white-list","enforce-whitelist","allow-flight"})
            if(properties.TryGetValue(key,out var value)&&value is not ("true" or "false"))issues.Add("invalid_boolean: "+key);
        if(properties.GetValueOrDefault("enable-rcon")=="true"&&string.IsNullOrEmpty(properties.GetValueOrDefault("rcon.password")))issues.Add("rcon_enabled_with_empty_password");
        var duplicate=Lines(text).Where(l=>!string.IsNullOrWhiteSpace(l)&&!l.TrimStart().StartsWith('#')&&l.Contains('='))
            .Select(l=>l.Split('=',2)[0].Trim()).GroupBy(x=>x).Where(g=>g.Count()>1).Select(g=>Clip(g.Key)).Take(100);
        return AiToolResult.Json(new {issues,duplicateKeys=duplicate,needsManualParsing=Lines(text).Any(l=>l.EndsWith('\\')||l.Contains("\\u",StringComparison.Ordinal))});
    }
    private static AiToolResult ValidateRegion(AiToolContext c,JsonElement a,CancellationToken ct)
    {
        using var stream=Open(c,S(a,"path"));if(stream.Length<8192)throw new InvalidDataException("区域文件不足 8192 字节头部。");
        var header=new byte[4096];stream.ReadExactly(header);var occupied=new Dictionary<int,int>();var issues=new List<object>();int chunks=0;
        for(int i=0;i<1024;i++)
        {
            ct.ThrowIfCancellationRequested();int pos=i*4;int sector=(header[pos]<<16)|(header[pos+1]<<8)|header[pos+2];int count=header[pos+3];
            if(sector==0&&count==0)continue;chunks++;
            if(sector<2||count==0||(long)(sector+count)*4096>stream.Length){issues.Add(new {slot=i,issue="invalid_sector_range"});continue;}
            for(int s=sector;s<sector+count;s++)if(!occupied.TryAdd(s,i))issues.Add(new {slot=i,issue="overlap_with_"+occupied[s]});
            stream.Position=(long)sector*4096;var sizeBytes=new byte[4];stream.ReadExactly(sizeBytes);int size=System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(sizeBytes);
            if(size<1||size>(long)count*4096-4)issues.Add(new {slot=i,issue="invalid_chunk_length"});
        }
        return AiToolResult.Json(new {chunks,bytes=stream.Length,issueCount=issues.Count,issues=issues.Take(100),partialSector=stream.Length%4096!=0});
    }
}

internal static class AiDiagnosticJsonExtensions
{
    internal static int? TryInt(this JsonElement e)=>e.ValueKind==JsonValueKind.Number&&e.TryGetInt32(out int n)?n:null;
    internal static long? TryLong(this JsonElement e)=>e.ValueKind==JsonValueKind.Number&&e.TryGetInt64(out long n)?n:null;
    internal static IEnumerable<JsonProperty> PropertiesSafe(this JsonElement e)=>e.ValueKind==JsonValueKind.Object?e.EnumerateObject():Enumerable.Empty<JsonProperty>();
}
