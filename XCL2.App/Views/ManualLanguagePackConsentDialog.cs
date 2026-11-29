using System.IO;
using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal sealed class ManualLanguagePackConsentDialog : OverlayDialogControl
{
    internal static string TrustedLabel(string simplified, string traditionalChinese, string english)
    {
        // The current display language may itself come from a third-party pack.
        // Keep the message and both decisions independent of its dictionary.
        var locale = LocalizationService.CurrentLanguageCode;
        var traditional = locale is "zh-Hant" or "yue-Hant";
        return traditional ? traditionalChinese : locale.StartsWith("zh-", StringComparison.OrdinalIgnoreCase) ? simplified : english;
    }

    internal static string RiskWarning => TrustedLabel(
        "本功能仅建议在无法正常访问 GitHub 时使用。备用来源的语言文件可能翻译不完整、更新不频繁，也可能包含不当内容或诈骗信息。建议尽量少用。",
        "本功能僅建議在無法正常存取 GitHub 時使用。備用來源的語言檔案可能翻譯不完整、更新不頻繁，也可能包含不當內容或詐騙資訊。建議盡量少用。",
        "Use this option only when you cannot access GitHub normally. Language files from other sources may have incomplete translations, receive infrequent updates, or contain inappropriate content or scams. Use this option sparingly.");

    private ManualLanguagePackConsentDialog()
    {
        Width = 440;
        if (Application.Current.MainWindow is Window owner)
            OverlayViewportSizing.Observe(this, owner, size => { Width = Math.Min(440, size.Width); MaxHeight = size.Height; });
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock
        {
            Text = TrustedLabel("使用手动下载的语言文件？", "使用手動下載的語言檔案？", "Use manually downloaded language files?"),
            FontSize = 19, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(new TextBlock
        {
            Text = RiskWarning,
            Margin = new Thickness(0, 12, 0, 16), TextWrapping = TextWrapping.Wrap
        });
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = TrustedLabel("取消", "取消", "Cancel"), IsDefault = true,
            Margin = new Thickness(3), Padding = new Thickness(14, 6, 14, 6) };
        cancel.Click += (_, _) => CloseWith(false);
        var accept = new Button { Content = TrustedLabel("确认使用", "確認使用", "Confirm and use"), Margin = new Thickness(3),
            Padding = new Thickness(14, 6, 14, 6) };
        accept.Click += (_, _) => CloseWith(true);
        buttons.Children.Add(cancel);
        buttons.Children.Add(accept);
        panel.Children.Add(buttons);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    internal static async Task<bool> ConfirmAsync(ConfigService config, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        // The main config has a portable mirror. Consent belongs to the Windows user alone.
        var receipt = Path.Combine(Path.GetDirectoryName(config.ConfigPath)!, "manual-language-consent.v1");
        if (File.Exists(receipt)) return true;
        var dialog = new ManualLanguagePackConsentDialog();
        var decision = OverlayDialogService.ShowModalAsync(dialog);
        using var registration = cancellation.Register(() => { _ = dialog.Dispatcher.InvokeAsync(dialog.Close); });
        if (await decision != true) return false;
        cancellation.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(receipt)!);
        using var marker = new FileStream(receipt, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite);
        return true;
    }

    internal static async Task<HashSet<string>?> InstallAdjacentAsync(ConfigService config, IReadOnlyList<string> codes,
        CancellationToken cancellation, IProgress<(string Code, bool Ready)>? progress = null)
    {
        var sources = await DownloadedLanguagePacks.FindManualPacksAsync(codes, cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (sources.Count == 0) return new HashSet<string>(StringComparer.Ordinal);
        if (!await ConfirmAsync(config, cancellation)) return null;
        await DownloadedLanguagePacks.InstallManualPacksAsync(sources, cancellation, progress);
        return sources.Select(source => source.Code).ToHashSet(StringComparer.Ordinal);
    }
}
