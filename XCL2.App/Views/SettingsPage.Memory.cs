using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private bool _memorySettingsInitialized;
    private bool _memoryPreviewLifecycleInitialized;
    private readonly Dictionary<string, Task<int?>> _memoryJavaBitnessTasks = new(StringComparer.OrdinalIgnoreCase);

    private void InitializeMemorySettings(AppConfig cfg)
    {
        _memorySettingsInitialized = false;
        DynamicMemoryCheck.IsChecked = cfg.EnableMemoryOptimization;
        SelectComboByTag(MemoryAllocationModeCombo, cfg.MemoryAllocationMode.ToString());
        DynamicMinMbBox.Text = cfg.DynamicMemoryMinimumMb.ToString();
        DynamicMaxMbBox.Text = cfg.DynamicMemoryMaximumMb.ToString();
        DynamicMinPercentBox.Text = cfg.DynamicMemoryMinimumPercent.ToString(CultureInfo.CurrentCulture);
        DynamicMaxPercentBox.Text = cfg.DynamicMemoryMaximumPercent.ToString(CultureInfo.CurrentCulture);
        FixedMemoryMbBox.Text = cfg.FixedMemoryAllocationMb?.ToString() ?? "";
        SelectComboByTag(MemoryDisplayBasisCombo, cfg.MemoryDisplayBasis.ToString());
        MemoryBudgetHintText.Text = Loc.T("Str_Memory_RuntimeBudgetHint",
            "每次启动根据当前可用内存收紧分配，并为系统及 JVM 非堆内存预留空间。32 位 Java 自动分配最高 1520 MB；固定目标同样受这些限制。百分比目标以总物理内存为基数。");
        DefaultJavaCombo.SelectionChanged -= MemoryOptions_Changed;
        DefaultJavaCombo.SelectionChanged += MemoryOptions_Changed;
        if (!_memoryPreviewLifecycleInitialized)
        {
            _memoryPreviewLifecycleInitialized = true;
            Loaded += (_, _) => RefreshMemorySettingsPreview();
        }
        _memorySettingsInitialized = true;
        RefreshMemorySettingsPreview();
    }

    private MemoryAllocationPolicy.Options ReadMemoryOptions()
    {
        var cfg = _owner.ConfigService.Config;
        var mode = Enum.TryParse<MemoryAllocationMode>(TagOf(MemoryAllocationModeCombo), out var selected)
            ? selected : cfg.MemoryAllocationMode;
        int ReadMb(TextBox input, int fallback) => InputExperiencePolicy.TryParseMemoryMb(input.Text, MemoryUnitsEnabled, out var value) ? value : fallback;
        double ReadPercent(TextBox input, double fallback)
            => InputExperiencePolicy.TryParseMemoryPercent(input.Text, out var value) ? value : fallback;
        var fixedText = FixedMemoryMbBox.Text?.Trim();
        var fixedMb = string.IsNullOrEmpty(fixedText) ? null :
            InputExperiencePolicy.TryParseMemoryMb(fixedText, MemoryUnitsEnabled, out var value) ? (int?)value : cfg.FixedMemoryAllocationMb;
        return MemoryAllocationPolicy.Normalize(new MemoryAllocationPolicy.Options(mode,
            ReadMb(DynamicMinMbBox, cfg.DynamicMemoryMinimumMb),
            ReadMb(DynamicMaxMbBox, cfg.DynamicMemoryMaximumMb),
            ReadPercent(DynamicMinPercentBox, cfg.DynamicMemoryMinimumPercent),
            ReadPercent(DynamicMaxPercentBox, cfg.DynamicMemoryMaximumPercent), fixedMb));
    }

    private bool MemoryUnitsEnabled => _experienceEditors.FirstOrDefault(editor => editor.Property.Name == nameof(AppConfig.Ux50InputMemoryUnits))?.Control is CheckBox check
        ? check.IsChecked == true : _owner.ConfigService.Config.Ux50InputMemoryUnits;

    private bool ValidateMemoryInputs()
    {
        var inputs = new[] { MinMemBox, MaxMemBox, DynamicMinMbBox, DynamicMaxMbBox, DynamicMinPercentBox, DynamicMaxPercentBox, FixedMemoryMbBox };
        var errors = SettingsInputValidation.ValidateMemory(DynamicMemoryCheck.IsChecked == true,
            TagOf(MemoryAllocationModeCombo) == nameof(MemoryAllocationMode.TotalPercentage), MemoryUnitsEnabled,
            MinMemBox.Text, MaxMemBox.Text, DynamicMinMbBox.Text, DynamicMaxMbBox.Text,
            DynamicMinPercentBox.Text, DynamicMaxPercentBox.Text, FixedMemoryMbBox.Text);
        foreach (var input in inputs) SetSettingError(input, errors.TryGetValue(input.Name, out var error) ? error : null);
        return errors.Count == 0;
    }

    private string MemoryConversionSummary()
    {
        if (!MemoryUnitsEnabled) return "";
        var boxes = DynamicMemoryCheck.IsChecked == true ? new[] { DynamicMinMbBox, DynamicMaxMbBox, FixedMemoryMbBox } : new[] { MinMemBox, MaxMemBox };
        var lines = boxes.Where(box => !string.IsNullOrWhiteSpace(box.Text)).Select(box => InputExperiencePolicy.TryParseMemoryMb(box.Text, true, out var mb) ? $"{box.Text} → {mb:N0} MB" : $"{box.Text}：格式待修正");
        return XCL2.App.Services.Loc.F("Str_Legacy_07bb40b60bc19fab", "\n输入换算：{0}", (string.Join("；", lines)));
    }

    private MemoryDisplayBasis ReadMemoryDisplayBasis()
        => Enum.TryParse<MemoryDisplayBasis>(TagOf(MemoryDisplayBasisCombo), out var basis)
            ? basis : MemoryDisplayBasis.Total;

    private void SaveMemorySettings(AppConfig cfg)
    {
        cfg.EnableMemoryOptimization = DynamicMemoryCheck.IsChecked == true;
        cfg.MemoryDisplayBasis = ReadMemoryDisplayBasis();
        if (!cfg.EnableMemoryOptimization) return;
        if (Enum.TryParse<MemoryAllocationMode>(TagOf(MemoryAllocationModeCombo), out var mode)) cfg.MemoryAllocationMode = mode;
        cfg.FixedMemoryAllocationMb = string.IsNullOrWhiteSpace(FixedMemoryMbBox.Text) ? null
            : InputExperiencePolicy.TryParseMemoryMb(FixedMemoryMbBox.Text, MemoryUnitsEnabled, out var fixedMb) ? fixedMb : cfg.FixedMemoryAllocationMb;
        if (cfg.FixedMemoryAllocationMb.HasValue) return;
        if (cfg.MemoryAllocationMode == MemoryAllocationMode.TotalPercentage)
        {
            InputExperiencePolicy.TryParseMemoryPercent(DynamicMinPercentBox.Text, out var min);
            InputExperiencePolicy.TryParseMemoryPercent(DynamicMaxPercentBox.Text, out var max);
            cfg.DynamicMemoryMinimumPercent = min;
            cfg.DynamicMemoryMaximumPercent = max;
        }
        else
        {
            InputExperiencePolicy.TryParseMemoryMb(DynamicMinMbBox.Text, MemoryUnitsEnabled, out var min);
            InputExperiencePolicy.TryParseMemoryMb(DynamicMaxMbBox.Text, MemoryUnitsEnabled, out var max);
            cfg.DynamicMemoryMinimumMb = min;
            cfg.DynamicMemoryMaximumMb = max;
        }
        // Keep the draft text and its units intact; inactive fields are neither validated nor rewritten.
    }

    private void MemoryOptions_Changed(object sender, RoutedEventArgs e)
    {
        if (!_memorySettingsInitialized) return;
        RefreshMemorySettingsPreview();
    }

    private void RefreshMemoryPreview_Click(object sender, RoutedEventArgs e)
    {
        if ((DefaultJavaCombo.SelectedItem as JavaListItem)?.Entry?.JavawPath is string path)
            _memoryJavaBitnessTasks.Remove(path);
        RefreshMemorySettingsPreview();
    }

    private int? MemoryPreviewJavaBitness()
    {
        var path = (DefaultJavaCombo.SelectedItem as JavaListItem)?.Entry?.JavawPath;
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (!_memoryJavaBitnessTasks.TryGetValue(path, out var probe))
        {
            // A Java entry can point to a slow disk or a disconnected network folder.
            // Read its executable once in the background, never on each input event.
            probe = Task.Run(() => JavaService.TryGetJavaBitness(path));
            _memoryJavaBitnessTasks[path] = probe;
            _ = RefreshMemoryAfterJavaProbeAsync(path, probe);
        }
        return probe.IsCompletedSuccessfully ? probe.Result : null;
    }

    private async Task RefreshMemoryAfterJavaProbeAsync(string path, Task<int?> probe)
    {
        try { await probe.ConfigureAwait(false); }
        catch (Exception) { return; }
        if (Dispatcher.HasShutdownStarted) return;
        try
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (!IsLoaded || !_memoryJavaBitnessTasks.TryGetValue(path, out var current) || !ReferenceEquals(current, probe)) return;
                if (string.Equals((DefaultJavaCombo.SelectedItem as JavaListItem)?.Entry?.JavawPath, path, StringComparison.OrdinalIgnoreCase))
                    RefreshMemorySettingsPreview();
            }, System.Windows.Threading.DispatcherPriority.Background);
        }
        catch (TaskCanceledException) { }
        catch (InvalidOperationException) when (Dispatcher.HasShutdownStarted) { }
    }

    private void RefreshMemorySettingsPreview()
    {
        if (!_memorySettingsInitialized) return;
        var enabled = DynamicMemoryCheck.IsChecked == true;
        DynamicMemoryPanel.IsEnabled = enabled;
        ManualMemoryPanel.IsEnabled = !enabled;
        var options = ReadMemoryOptions();
        MemoryRangePanel.Visibility = options.Mode == MemoryAllocationMode.FixedRange ? Visibility.Visible : Visibility.Collapsed;
        MemoryPercentPanel.Visibility = options.Mode == MemoryAllocationMode.TotalPercentage ? Visibility.Visible : Visibility.Collapsed;
        var invalid = SettingsInputValidation.ValidateMemory(enabled, options.Mode == MemoryAllocationMode.TotalPercentage, MemoryUnitsEnabled,
            MinMemBox.Text, MaxMemBox.Text, DynamicMinMbBox.Text, DynamicMaxMbBox.Text,
            DynamicMinPercentBox.Text, DynamicMaxPercentBox.Text, FixedMemoryMbBox.Text);
        if (invalid.Count > 0)
        {
            MemoryAllocationPreviewText.Text = XCL2.App.Services.Loc.T("Str_Legacy_800e272728966987", "当前内存输入有误，尚未保存，也未自动修正。请按输入框下方的提示修改后查看预览。");
            return;
        }
        var memory = MemoryOptimizerService.ReadPhysicalMemory();
        if (memory == null)
        {
            MemoryAllocationPreviewText.Text = XCL2.App.Services.Loc.F("Str_Legacy_968515c9189cc02e", "暂时无法读取物理内存；启动时采样失败会保留手动内存设置。{0}", (MemoryConversionSummary()));
            return;
        }
        var javaBits = MemoryPreviewJavaBitness();
        if (enabled)
        {
            var recommendation = MemoryOptimizerService.Calculate(options, memory, ReadMemoryDisplayBasis());
            var allocation = MemoryOptimizerService.ConstrainForJava(_owner.ConfigService.Config,
                new MemoryOptimizerService.LaunchMemory(recommendation.RecommendedMinMemoryMb,
                    recommendation.RecommendedMaxMemoryMb, true, recommendation.Explanation), javaBits);
            MemoryAllocationPreviewText.Text = allocation.Explanation;
        }
        else
        {
            MemoryAllocationPreviewText.Text = $"系统总内存 {memory.TotalMb}MB，当前可用 {memory.AvailableMb}MB。动态分配已关闭，使用手动内存；实例单独设置优先。";
            if (javaBits == 32)
                MemoryAllocationPreviewText.Text += $" 当前选择 32 位 Java，手动内存及自定义堆参数不得超过 {MemoryAllocationPolicy.Maximum32BitHeapMb}MB。";
        }
        if (javaBits == null)
            MemoryAllocationPreviewText.Text += " 实际启动会按自动匹配的 Java 位数再次限制内存；32 位最高 1520MB。";
        MemoryAllocationPreviewText.Text += MemoryConversionSummary();
    }
}
