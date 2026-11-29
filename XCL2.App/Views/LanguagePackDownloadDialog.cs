using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;
using static XCL2.App.Views.ManualLanguagePackConsentDialog;

namespace XCL2.App.Views;

internal enum LanguagePackDownloadResult { Installed, Cancelled, OpenedDownloadPage }

internal sealed class LanguagePackDownloadDialog : OverlayDialogControl
{
    private const string BackupUrl = "https://1846248063.share.123pan.cn/123pan/NP06Td-VyRGv";
    private enum Choice { Cancel, Retry, Mirror, Cloud }
    private Choice _choice;

    private LanguagePackDownloadDialog(string languageName, bool mirrorFailed)
    {
        Width = 460;
        if (Application.Current.MainWindow is Window owner)
            OverlayViewportSizing.Observe(this, owner, size => { Width = Math.Min(460, size.Width); MaxHeight = size.Height; });
        var panel = new StackPanel { Margin = new Thickness(20) };
        var heading = mirrorFailed ? Text("NetworkFailureTitle")
            : TrustedLabel("无法从 GitHub 下载语言包", "無法從 GitHub 下載語言包", "Could not download the pack from GitHub");
        panel.Children.Add(new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold,
            FontSize = 18, TextWrapping = TextWrapping.Wrap });
        var hint = mirrorFailed ? Text("CloudFallbackHint") : TrustedLabel(
            "可从下面的 HTTP 镜像下载完整的 ZIP，启动器只安装所选语言。",
            "可從下列 HTTP 鏡像下載完整的 ZIP，啟動器只安裝所選語言。",
            "The HTTP mirror provides the full ZIP. The launcher will install the selected languages.");
        var message = new TextBlock { Text = languageName + Environment.NewLine + hint, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 8) };
        panel.Children.Add(message);
        if (!mirrorFailed)
        {
            panel.Children.Add(new TextBlock { Text = DownloadedLanguagePacks.MirrorUrl, TextWrapping = TextWrapping.Wrap,
                FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 0, 0, 8) });
            panel.Children.Add(new TextBlock { Text = RiskWarning, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8) });
        }

        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        Button AddButton(string label)
        {
            var button = new Button { Content = label, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(3) };
            actions.Children.Add(button);
            return button;
        }
        var cancel = AddButton(TrustedLabel("取消", "取消", "Cancel"));
        cancel.IsCancel = true;
        cancel.IsDefault = !mirrorFailed;
        cancel.Click += (_, _) => CloseWith(false);
        var retry = AddButton(mirrorFailed ? TrustedLabel("重试镜像", "重試鏡像", "Retry mirror")
            : TrustedLabel("重试 GitHub", "重試 GitHub", "Retry GitHub"));
        retry.IsDefault = mirrorFailed;
        retry.Click += (_, _) => { _choice = Choice.Retry; CloseWith(true); };
        if (mirrorFailed)
        {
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
        }
        else
        {
            var mirror = AddButton(TrustedLabel("从镜像下载", "從鏡像下載", "Download from mirror"));
            mirror.SetResourceReference(StyleProperty, "PrimaryButton");
            mirror.Click += (_, _) => { _choice = Choice.Mirror; CloseWith(true); };
        }

        panel.Children.Add(actions);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private static string Text(string key) => LocalizationService.GetString("Str_Lang_" + key);

    private static async Task<Choice> AskAsync(string languageName, bool mirrorFailed, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var dialog = new LanguagePackDownloadDialog(languageName, mirrorFailed);
        var decision = OverlayDialogService.ShowModalAsync(dialog);
        using var registration = cancellation.Register(() => { _ = dialog.Dispatcher.InvokeAsync(dialog.Close); });
        await decision;
        cancellation.ThrowIfCancellationRequested();
        return dialog._choice;
    }

    internal static async Task<LanguagePackDownloadResult> InstallAsync(IReadOnlyList<string> codes, Func<string> failedLanguage,
        CancellationToken cancellation, Action<bool> showSource, IProgress<(string Code, bool Ready)>? progress = null)
    {
        showSource(false);
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                await DownloadedLanguagePacks.InstallSelectionAsync(codes, cancellation, progress);
                cancellation.ThrowIfCancellationRequested();
                return LanguagePackDownloadResult.Installed;
            }
            catch (Exception ex) when (!cancellation.IsCancellationRequested &&
                ex is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException
                    or KeyNotFoundException or FormatException)
            {
                ErrorPresenter.LogFallback("Download offline language pack from GitHub", ex);
            }
            var choice = await AskAsync(failedLanguage(), false, cancellation);
            if (choice == Choice.Mirror) break;
            if (choice != Choice.Retry) return LanguagePackDownloadResult.Cancelled;
        }

        showSource(true);
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                await DownloadedLanguagePacks.InstallFromMirrorAsync(codes, cancellation, progress);
                cancellation.ThrowIfCancellationRequested();
                return LanguagePackDownloadResult.Installed;
            }
            catch (Exception ex) when (!cancellation.IsCancellationRequested &&
                ex is HttpRequestException or InvalidDataException)
            {
                ErrorPresenter.LogFallback("Download offline language pack from mirror", ex);
            }
            var fallback = await AskAsync(failedLanguage(), true, cancellation);
            if (fallback == Choice.Cloud) return LanguagePackDownloadResult.OpenedDownloadPage;
            if (fallback != Choice.Retry) return LanguagePackDownloadResult.Cancelled;
        }
    }
}
