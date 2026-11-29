using System.Text.Encodings.Web;
using System.Text.Json;
using XCL2.App.Models;

namespace XCL2.App.Services;

internal enum AiToolScope { Pure, WorkspaceRead, Workspace, Media }

internal sealed record AiToolResult(string Message, string? MimeType = null, byte[]? ImageBytes = null)
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal static AiToolResult Text(string message)
    {
        const int maxChars = 48_000;
        if (message.Length <= maxChars) return new(message);
        return new(message[..maxChars] + $"\n[文本已截断，原结果共 {message.Length} 字符。请缩小范围。]");
    }

    internal static AiToolResult Json(object? value)
    {
        var json = JsonSerializer.Serialize(value, JsonOptions);
        // Never pass broken JSON to a model as if it were a complete structured result.
        return json.Length <= 48_000 ? new(json) : throw new ArgumentException("结果超过 48000 字符。请缩小输入范围或减少输出条目。");
    }

    internal static AiToolResult Image(string text, string mime, byte[] bytes)
    {
        if (mime is not ("image/png" or "image/jpeg" or "image/webp" or "image/gif") ||
            bytes.Length is 0 || bytes.LongLength > AiAttachmentService.MaxImageBytes)
            throw new ArgumentException("图片格式或大小超出模型附件限制。");
        return new(Text(text).Message, mime, bytes);
    }
}

internal sealed record AiToolParameter(string Name, string Type, bool Optional);

internal sealed class AiToolDefinition
{
    private readonly Func<AiToolContext, JsonElement, CancellationToken, Task<AiToolResult>> _handler;
    private readonly Dictionary<string, AiToolParameter> _parameters = new(StringComparer.Ordinal);
    internal string Name { get; }
    internal string Category { get; }
    internal string Description { get; }
    internal string Signature { get; }
    internal AiToolScope Scope { get; }

    internal AiToolDefinition(string name, string category, string description, string signature, AiToolScope scope,
        Func<AiToolContext, JsonElement, CancellationToken, Task<AiToolResult>> handler)
    {
        Name = name;
        Category = category;
        Description = description;
        Scope = scope;
        Signature = signature;
        _handler = handler;
        foreach (var token in signature.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = token.Split(':');
            if (parts.Length != 2 || parts[1] is not ("string" or "int" or "number" or "bool" or "object" or "array"))
                throw new InvalidOperationException($"工具 {name} 的参数定义无效：{token}");
            var optional = parts[0].EndsWith('?');
            var key = optional ? parts[0][..^1] : parts[0];
            _parameters.Add(key, new(key, parts[1], optional));
        }
    }

    internal void ValidateArguments(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object || args.GetRawText().Length > 256_000)
            throw new ArgumentException("arguments 必须是最多 256000 字符的 JSON 对象。");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in args.EnumerateObject())
        {
            if (!seen.Add(field.Name) || !_parameters.TryGetValue(field.Name, out var parameter))
                throw new ArgumentException($"工具 {Name} 收到了未知或重复的参数 {field.Name}。签名：{Signature}");
            var value = field.Value;
            bool valid = parameter.Type switch
            {
                "string" => value.ValueKind == JsonValueKind.String,
                "int" => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _),
                "number" => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var n) && double.IsFinite(n),
                "bool" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "object" => value.ValueKind == JsonValueKind.Object,
                "array" => value.ValueKind == JsonValueKind.Array,
                _ => false
            };
            if (!valid) throw new ArgumentException($"工具 {Name} 的参数 {field.Name} 必须为 {parameter.Type}。");
        }
        foreach (var parameter in _parameters.Values)
            if (!parameter.Optional && !seen.Contains(parameter.Name))
                throw new ArgumentException($"工具 {Name} 缺少必填参数 {parameter.Name} ({parameter.Type})。");
    }

    internal Task<AiToolResult> ExecuteAsync(AiToolContext context, JsonElement args, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateArguments(args);
        return _handler(context.ForTool(Scope), args, ct);
    }
}

internal sealed class AiToolRegistry
{
    private readonly Dictionary<string, AiToolDefinition> _tools = new(StringComparer.Ordinal);
    internal static AiToolRegistry Default { get; } = new();
    internal IReadOnlyCollection<AiToolDefinition> All => _tools.Values;

    private AiToolRegistry()
    {
        AiMediaTools.Register(this);
        AiWorkspaceTools.Register(this);
        AiMinecraftTools.Register(this);
        AiDataTools.Register(this);
        AiUtilityTools.Register(this);
        AiPracticalTools.Register(this);
        AiExtendedTools.Register(this);
    }

    internal void Add(string name, string category, string description, string signature, AiToolScope scope,
        Func<AiToolContext, JsonElement, CancellationToken, Task<AiToolResult>> handler)
        => _tools.Add(name, new(name, category, description, signature, scope, handler));

    internal void Add(string name, string category, string description, string signature, AiToolScope scope,
        Func<AiToolContext, JsonElement, CancellationToken, AiToolResult> handler)
        => Add(name, category, description, signature, scope,
            (context, args, ct) => Task.Run(() => handler(context, args, ct), ct));

