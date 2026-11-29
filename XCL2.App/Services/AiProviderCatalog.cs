using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using XCL2.App.Models;

namespace XCL2.App.Services;

public enum AiProviderGroup { Compatible, Official, Hosted, Gateway, CommunityGateway, Community, Local }

public sealed class AiProviderPreset
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string BaseUrl { get; init; } = "";
    public AiApiProtocol Protocol { get; init; }
    public AiProviderGroup Group { get; init; }
    public string DocumentationUrl { get; init; } = "";
    public string KeyUrl { get; init; } = "";
    public string SourceUrl { get; init; } = "";
    public string KeySourceUrl { get; init; } = "";
    public string ClassificationSourceUrl { get; init; } = "";
    public bool IsTemplate => Group == AiProviderGroup.Compatible;
    public string GroupLabel => Group switch
    {
        AiProviderGroup.Compatible => Loc.T("Str_AiProvider_GroupCompatible", "兼容格式 · 自定义"),
        AiProviderGroup.Official => Loc.T("Str_AiProvider_GroupOfficial", "模型厂商官方接口"),
        AiProviderGroup.Hosted => Loc.T("Str_AiProvider_GroupHosted", "托管推理平台"),
        AiProviderGroup.CommunityGateway => Loc.T("Str_AiProvider_GroupCommunity", "更多社区供应商") + " · " + Loc.T("Str_AiProvider_GroupGateway", "聚合与中转服务"),
        AiProviderGroup.Gateway => Loc.T("Str_AiProvider_GroupGateway", "聚合与中转服务"),
        AiProviderGroup.Local => Loc.T("Str_AiProvider_GroupLocal", "本地服务"),
        _ => Loc.T("Str_AiProvider_GroupCommunity", "更多社区供应商")
    };
    public string DisplayName => $"{Name} · {GroupLabel}";
}

/// <summary>Offline directory; selection never probes an endpoint or sends credentials.</summary>
public static class AiProviderCatalog
{
    private sealed class CatalogDocument
    {
        public int SchemaVersion { get; set; }
        public List<AiProviderPreset> Providers { get; set; } = new();
    }

    private static readonly Lazy<IReadOnlyList<AiProviderPreset>> Entries = new(Load);
    public static IReadOnlyList<AiProviderPreset> All => Entries.Value;

    public static IReadOnlyList<AiProviderPreset> Search(string? query)
    {
        var terms = (query ?? "").Normalize(System.Text.NormalizationForm.FormKC)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return All.Where(p => p.IsTemplate || terms.All(term =>
            CultureInfo.InvariantCulture.CompareInfo.IndexOf(
                $"{p.Name} {p.Id} {p.BaseUrl} {p.Protocol} {p.GroupLabel} {SearchAliases(p.Group)}", term,
                CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0)).ToArray();
    }

    private static string SearchAliases(AiProviderGroup group) => group switch
    {
        AiProviderGroup.Official => "official 官方 厂商",
        AiProviderGroup.Hosted => "hosted inference 托管 推理",
        AiProviderGroup.CommunityGateway => "community gateway aggregator relay 社区 中转 聚合",
        AiProviderGroup.Gateway => "gateway aggregator relay 中转 聚合",
        AiProviderGroup.Community => "community 社区",
        AiProviderGroup.Local => "local 本地",
        _ => "compatible custom 兼容 自定义"
    };

    public static bool IsWebLink(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.UserInfo);

    public static AiProviderPreset? FindByEndpoint(string? baseUrl, AiApiProtocol protocol)
    {
        if (!TryNormalizeEndpoint(baseUrl, out var endpoint)) return null;
        return All.FirstOrDefault(p => !p.IsTemplate && p.Protocol == protocol
            && TryNormalizeEndpoint(p.BaseUrl, out var candidate) && candidate == endpoint);
    }

    private static bool TryNormalizeEndpoint(string? value, out string normalized)
    {
        try { normalized = AiEndpointRouting.NormalizeBaseUrl(value); return true; }
        catch (ArgumentException) { normalized = ""; return false; }
    }

    private static IReadOnlyList<AiProviderPreset> Load()
    {
        var templates = new[]
        {
            new AiProviderPreset { Id = "compatible-openai", Name = Loc.T("Str_AiProvider_TemplateOpenAI", "OpenAI 兼容供应商"), Protocol = AiApiProtocol.OpenAI },
            new AiProviderPreset { Id = "compatible-anthropic", Name = Loc.T("Str_AiProvider_TemplateAnthropic", "Anthropic 兼容供应商"), Protocol = AiApiProtocol.Anthropic }
        };
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("XCL2.App.Resources.Data.AiProviderCatalog.json");
        if (stream == null) return templates;
        try
        {
            var options = new JsonSerializerOptions();
            options.Converters.Add(new JsonStringEnumConverter());
            var catalog = JsonSerializer.Deserialize<CatalogDocument>(stream, options);
            if (catalog?.SchemaVersion != 1) return templates;
            var valid = catalog.Providers.Where(p => !string.IsNullOrWhiteSpace(p.Id)
                && !string.IsNullOrWhiteSpace(p.Name) && Enum.IsDefined(p.Protocol)
                && Enum.IsDefined(p.Group) && !p.IsTemplate && ValidEndpoint(p.BaseUrl)
                && IsWebLink(p.KeyUrl) && IsWebLink(p.DocumentationUrl) && IsWebLink(p.SourceUrl)
                && (p.KeySourceUrl.Length == 0 || IsWebLink(p.KeySourceUrl))
                && (p.ClassificationSourceUrl.Length == 0 || IsWebLink(p.ClassificationSourceUrl)));
            return templates.Concat(valid.DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p.Group).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)).ToArray();
        }
        catch (JsonException) { return templates; }
    }

    private static bool ValidEndpoint(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !string.IsNullOrEmpty(uri.UserInfo)
            || value.Contains('{') || value.Contains('}') || !string.IsNullOrEmpty(uri.Query)) return false;
        return uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback;
    }
}
