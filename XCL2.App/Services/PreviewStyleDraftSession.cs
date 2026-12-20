using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>Each style retains its own customizations; only explicit reset discards its details.</summary>
internal sealed class PreviewStyleDraftSession
{
    private readonly Dictionary<PreviewBrandStyle, PreviewStylePreferences> _drafts = new();
    private readonly Dictionary<PreviewBrandStyle, PreviewStylePreferences> _baseline = new();

    internal void Clear() { _drafts.Clear(); _baseline.Clear(); }

    internal void Reload(PreviewStylePreferences current, IReadOnlyDictionary<string, PreviewStylePreferences>? saved)
    {
        _drafts.Clear();
        _baseline.Clear();
        if (saved != null)
            foreach (var (name, value) in saved)
                if (value != null && Enum.TryParse<PreviewBrandStyle>(name, true, out var brand) && Enum.IsDefined(brand))
                {
                    var normalized = PreviewStylePolicy.Normalize(value);
                    normalized.Brand = brand;
                    _drafts[brand] = normalized;
                }
        var active = PreviewStylePolicy.Normalize(current);
        // Existing configurations had only PreviewStyle. Seed its profile without
        // marking a freshly opened editor as modified or changing its appearance.
        _drafts[active.Brand] = active;
        foreach (var pair in _drafts) _baseline[pair.Key] = pair.Value.Copy();
    }

    internal bool HasChanges(PreviewStylePreferences current)
    {
        Remember(current);
        return _drafts.Any(pair => !PreviewStylePolicy.Equivalent(pair.Value,
            _baseline.TryGetValue(pair.Key, out var original) ? original : PreviewStylePolicy.Preset(pair.Key)));
    }

    internal Dictionary<string, PreviewStylePreferences> SavedSnapshot() =>
        _baseline.ToDictionary(pair => pair.Key.ToString(), pair => pair.Value.Copy(), StringComparer.OrdinalIgnoreCase);

    internal Dictionary<string, PreviewStylePreferences> Export(PreviewStylePreferences current,
        IReadOnlyDictionary<string, PreviewStylePreferences>? latest)
    {
        Remember(current);
        var result = new Dictionary<string, PreviewStylePreferences>(StringComparer.OrdinalIgnoreCase);
        if (latest != null)
            foreach (var (name, value) in latest)
                if (value != null) result[name] = value.Copy();
        foreach (var (brand, value) in _drafts)
            if (!result.ContainsKey(brand.ToString()) || brand == current.Brand || !_baseline.TryGetValue(brand, out var original) ||
                !PreviewStylePolicy.Equivalent(original, value)) result[brand.ToString()] = value.Copy();
        return result;
    }

    private void Remember(PreviewStylePreferences current)
    {
        var normalized = PreviewStylePolicy.Normalize(current);
        _drafts[normalized.Brand] = normalized;
    }

    internal PreviewStylePreferences Switch(PreviewStylePreferences current, PreviewBrandStyle destination)
    {
        Remember(current);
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
