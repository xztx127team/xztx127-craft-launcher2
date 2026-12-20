using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;
using static XCL2.App.Views.ManualLanguagePackConsentDialog;

namespace XCL2.App.Views;

internal enum LanguagePackDownloadResult { Installed, Cancelled, OpenedDownloadPage }

internal sealed class LanguagePackDownloadDialog : OverlayDialogControl
{
    private const string BackupUrl = "https://1846248063.share.123pan.cn/123pan/NP06Td-VyRGv";
    private enum Choice { Cancel, Retry, Cloud }
    private Choice _choice;

    private LanguagePackDownloadDialog(string languageName, string failureReason)
    {
        Width = 460;
        if (Application.Current.MainWindow is Window owner)
            OverlayViewportSizing.Observe(this, owner, size => { Width = Math.Min(460, size.Width); MaxHeight = size.Height; });
        var panel = new StackPanel { Margin = new Thickness(20) };
        var heading = Text("NetworkFailureTitle");
        panel.Children.Add(new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold,
            FontSize = 18, TextWrapping = TextWrapping.Wrap });
        var hint = Text("CloudFallbackHint");
        var message = new TextBlock { Text = languageName + Environment.NewLine + hint, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 8) };
        panel.Children.Add(message);
        if (!string.IsNullOrWhiteSpace(failureReason))
            panel.Children.Add(new TextBlock { Text = failureReason, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        Button AddButton(string label)
        {
            var button = new Button { Content = label, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(3) };
            actions.Children.Add(button);
            return button;
        }
        var cancel = AddButton(TrustedLabel("取消", "取消", "Cancel"));
        cancel.IsCancel = true;
        cancel.Click += (_, _) => CloseWith(false);
        var retry = AddButton(TrustedLabel("重新下载", "重新下載", "Retry download"));
        retry.IsDefault = true;
        retry.Click += (_, _) => { _choice = Choice.Retry; CloseWith(true); };
        retry.SetResourceReference(StyleProperty, "PrimaryButton");
        var download = AddButton(Text("Open123pan"));
        download.ToolTip = BackupUrl;
        download.Click += (_, _) =>
        {
            try
            {
                using var browser = Process.Start(new ProcessStartInfo(BackupUrl) { UseShellExecute = true });
                _choice = Choice.Cloud;
                CloseWith(true);
            }
            catch (Exception ex)
            {
                ErrorPresenter.LogFallback("Open language pack download page", ex);
                message.Text = Text("BrowserFailed") + Environment.NewLine + BackupUrl;
            }
        };
        panel.Children.Add(actions);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private static string Text(string key) => LocalizationService.GetString("Str_Lang_" + key);

    private static async Task<Choice> AskAsync(string languageName, string failureReason, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var dialog = new LanguagePackDownloadDialog(languageName, failureReason);
        var decision = OverlayDialogService.ShowModalAsync(dialog);
        using var registration = cancellation.Register(() => { _ = dialog.Dispatcher.InvokeAsync(dialog.Close); });
        await decision;
        cancellation.ThrowIfCancellationRequested();
        return dialog._choice;
    }

    internal static async Task<LanguagePackDownloadResult> InstallAsync(IReadOnlyList<string> codes, Func<string> failedLanguage,
        CancellationToken cancellation, Action<bool> showSource, IProgress<(string Code, bool Ready)>? progress = null)
    {
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            showSource(false);
            string failureReason;
            try
            {
                await DownloadedLanguagePacks.InstallSelectionAsync(codes, cancellation, progress);
                cancellation.ThrowIfCancellationRequested();
                return LanguagePackDownloadResult.Installed;
            }
            catch (Exception ex) when (DownloadedLanguagePacks.CanUseMirror(ex, cancellation))
            {
                ErrorPresenter.LogFallback("GitHub language download failed, switching to HTTPS mirror", ex);
                failureReason = ex is OperationCanceledException ? "GitHub timeout" : ex.Message;
            }
            var githubError = failureReason;
            showSource(true);
            try
            {
                await DownloadedLanguagePacks.InstallFromMirrorAsync(codes, cancellation, progress);
                cancellation.ThrowIfCancellationRequested();
                return LanguagePackDownloadResult.Installed;
            }
            catch (Exception ex) when (!cancellation.IsCancellationRequested &&
                DownloadedLanguagePacks.CanUseMirror(ex, cancellation))
            {
                failureReason = githubError + Environment.NewLine + "HTTPS · " + ex.Message;
                ErrorPresenter.LogFallback("Download offline language pack from mirror", ex);
            }
            var fallback = await AskAsync(failedLanguage(), failureReason, cancellation);
            if (fallback == Choice.Cloud) return LanguagePackDownloadResult.OpenedDownloadPage;
            if (fallback != Choice.Retry) return LanguagePackDownloadResult.Cancelled;
        }
    }
}
