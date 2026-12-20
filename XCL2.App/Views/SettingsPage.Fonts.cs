using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private sealed record ScopedFontOption(string DisplayName, string? Value, bool IsEnabled = true)
    {
        // Fingerprints fall back to ToString for the null-valued default choice.
        public override string ToString() => Value ?? "";
    }

    private void PopulateScopedFontCombo(ComboBox combo, string? currentValue)
    {
        combo.DisplayMemberPath = nameof(ScopedFontOption.DisplayName);
        combo.SelectedValuePath = nameof(ScopedFontOption.Value);
        var style = new Style(typeof(ComboBoxItem), combo.ItemContainerStyle ?? combo.TryFindResource(typeof(ComboBoxItem)) as Style);
        style.Setters.Add(new Setter(IsEnabledProperty, new Binding(nameof(ScopedFontOption.IsEnabled))));
        combo.ItemContainerStyle = style;
        SetScopedFontOptions(combo, Array.Empty<ScopedFontOption>(), currentValue);

        // The normal ComboBox style already supplies a recycling VirtualizingStackPanel.
        // Assign data once; only visible rows receive ComboBoxItem containers.
        bool populating = false;
        long populatedUntil = 0;
        combo.DropDownOpened += async (_, _) =>
        {
            if (!IsLoaded || populating || Environment.TickCount64 < populatedUntil) return;
            populating = true;
            var token = _pageLoadCancellation?.Token ?? CancellationToken.None;
            var loading = new ScopedFontOption(Loc.T("Str_Legacy_bfa7342def2022a6", "正在加载字体…"), null, false);
            RunWithoutDirtyTracking(() => SetScopedFontOptions(combo,
                combo.Items.OfType<ScopedFontOption>().Where(option => option.IsEnabled).Append(loading),
                combo.SelectedValue as string));
            try
            {
                var names = await FontService.GetInstalledFontFamilyNamesAsync(token);
                if (!IsLoaded || token.IsCancellationRequested) return;
                RunWithoutDirtyTracking(() => SetScopedFontOptions(combo,
                    names.Select(name => new ScopedFontOption(name, name)), combo.SelectedValue as string));
                populatedUntil = Environment.TickCount64 + (long)FontService.InstalledFontCacheLifetime.TotalMilliseconds;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch
            {
                if (IsLoaded && !token.IsCancellationRequested)
                    RunWithoutDirtyTracking(() => SetScopedFontOptions(combo,
                        combo.Items.OfType<ScopedFontOption>().Where(option => option.IsEnabled).Append(
                            new ScopedFontOption(Loc.T("Str_Settings_FontLoadRetry", "字体加载失败，重新展开可重试"), null, false)),
                        combo.SelectedValue as string));
            }
            finally
            {
                if (combo.Items.OfType<ScopedFontOption>().Any(option => ReferenceEquals(option, loading)))
                    RunWithoutDirtyTracking(() => SetScopedFontOptions(combo,
                        combo.Items.OfType<ScopedFontOption>().Where(option => !ReferenceEquals(option, loading)),
                        combo.SelectedValue as string));
                populating = false;
            }
        };
    }

    private static bool IsScopedFontCombo(ComboBox combo)
        => combo.ItemsSource is IEnumerable<ScopedFontOption>;

    private static void SetScopedFontOptions(ComboBox combo, IEnumerable<ScopedFontOption> values, string? selected)
    {
        selected = string.IsNullOrWhiteSpace(selected) ? null : selected;
        var options = values.Where(option => !option.IsEnabled || !string.IsNullOrWhiteSpace(option.Value))
            .DistinctBy(option => option.Value ?? option.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        options.Insert(0, new ScopedFontOption(Loc.T("Str_Legacy_d67d788f53a43916", "跟随全局"), null));
        if (selected != null && !options.Any(option => option.IsEnabled && string.Equals(option.Value, selected, StringComparison.OrdinalIgnoreCase)))
            options.Insert(1, new ScopedFontOption(selected, selected));
        combo.ItemsSource = options;
        combo.SelectedItem = options.First(option => option.IsEnabled && string.Equals(option.Value, selected, StringComparison.OrdinalIgnoreCase));
    }
}