    internal bool TryGet(string name, out AiToolDefinition definition) => _tools.TryGetValue(name, out definition!);

    /// <summary>Short discovery payload is safe for the model; the full schema is only returned on a separate request.</summary>
    internal string CompactCatalog()
    {
        // No per-tool request examples or JSON schemas here. One shared request path keeps this list compact.
        return string.Join("\n", _tools.Values.OrderBy(t => t.Category).ThenBy(t => t.Name, StringComparer.Ordinal)
            .Select(t => t.Name + " | " + t.Category + " | " + ShortDescription(t.Description)
                + " | xcl2_tool_details(" + t.Name + ")"));
    }

    internal string Detail(string name)
    {
        if (!TryGet(name, out var tool)) throw new ArgumentException("未知工具：" + name);
        return JsonSerializer.Serialize(new
        {
            name = tool.Name, category = tool.Category, description = tool.Description,
            parameters = tool.Signature, scope = tool.Scope.ToString(),
            request_path = "xcl2_tool_details(name=\"" + tool.Name + "\")",
            execution_path = "xcl2_tool_run(name,arguments,workspace?)",
            instructions = "参数名称、类型必须严格遵循 parameters；路径只允许位于已批准的工作目录内。失败后根据实际错误修正，不能猜测或绕过授权。"
        }, AiToolResult.JsonOptions);
    }

    private static string ShortDescription(string value)
    {
        var line = value.Replace('\n', ' ').Trim();
        return line.Length <= 54 ? line : line[..54] + "…";
    }

    internal string Search(string? query, string? category, int offset, int limit, bool compact = false, AiAssistantConfig? config = null)
    {
        if (offset < 0 || limit is < 1 or > 40) throw new ArgumentException("offset 必须非负，limit 应为 1～40。");
        category = category?.Trim();
        if (!string.IsNullOrEmpty(category) && !_tools.Values.Any(t => t.Category.Equals(category, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("category 可选 media、workspace、minecraft、data、utility。");
        var keywords = (query ?? "").Trim().Split(new[] { ' ', ',', '，', '\t', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        if (keywords.Length > 12 || keywords.Any(word => word.Length > 128)) throw new ArgumentException("搜索词过长，请使用简短关键词。");
        var matches = _tools.Values
            .Where(t => config == null || AiToolPreferences.IsEnabled(config, t.Name))
            .Where(t => string.IsNullOrEmpty(category) || t.Category.Equals(category, StringComparison.OrdinalIgnoreCase))
            .Select(t => (Tool: t, Rank: SearchRank(t, keywords)))
            .Where(item => item.Rank >= 0)
            .OrderByDescending(item => item.Rank)
            .ThenBy(item => item.Tool.Name, StringComparer.Ordinal)
            .Select(item => item.Tool).ToList();
        var page = matches.Skip(offset).Take(limit).ToArray();
        int? next = offset < matches.Count - page.Length ? offset + page.Length : null;
        if (config != null)
            return JsonSerializer.Serialize(new
            {
                total = matches.Count, offset, next,
                tools = page.Select(tool =>
                {
                    var item = new Dictionary<string, object>
                    {
                        ["name"] = tool.Name, ["category"] = tool.Category,
                        ["usage"] = AiToolPreferences.SendsFull(config, tool.Name) ? tool.Description : ShortDescription(tool.Description),
                        ["request_path"] = "xcl2_tool_details(name=\"" + tool.Name + "\")"
                    };
                    if (AiToolPreferences.SendsFull(config, tool.Name))
                    { item["parameters"] = tool.Signature; item["scope"] = tool.Scope.ToString(); }
                    return item;
                })
            }, AiToolResult.JsonOptions);
        if (compact)
            return JsonSerializer.Serialize(new
            {
                total = matches.Count, offset, next,
                tools = page.Select(tool => new
                {
                    name = tool.Name, category = tool.Category,
                    usage = ShortDescription(tool.Description),
                    request_path = "xcl2_tool_details(name=\"" + tool.Name + "\")"
                }).ToArray()
            }, AiToolResult.JsonOptions);
        return JsonSerializer.Serialize(new
        {
            total = matches.Count, offset, next,
            tools = page.Select(tool => new
            {
                name = tool.Name, category = tool.Category,
                usage = tool.Description,
                request_path = "xcl2_tool_details(name=\"" + tool.Name + "\")",
                parameters = tool.Signature, scope = tool.Scope.ToString()
            }).ToArray()
        }, AiToolResult.JsonOptions);
    }

    private static int SearchRank(AiToolDefinition tool, string[] keywords)
    {
        int rank = 0;
        foreach (var word in keywords)
        {
            if (tool.Name.Equals(word, StringComparison.OrdinalIgnoreCase)) rank += 100;
            else if (tool.Name.Contains(word, StringComparison.OrdinalIgnoreCase)) rank += 10;
            else if (tool.Description.Contains(word, StringComparison.OrdinalIgnoreCase) ||
                     tool.Category.Equals(word, StringComparison.OrdinalIgnoreCase)) rank += 3;
            else return -1;
        }
        return rank;
    }
}
