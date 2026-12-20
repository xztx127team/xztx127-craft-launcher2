using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    // Labels and editor names can be searched without constructing the template.
    private string? _performanceSearchText;
    private static readonly string[] PerformanceLabelKeys =
    {
        "Str_Legacy_0035719a1205197c",
        "Str_Legacy_00bd3b7a45a02727",
        "Str_Legacy_04d8b4440214675c",
        "Str_Legacy_082a47c6abd77ba7",
        "Str_Legacy_083400b9d811e0dd",
        "Str_Legacy_09d276d53a6dda13",
        "Str_Legacy_0dbfcace1e81e892",
        "Str_Legacy_18b0da636b8e3a9c",
        "Str_Legacy_1a335caf74630c1c",
        "Str_Legacy_1a6ef24486f08dbb",
        "Str_Legacy_1b849b9adde46496",
        "Str_Legacy_1f8335050c973b51",
        "Str_Legacy_204885eb714b4986",
        "Str_Legacy_21389f736c18b1d1",
        "Str_Legacy_2632ecd1f589e894",
        "Str_Legacy_27b9f86bb1843a1c",
        "Str_Legacy_2af36a27ec1a2bdc",
        "Str_Legacy_2da4422200b3d18f",
        "Str_Legacy_3444571bb81c686a",
        "Str_Legacy_3c1fd897f803800c",
        "Str_Legacy_41974a0c880bb225",
        "Str_Legacy_4779ed7b1a96f6e7",
        "Str_Legacy_48acec609615b47d",
        "Str_Legacy_49e64b298f77ad17",
        "Str_Legacy_506df45a4b1f72a5",
        "Str_Legacy_54802c5033c124ce",
        "Str_Legacy_56e812a37148a075",
        "Str_Legacy_579068b440e5e2b5",
        "Str_Legacy_583e8c3e47a1a16e",
        "Str_Legacy_593a01cf65ca396a",
        "Str_Legacy_5984065610f370b9",
        "Str_Legacy_5c742c1176f01e85",
        "Str_Legacy_6ceb1a2b44f82106",
        "Str_Legacy_76f01f1177ab12f8",
        "Str_Legacy_7b0bfaefcf22127b",
        "Str_Legacy_7d29840a7dd3b5ba",
        "Str_Legacy_7dd50bba8458f6df",
        "Str_Legacy_7fcbc66a4adb91e4",
        "Str_Legacy_8544456ee79ecc2b",
        "Str_Legacy_87df776cd026d837",
        "Str_Legacy_8b656ea0b88677f6",
        "Str_Legacy_8ce555dc60e8da3f",
        "Str_Legacy_92b3889e653c5583",
        "Str_Legacy_95077ca91f970652",
        "Str_Legacy_97f1f6d0c9c50542",
        "Str_Legacy_9942329a99a3ca49",
        "Str_Legacy_9c286ff33031ca2b",
        "Str_Legacy_9fa0feaae76763a2",
        "Str_Legacy_a22e11350babda8d",
        "Str_Legacy_ac7166f1a48891cb",
        "Str_Legacy_af1def64f49906c5",
        "Str_Legacy_b41e957f9a5b5a86",
        "Str_Legacy_b43971c67629036d",
        "Str_Legacy_ba7af3d54561e5da",
        "Str_Legacy_bb5cf9cc676cb5f7",
        "Str_Legacy_bf01bfbbc0594cc0",
        "Str_Legacy_caab00e08514dbb7",
        "Str_Legacy_cc939ccd83a3b7e4",
        "Str_Legacy_cd983db2accfac2b",
        "Str_Legacy_ceec05770d466d18",
        "Str_Legacy_d080c92b5a7c5ce6",
        "Str_Legacy_d0948fc676457b9a",
        "Str_Legacy_d2f88fd98c8bc667",
        "Str_Legacy_d3e68199e499878e",
        "Str_Legacy_d67b55f9a34bc7ba",
        "Str_Legacy_df76eec59f97bda5",
        "Str_Legacy_e1177b6ea4915630",
        "Str_Legacy_e7e0b2dd007660d5",
        "Str_Legacy_f1a20d72f6a959fb",
        "Str_Legacy_f4eaaa66d5bead63",
        "Str_Legacy_f6f85a0436cd270e",
        "Str_Legacy_f71b1ce8d0178095",
        "Str_Legacy_f78a225ef2ceab6d",
        "Str_Legacy_fac6a3284cfae3e2",
        "Str_Legacy_fc1995e00a8c8843",
    };

    private void PerformanceSection_Expanded(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, sender)) EnsurePerformanceSection();
    }

    internal void PreparePerformanceSearch(string? targetName, string? text)
    {
        if (targetName?.StartsWith("Animation_", StringComparison.Ordinal) == true) EnsureAnimationRows();
        if (targetName?.StartsWith("SidebarLabel_", StringComparison.Ordinal) == true) EnsureSidebarLabels();
        if (_performanceControlsReady) return;
        if (targetName?.StartsWith("Performance", StringComparison.Ordinal) == true ||
            (!string.IsNullOrWhiteSpace(text) && MatchesPerformanceSection(new[] { FeatureSearchMatcher.Normalize(text) })))
            EnsurePerformanceSection();
    }

    private bool MatchesPerformanceSection(string[] words)
    {
        _performanceSearchText ??= FeatureSearchMatcher.Normalize(
            string.Join(" ", PerformanceLabelKeys.Select(key => TryFindResource(key) as string)) +
            " " + PerformanceOverlaySettingsGroup.Header + " B KiB MiB GiB 280 320 420 520 600 MB GB %");
        return words.All(word => _performanceSearchText.Contains(word, StringComparison.CurrentCultureIgnoreCase));
    }

    private void EnsurePerformanceSection()
    {
        if (PerformanceOverlaySettingsGroup.Content != null) return;
        MaterializeSettingsSection(PerformanceOverlaySettingsGroup, () =>
        {
            var body = (FrameworkElement)((DataTemplate)Resources["PerformanceSettingsBody"]).LoadContent();
            PerformanceOverlaySettingsGroup.Content = body;
            // Publish names for search, hidden settings and reset actions in the outer page.
            void PublishNames(DependencyObject node)
            {
                if (node is FrameworkElement element && element.Name.Length != 0)
                    RegisterName(element.Name, element);
                foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
                    PublishNames(child);
            }
            PublishNames(body);
            InitializePerformanceOverlaySettings(_owner.ConfigService.Config);
            InstallPreciseSliderEditors(PerformanceOverlayFontSlider, PerformanceOverlayOpacitySlider);
            RefreshPreciseSliderEditors();
            RegisterPreferenceResets(performanceOnly: true);
            RegisterHardwarePerformanceResets(_pageDefaults);
            RegisterUxReset(PerformanceOverlayScopeCombo, () => SelectComboByTag(PerformanceOverlayScopeCombo, _pageDefaults.PerformanceOverlayAllInstances ? "All" : "Selected"));
            if (PerformanceOverlaySettingsGroup.Header is string group) InstallUxGroupResetMenu(PerformanceOverlaySettingsGroup, group);
            foreach (var combo in FindSettingsControls<ComboBox>(body)) HookSettingsCombo(combo);
            if (IsLoaded) SubscribePerformanceOverlayUpdates();
        });
    }

    private CheckBox PerformanceOverlayEnabledCheck => (CheckBox)FindName(nameof(PerformanceOverlayEnabledCheck))!;
    private CheckBox PerformanceOverlaySystemCpuCheck => (CheckBox)FindName(nameof(PerformanceOverlaySystemCpuCheck))!;
    private CheckBox PerformanceOverlaySystemMemoryCheck => (CheckBox)FindName(nameof(PerformanceOverlaySystemMemoryCheck))!;
    private CheckBox PerformanceOverlayMemoryPercentCheck => (CheckBox)FindName(nameof(PerformanceOverlayMemoryPercentCheck))!;
    private CheckBox PerformanceOverlayLauncherCheck => (CheckBox)FindName(nameof(PerformanceOverlayLauncherCheck))!;
    private CheckBox PerformanceOverlayGamesCheck => (CheckBox)FindName(nameof(PerformanceOverlayGamesCheck))!;
    private CheckBox PerformanceOverlayGameCpuCheck => (CheckBox)FindName(nameof(PerformanceOverlayGameCpuCheck))!;
    private CheckBox PerformanceOverlayGameMemoryCheck => (CheckBox)FindName(nameof(PerformanceOverlayGameMemoryCheck))!;
    private CheckBox PerformanceOverlayGameTotalsCheck => (CheckBox)FindName(nameof(PerformanceOverlayGameTotalsCheck))!;
    private CheckBox PerformanceOverlayPidCheck => (CheckBox)FindName(nameof(PerformanceOverlayPidCheck))!;
    private CheckBox PerformanceOverlayGpuCheck => (CheckBox)FindName(nameof(PerformanceOverlayGpuCheck))!;
    private StackPanel PerformanceOverlayGpuOptions => (StackPanel)FindName(nameof(PerformanceOverlayGpuOptions))!;
    private CheckBox PerformanceOverlayGpuUtilizationCheck => (CheckBox)FindName(nameof(PerformanceOverlayGpuUtilizationCheck))!;
    private ComboBox PerformanceOverlayGpuUtilizationFormatCombo => (ComboBox)FindName(nameof(PerformanceOverlayGpuUtilizationFormatCombo))!;
    private CheckBox PerformanceOverlayGpuDedicatedMemoryCheck => (CheckBox)FindName(nameof(PerformanceOverlayGpuDedicatedMemoryCheck))!;
    private ComboBox PerformanceOverlayGpuDedicatedMemoryUnitCombo => (ComboBox)FindName(nameof(PerformanceOverlayGpuDedicatedMemoryUnitCombo))!;
    private CheckBox PerformanceOverlayGpuSharedMemoryCheck => (CheckBox)FindName(nameof(PerformanceOverlayGpuSharedMemoryCheck))!;
    private ComboBox PerformanceOverlayGpuSharedMemoryUnitCombo => (ComboBox)FindName(nameof(PerformanceOverlayGpuSharedMemoryUnitCombo))!;
    private CheckBox PerformanceOverlayNpuCheck => (CheckBox)FindName(nameof(PerformanceOverlayNpuCheck))!;
    private StackPanel PerformanceOverlayNpuOptions => (StackPanel)FindName(nameof(PerformanceOverlayNpuOptions))!;
    private CheckBox PerformanceOverlayNpuUtilizationCheck => (CheckBox)FindName(nameof(PerformanceOverlayNpuUtilizationCheck))!;
    private ComboBox PerformanceOverlayNpuUtilizationFormatCombo => (ComboBox)FindName(nameof(PerformanceOverlayNpuUtilizationFormatCombo))!;
    private CheckBox PerformanceOverlayNpuDedicatedMemoryCheck => (CheckBox)FindName(nameof(PerformanceOverlayNpuDedicatedMemoryCheck))!;
    private ComboBox PerformanceOverlayNpuDedicatedMemoryUnitCombo => (ComboBox)FindName(nameof(PerformanceOverlayNpuDedicatedMemoryUnitCombo))!;
    private CheckBox PerformanceOverlayNpuSharedMemoryCheck => (CheckBox)FindName(nameof(PerformanceOverlayNpuSharedMemoryCheck))!;
    private ComboBox PerformanceOverlayNpuSharedMemoryUnitCombo => (ComboBox)FindName(nameof(PerformanceOverlayNpuSharedMemoryUnitCombo))!;
    private CheckBox PerformanceOverlayDiskCheck => (CheckBox)FindName(nameof(PerformanceOverlayDiskCheck))!;
    private CheckBox PerformanceOverlayNetworkCheck => (CheckBox)FindName(nameof(PerformanceOverlayNetworkCheck))!;
    private ComboBox PerformanceOverlayScopeCombo => (ComboBox)FindName(nameof(PerformanceOverlayScopeCombo))!;
    private ComboBox PerformanceOverlayInstanceCombo => (ComboBox)FindName(nameof(PerformanceOverlayInstanceCombo))!;
    private Button PerformanceOverlayRefreshGamesButton => (Button)FindName(nameof(PerformanceOverlayRefreshGamesButton))!;
    private Border PerformanceOverlayLayoutPanel => (Border)FindName(nameof(PerformanceOverlayLayoutPanel))!;
    private ComboBox PerformanceOverlayLayoutModeCombo => (ComboBox)FindName(nameof(PerformanceOverlayLayoutModeCombo))!;
    private ComboBox PerformanceOverlayLineBreakCombo => (ComboBox)FindName(nameof(PerformanceOverlayLineBreakCombo))!;
    private CheckBox PerformanceOverlayAutoWrapCheck => (CheckBox)FindName(nameof(PerformanceOverlayAutoWrapCheck))!;
    private StackPanel PerformanceTemplateEditorPanel => (StackPanel)FindName(nameof(PerformanceTemplateEditorPanel))!;
    private TextBox PerformanceOverlayTemplateBox => (TextBox)FindName(nameof(PerformanceOverlayTemplateBox))!;
    private ComboBox PerformanceTemplateFieldCombo => (ComboBox)FindName(nameof(PerformanceTemplateFieldCombo))!;
    private TextBlock PerformanceTemplateWarningText => (TextBlock)FindName(nameof(PerformanceTemplateWarningText))!;
    private Border PerformanceTemplatePreviewFrame => (Border)FindName(nameof(PerformanceTemplatePreviewFrame))!;
    private ScrollViewer PerformanceTemplatePreviewScroll => (ScrollViewer)FindName(nameof(PerformanceTemplatePreviewScroll))!;
    private TextBlock PerformanceTemplatePreviewText => (TextBlock)FindName(nameof(PerformanceTemplatePreviewText))!;
    private TextBlock PerformanceTemplateSampleText => (TextBlock)FindName(nameof(PerformanceTemplateSampleText))!;
    private ComboBox PerformanceOverlayStyleCombo => (ComboBox)FindName(nameof(PerformanceOverlayStyleCombo))!;
    private ComboBox PerformanceOverlayColorCombo => (ComboBox)FindName(nameof(PerformanceOverlayColorCombo))!;
    private ComboBox PerformanceOverlayWidthCombo => (ComboBox)FindName(nameof(PerformanceOverlayWidthCombo))!;
    private ComboBox PerformanceOverlaySortCombo => (ComboBox)FindName(nameof(PerformanceOverlaySortCombo))!;
    private ComboBox PerformanceOverlayRefreshCombo => (ComboBox)FindName(nameof(PerformanceOverlayRefreshCombo))!;
    private ComboBox PerformanceOverlayMemoryUnitCombo => (ComboBox)FindName(nameof(PerformanceOverlayMemoryUnitCombo))!;
    private Slider PerformanceOverlayFontSlider => (Slider)FindName(nameof(PerformanceOverlayFontSlider))!;
    private Slider PerformanceOverlayOpacitySlider => (Slider)FindName(nameof(PerformanceOverlayOpacitySlider))!;
    private CheckBox PerformanceOverlayTopmostCheck => (CheckBox)FindName(nameof(PerformanceOverlayTopmostCheck))!;
    private CheckBox PerformanceOverlayLockCheck => (CheckBox)FindName(nameof(PerformanceOverlayLockCheck))!;
}
