using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace XCL2.App.Services;

internal static partial class AiPracticalTools
{
    private static void RegisterData(AiToolRegistry r)
    {
        r.Add("json_schema_validate", "data", "用 JSON Schema 常用子集验证 text：type、required、properties、additionalProperties、items、enum、minimum/maximum、min/maxLength、pattern、min/maxItems。schema 为对象，其他断言关键字会报错；最多 10000 节点。", "text:string schema:object", AiToolScope.Pure,
            (_,a,ct) => ValidateSchema(Json(S(a,"text")),a.GetProperty("schema"),ct));
        r.Add("json_three_way_merge", "data", "三方合并 JSON 配置：base 为共同原版，left/right 为两份修改，递归合并对象；数组视为整体。双方同一位置改成不同值时报告冲突路径，merged 返回 null。", "base:string left:string right:string", AiToolScope.Pure,
            (_,a,ct) => ThreeWay(Json(S(a,"base")),Json(S(a,"left")),Json(S(a,"right")),ct));
        r.Add("json_redact_keys", "data", "按 keys 中不区分大小写的属性名递归遮盖 JSON 值，保留结构；replacement 默认 [REDACTED]。仅转换传入文字，不访问文件。", "text:string keys:array replacement?:string", AiToolScope.Pure,
            (_,a,ct) =>
            {
                var keys=a.GetProperty("keys").EnumerateArray().Select(x=>x.ValueKind==JsonValueKind.String?x.GetString()!:throw new ArgumentException("keys 只能包含字符串。")).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if(keys.Count is <1 or >100)throw new ArgumentException("keys 需包含 1～100 项。");
                var root=JsonNode.Parse(S(a,"text"));int count=0;
                void Redact(JsonNode? node,int depth)
                {
                    ct.ThrowIfCancellationRequested();if(depth>64)throw new ArgumentException("JSON 过深。");
                    if(node is JsonObject obj)foreach(var p in obj.ToArray())
                    {if(keys.Contains(p.Key)){obj[p.Key]=Opt(a,"replacement","[REDACTED]");count++;}else Redact(p.Value,depth+1);}
                    else if(node is JsonArray arr)foreach(var child in arr)Redact(child,depth+1);
                }
                Redact(root,0);return AiToolResult.Json(new {redacted=count,value=root});
            });
        r.Add("properties_patch", "data", "为常规 Java properties 生成修改后的文本，changes 为字符串/布尔/数字值对象，remove 为要删除的键数组。保留注释和换行，去除被修改键的重复项；遇到续行或转义键会报错。不写文件。", "text:string changes:object remove?:array", AiToolScope.Pure,
            (_,a,ct) => PatchProperties(a,ct));
        r.Add("xml_compare_structure", "data", "比较 before/after XML 的元素路径、属性和有效文本，忽略格式化空白；禁止 DTD/外部实体，最多 5000 项，返回前 80 处差异。", "before:string after:string", AiToolScope.Pure,
            (_,a,ct) =>
            {
                var before=XmlMap(SecureXml(S(a,"before")),ct);var after=XmlMap(SecureXml(S(a,"after")),ct);
                return Rows(before.Keys.Union(after.Keys).Order(StringComparer.Ordinal).Where(k=>before.GetValueOrDefault(k)!=after.GetValueOrDefault(k))
                    .Select(k=>new {path=Clip(k,400),before=before.TryGetValue(k,out var b)?Clip(b,240):null,after=after.TryGetValue(k,out var n)?Clip(n,240):null}),80);
            });
    }
    private static bool Equal(JsonElement? a,JsonElement? b)=>a==null?b==null:b!=null&&JsonNode.DeepEquals(JsonNode.Parse(a.Value.GetRawText()),JsonNode.Parse(b.Value.GetRawText()));
    private static string Pointer(string path,string key)=>path+"/"+key.Replace("~","~0").Replace("/","~1");
    private static AiToolResult ThreeWay(JsonElement baseline,JsonElement left,JsonElement right,CancellationToken ct)
    {
        var conflicts=new List<string>();int nodes=0;
        (bool Exists, JsonNode? Value) Merge(JsonElement? b,JsonElement? l,JsonElement? r,string path)
        {
            ct.ThrowIfCancellationRequested();if(++nodes>10000)throw new ArgumentException("合并节点超过 10000。");
            (bool,JsonNode?) Copy(JsonElement? e)=>(e.HasValue,e==null?null:JsonNode.Parse(e.Value.GetRawText()));
            if(Equal(l,r))return Copy(l);if(Equal(b,l))return Copy(r);if(Equal(b,r))return Copy(l);
            if(l?.ValueKind==JsonValueKind.Object&&r?.ValueKind==JsonValueKind.Object&&(b==null||b?.ValueKind==JsonValueKind.Object))
            {
                var result=new JsonObject();var bd=b?.PropertiesSafe().ToDictionary(p=>p.Name,p=>p.Value)??new();
                var ld=l.Value.PropertiesSafe().ToDictionary(p=>p.Name,p=>p.Value);var rd=r.Value.PropertiesSafe().ToDictionary(p=>p.Name,p=>p.Value);
                foreach(var key in bd.Keys.Union(ld.Keys).Union(rd.Keys).Order(StringComparer.Ordinal))
                {
                    JsonElement? Get(Dictionary<string,JsonElement> d)=>d.TryGetValue(key,out var v)?v:null;
                    var value=Merge(Get(bd),Get(ld),Get(rd),Pointer(path,key));
                    if(value.Exists)result[key]=value.Value;
                }
                return (true,result);
            }
            conflicts.Add(path.Length==0?"/":path);return Copy(l);
        }
        var merged=Merge(baseline,left,right,"");return AiToolResult.Json(new {merged=conflicts.Count==0?merged.Value:null,conflictCount=conflicts.Count,conflicts=conflicts.Take(100)});
    }
    private static AiToolResult ValidateSchema(JsonElement value,JsonElement schema,CancellationToken ct)
    {
        var allowed=new HashSet<string>(new[]{"$schema","title","description","default","type","required","properties","additionalProperties","items","enum","minimum","maximum","minLength","maxLength","pattern","minItems","maxItems"},StringComparer.Ordinal);
        var errors=new List<object>();int nodes=0;
        void Visit(JsonElement v,JsonElement s,string path,int depth)
        {
            ct.ThrowIfCancellationRequested();if(++nodes>10000||depth>64)throw new ArgumentException("验证节点或深度超过限制。");
            if(s.ValueKind!=JsonValueKind.Object)throw new ArgumentException("子 schema 必须为对象。");
            foreach(var p in s.EnumerateObject())if(!allowed.Contains(p.Name))throw new ArgumentException("不支持的 schema 关键字："+p.Name);
            void Error(string code){if(errors.Count<100)errors.Add(new {path=path.Length==0?"/":Clip(path,400),issue=code});}
            bool IsType(string type)=>type switch
            {"object"=>v.ValueKind==JsonValueKind.Object,"array"=>v.ValueKind==JsonValueKind.Array,"string"=>v.ValueKind==JsonValueKind.String,"null"=>v.ValueKind==JsonValueKind.Null,"boolean"=>v.ValueKind is JsonValueKind.True or JsonValueKind.False,"number"=>v.ValueKind==JsonValueKind.Number,"integer"=>v.ValueKind==JsonValueKind.Number&&v.TryGetDecimal(out var n)&&decimal.Truncate(n)==n,_=>throw new ArgumentException("不支持的 type："+type)};
            if(s.TryGetProperty("type",out var type))
            {
                bool ok=type.ValueKind==JsonValueKind.String?IsType(type.GetString()!):type.ValueKind==JsonValueKind.Array?type.EnumerateArray().Any(t=>IsType(t.GetString()!)):throw new ArgumentException("type 格式无效。");
                if(!ok){Error("type");return;}
            }
            if(s.TryGetProperty("enum",out var en)&&!en.EnumerateArray().Any(e=>Equal(v,e)))Error("enum");
            if(v.ValueKind==JsonValueKind.Object)
            {
                if(s.TryGetProperty("required",out var req))foreach(var key in req.EnumerateArray())if(!v.TryGetProperty(key.GetString()!,out _))Error("required:"+Clip(key.GetString()));
                var properties=Child(s,"properties");var additional=Child(s,"additionalProperties");
                foreach(var p in v.EnumerateObject())
                {
                    if(properties.ValueKind==JsonValueKind.Object&&properties.TryGetProperty(p.Name,out var sub))Visit(p.Value,sub,Pointer(path,p.Name),depth+1);
                    else if(additional.ValueKind==JsonValueKind.False)Error("additional_property:"+Clip(p.Name));
                    else if(additional.ValueKind==JsonValueKind.Object)Visit(p.Value,additional,Pointer(path,p.Name),depth+1);
                }
            }
            else if(v.ValueKind==JsonValueKind.Array)
            {
                if(s.TryGetProperty("minItems",out var min)&&v.GetArrayLength()<min.GetInt32())Error("minItems");
                if(s.TryGetProperty("maxItems",out var max)&&v.GetArrayLength()>max.GetInt32())Error("maxItems");
                if(s.TryGetProperty("items",out var items)){int i=0;foreach(var item in v.EnumerateArray())Visit(item,items,Pointer(path,(i++).ToString(CultureInfo.InvariantCulture)),depth+1);}
            }
            else if(v.ValueKind==JsonValueKind.String)
            {
                var text=v.GetString()!;int length=text.EnumerateRunes().Count();
                if(s.TryGetProperty("minLength",out var min)&&length<min.GetInt32())Error("minLength");
                if(s.TryGetProperty("maxLength",out var max)&&length>max.GetInt32())Error("maxLength");
                if(s.TryGetProperty("pattern",out var pattern)&&!Regex.IsMatch(text,pattern.GetString()!,RegexOptions.None,TimeSpan.FromMilliseconds(100)))Error("pattern");
            }
            else if(v.ValueKind==JsonValueKind.Number)
            {
                double n=v.GetDouble();if(s.TryGetProperty("minimum",out var min)&&n<min.GetDouble())Error("minimum");
                if(s.TryGetProperty("maximum",out var max)&&n>max.GetDouble())Error("maximum");
            }
        }
        Visit(value,schema,"",0);return AiToolResult.Json(new {valid=errors.Count==0,errors,errorsCapped=errors.Count>=100});
    }
    private static AiToolResult PatchProperties(JsonElement a,CancellationToken ct)
    {
        var source=S(a,"text");var lines=Lines(source);if(lines.Any(l=>l.EndsWith('\\')))throw new ArgumentException("含续行的 properties 暂不支持自动修改。");
        var changes=a.GetProperty("changes").EnumerateObject().ToDictionary(p=>p.Name,p=>p.Value);var remove=Array(Child(a,"remove")).Select(v=>v.GetString()??"").ToHashSet();
        foreach(var key in changes.Keys.Concat(remove))if(!Regex.IsMatch(key,@"^[A-Za-z0-9_.-]+$"))throw new ArgumentException("键仅支持字母、数字、下划线、点和连字符。");
        if(changes.Keys.Any(remove.Contains))throw new ArgumentException("同一个键不能同时修改和删除。");
        string Value(JsonElement v)
        {
            var text=v.ValueKind switch{JsonValueKind.String=>v.GetString()!,JsonValueKind.True=>"true",JsonValueKind.False=>"false",JsonValueKind.Number=>v.GetRawText(),_=>throw new ArgumentException("修改值只能为字符串、布尔或数字。")};
            return text.Replace("\\","\\\\").Replace("\r","\\r").Replace("\n","\\n").Replace("\t","\\t").Replace(" ","\\ ");
        }
        var result=new List<string>();var written=new HashSet<string>();
        foreach(var line in lines)
        {
            ct.ThrowIfCancellationRequested();var trimmed=line.TrimStart();if(trimmed.Length==0||trimmed[0] is '#' or '!'){result.Add(line);continue;}
            int split=line.IndexOfAny(new[]{'=',':'});if(split<0){result.Add(line);continue;}
            var key=line[..split].Trim();if(key.Contains('\\'))throw new ArgumentException("含转义键的 properties 暂不支持自动修改。");
            if(remove.Contains(key))continue;if(!changes.TryGetValue(key,out var replacement)){result.Add(line);continue;}
            if(written.Add(key))result.Add(key+"="+Value(replacement));
        }
        foreach(var p in changes)if(written.Add(p.Key)){if(result.Count>0&&result[^1].Length==0)result.RemoveAt(result.Count-1);result.Add(p.Key+"="+Value(p.Value));}
        return AiToolResult.Text(string.Join(source.Contains("\r\n",StringComparison.Ordinal)?"\r\n":"\n",result));
    }
    private static XDocument SecureXml(string text)
    {
        using var input=new StringReader(text);using var reader=XmlReader.Create(input,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=TextLimit});
        return XDocument.Load(reader,LoadOptions.None);
    }
    private static Dictionary<string,string> XmlMap(XDocument doc,CancellationToken ct)
    {
        var map=new Dictionary<string,string>(StringComparer.Ordinal);
        void Visit(XElement e,string path,int depth)
        {
            ct.ThrowIfCancellationRequested();if(map.Count>5000||depth>64)throw new ArgumentException("XML 超过 5000 项或 64 层。");
            map[path]="#element";foreach(var attribute in e.Attributes())map[path+"/@"+attribute.Name]=attribute.Value;
            var text=string.Concat(e.Nodes().OfType<XText>().Select(t=>t.Value)).Trim();if(text.Length>0)map[path+"/#text"]=text;
            var counts=new Dictionary<XName,int>();foreach(var child in e.Elements()){counts[child.Name]=counts.GetValueOrDefault(child.Name)+1;Visit(child,path+"/"+child.Name+"["+counts[child.Name]+"]",depth+1);}
        }
        if(doc.Root!=null)Visit(doc.Root,"/"+doc.Root.Name+"[1]",0);return map;
    }
}
