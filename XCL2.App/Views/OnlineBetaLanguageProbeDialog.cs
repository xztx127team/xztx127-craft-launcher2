using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>A cancellable translation probe; no settings change until it succeeds.</summary>
internal sealed class OnlineBetaLanguageProbeDialog : OverlayDialogControl, IOverlayDialogDismissGuard
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, Height = 7, Margin = new Thickness(0, 16, 0, 16) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _cancel;
    private bool _started;
    private bool _finished;
    private readonly int _providerRevision = OnlineTranslationProviderSettings.Revision;

    internal OnlineBetaLanguageProbeDialog(LocalizationService.LanguageOption language)
    {
        Width = 500;
        if (Application.Current.MainWindow is Window owner)
            OverlayViewportSizing.Observe(this, owner, size => { Width = Math.Min(500, size.Width); MaxHeight = size.Height; });
        var content = new StackPanel { Margin = new Thickness(24) };
        content.Children.Add(new TextBlock
        {
            Text = LocalizationService.GetString("Str_Lang_BetaProbeTitle"),
            FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap
        });
        _status.Text = Loc.F("Str_Lang_AnonymousProbeWaiting", "正在为 {0} 测试实际文本翻译…", language.NativeName);
        content.Children.Add(_progress);
        content.Children.Add(_status);
        _cancel = new Button
        {
            Content = LocalizationService.GetString("Str_Lang_BetaProbeCancel"),
            HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 90,
            Margin = new Thickness(0, 20, 0, 0), Padding = new Thickness(16, 8, 16, 8),
            Style = (Style)FindResource("SecondaryButton")
        };
        _cancel.Click += (_, _) => RequestDismiss();
        content.Children.Add(_cancel);
        Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Loaded += async (_, _) =>
        {
            if (_started || _finished) return;
            _started = true;
            await RunProbeAsync(language.OnlineTranslationCode);
        };
        OverlayClosed += (_, _) =>
        {
            if (_finished) return;
            _lifetime.Cancel();
            if (!_started) { _finished = true; _lifetime.Dispose(); }
        };
    }

    private async Task RunProbeAsync(string target)
    {
        try
        {
            if (!OnlineTranslationProviderSettings.Read().Any(provider => provider.Enabled))
            {
                ShowFailure();
                return;
            }
            var success = await OnlineBetaUiTranslation.ProbeAsync(target, _lifetime.Token);
            _lifetime.Token.ThrowIfCancellationRequested();
            if (!OverlayDialogService.IsOpen(this)) return;
            if (success) CloseWith(true);
            else
            {
                ShowFailure();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ErrorPresenter.LogFallback("Test experimental interface language", ex);
            if (OverlayDialogService.IsOpen(this))
            {
                ShowFailure();
            }
        }
        finally { _finished = true; _lifetime.Dispose(); }
    }

    private void ShowFailure()
    {
        _progress.Visibility = Visibility.Collapsed;
        _status.Text = !OnlineTranslationProviderSettings.Read().Any(provider => provider.Enabled)
            ? Loc.T("Str_Lang_AnonymousNoServices", "当前未启用在线翻译服务。请点击“翻译服务”，查看适用范围和限额后启用所需服务。当前语言会保留。")
            : _providerRevision != OnlineTranslationProviderSettings.Revision
                ? Loc.T("Str_Lang_AnonymousSettingsChanged", "翻译服务设置已更改，请返回后重新选择语言。当前语言会保留。")
                : Loc.T("Str_Lang_AnonymousProbeFailed", "未取得有效译文，可能是网络不可用、服务额度用尽或不支持此语言。当前语言会保留；请返回“翻译服务”查看状态、适用范围和限额，再调整已启用的服务。");
        _cancel.Content = LocalizationService.GetString("Str_Lang_BetaProbeBack");
    }

    public void RequestDismiss()
    {
        if (!_finished) _lifetime.Cancel();
        CloseWith(false);
    }
}
