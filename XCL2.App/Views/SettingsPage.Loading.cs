using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private void DeferSettingsPanel(Panel host, Func<FrameworkElement> create)
    {
        DependencyObject? ancestor = host;
        while (ancestor != null && ancestor is not Expander) ancestor = LogicalTreeHelper.GetParent(ancestor);
        if (ancestor is not Expander section) { host.Children.Add(create()); return; }
        bool created = false;
        section.Expanded += (_, e) =>
        {
            if (created || !ReferenceEquals(e.OriginalSource, section)) return;
            RunWithoutDirtyTracking(() => host.Children.Add(create()));
            created = true;
        };
    }

    private void InitializeLazyPluginSettings()
    {
        var host = new StackPanel();
        var section = new Expander
        {
            Header = Loc.T("Str_Nav_Plugins", "插件管理"), Content = host,
            ToolTip = "插件设置、启动策略、扩展设置与 API 开发中心"
        };
        PluginSettingsHost.Children.Add(section);
        bool created = false;
        section.Expanded += (_, e) =>
        {
            if (created || !ReferenceEquals(e.OriginalSource, section)) return;
            RunWithoutDirtyTracking(() => InitializePluginSettings(host));
            created = true;
        };
    }

    private void MaterializeSettingsSection(FrameworkElement section, Action create)
    {
        // Each experience expander starts empty and is populated once. Its new
        // controls are the only values to add to the saved baseline.
        var existing = _uiFingerprintReady
            ? BuildSettingsUiFingerprint(section).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal)
            : null;
        RunWithoutDirtyTracking(create);
        if (!_uiFingerprintReady) return;
        var added = BuildSettingsUiFingerprint(section).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        _lastSavedUiFingerprint = string.Join("\n", _lastSavedUiFingerprint.Split('\n').Concat(added.Where(line => existing?.Contains(line) != true)).OrderBy(line => line, StringComparer.Ordinal));
        if (_uxSettingsReady)
            foreach (var (key, value) in CaptureUxSettingsValues(section)) _uxSavedValues.TryAdd(key, value);
        ApplySettingsItemVisibility();
    }

    private void EnsureAnimationRows()
    {
        if (_animationControls.Count != 0) return;
        MaterializeSettingsSection(AnimationOptionsPanel, () =>
        {
            InitializeAnimationSettings(_owner.ConfigService.Config);
            RegisterAnimationResets();
        });
    }

    private static bool MatchSettingWords(string text, string[] words)
    {
        var normalized = FeatureSearchMatcher.Normalize(text);
        return words.All(word => normalized.Contains(word, StringComparison.CurrentCultureIgnoreCase));
    }

    private void PrepareOptionalRows(string[] words)
    {
        if (_animationControls.Count == 0 && AnimationSettingsService.Options.Any(option => MatchSettingWords(option.Label + " 动画 强度 时长", words)))
            EnsureAnimationRows();
        if (_sidebarLabelControls.Count == 0 && SidebarPreferences.Labels.Any(label =>
            MatchSettingWords((label.ResourceKey == null ? label.DefaultText : TryFindResource(label.ResourceKey) as string ?? label.DefaultText) + " 导航文字", words)))
            EnsureSidebarLabels();
    }

    private IEnumerable<Action> MatchingExperienceGroups(string[] words)
    {
        var comparer = System.Globalization.CultureInfo.CurrentUICulture.CompareInfo;
        foreach (var (_, group) in _lazyExperienceGroups)
            if (words.All(word => comparer.IndexOf(group.SearchText.Value, word,
                System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0))
                yield return group.Build;
    }
}
