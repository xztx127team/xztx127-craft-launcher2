using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>Switching a style is reversible within one editor; only an explicit reset discards its details.</summary>
internal sealed class PreviewStyleDraftSession
{
    private readonly Dictionary<PreviewBrandStyle, PreviewStylePreferences> _drafts = new();

    internal void Clear() => _drafts.Clear();

    internal PreviewStylePreferences Switch(PreviewStylePreferences current, PreviewBrandStyle destination)
    {
        var normalized = PreviewStylePolicy.Normalize(current);
        _drafts[normalized.Brand] = normalized;
        return _drafts.TryGetValue(destination, out var remembered)
            ? remembered.Copy() : PreviewStylePolicy.Preset(destination);
    }

    internal PreviewStylePreferences Reset(PreviewBrandStyle brand)
    {
        var preset = PreviewStylePolicy.Preset(brand);
        _drafts[brand] = preset.Copy();
        return preset;
    }
}
