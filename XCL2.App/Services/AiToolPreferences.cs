using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>One policy for discovery, prompts, and live execution. A description never grants access.</summary>
internal static class AiToolPreferences
{
    private static readonly HashSet<string> DefaultFull = new(StringComparer.Ordinal)
    {
        "fs_stat", "fs_tail_text", "fs_match_context", "fs_sha256", "fs_detect_format", "fs_largest_files",
        "fs_compare_text", "zip_list_entries", "zip_preview_text", "mc_crash_findings", "mc_log_exceptions",
        "mc_version_profile", "mc_server_properties", "mc_jvm_arguments_audit", "mc_mod_dependency_check",
        "mc_java_compatibility", "fs_find_broken_json", "json_validate", "json_format", "json_diff",
        "text_diff_lines", "math_calculate", "view_image", "image_info"
    };

    internal static bool IsEnabled(AiAssistantConfig config, string name)
        => config.ToolPreferences?.TryGetValue(name, out var preference) != true || preference?.Enabled != false;

    internal static bool SendsFull(AiAssistantConfig config, string name)
    {
        var mode = config.ToolPreferences?.GetValueOrDefault(name)?.DescriptionMode ?? AiToolDescriptionMode.Default;
        return mode == AiToolDescriptionMode.Full || mode != AiToolDescriptionMode.Index && DefaultFull.Contains(name);
    }

    internal static Dictionary<string, AiToolPreference> Copy(AiAssistantConfig config)
        => (config.ToolPreferences ?? new()).Where(p => p.Value != null)
            .ToDictionary(p => p.Key, p => p.Value with { }, StringComparer.Ordinal);

    internal static HashSet<string> FullTools(AiAssistantConfig config) => AiToolRegistry.Default.All
        .Where(t => IsEnabled(config, t.Name) && SendsFull(config, t.Name)).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);

    internal static string Catalog(AiAssistantConfig config) => string.Join("\n", AiToolRegistry.Default.All
        .Where(t => IsEnabled(config, t.Name)).OrderBy(t => t.Category).ThenBy(t => t.Name, StringComparer.Ordinal)
        .Select(t => SendsFull(config, t.Name) ? AiToolRegistry.Default.Detail(t.Name)
            : t.Name + " | " + t.Category + " | " + t.Description.Replace('\n', ' ')[..Math.Min(54, t.Description.Length)]
                + " | xcl2_tool_details(" + t.Name + ")"));
}
