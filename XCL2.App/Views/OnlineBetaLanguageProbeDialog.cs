using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>A cancellable three-second translation probe; no settings change until it succeeds.</summary>
internal sealed class OnlineBetaLanguageProbeDialog : OverlayDialogControl, IOverlayDialogDismissGuard
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, Height = 7, Margin = new Thickness(0, 16, 0, 16) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _cancel;
    private bool _started;
    private bool _finished;

    internal OnlineBetaLanguageProbeDialog(LocalizationService.LanguageOption language)
    {
        Width = 500;
        var content = new StackPanel { Margin = new Thickness(24) };
        content.Children.Add(new TextBlock
        {
            Text = LocalizationService.GetString("Str_Lang_BetaProbeTitle"),
            FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap
        });
        _status.Text = string.Format(LocalizationService.GetString("Str_Lang_BetaProbeWaiting"), language.NativeName);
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
        Content = content;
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
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var minimumDisplay = Task.Delay(TimeSpan.FromSeconds(3), _lifetime.Token);
            bool success = false;
            try
            {
                success = await Task.Run(() => OnlineBetaUiTranslation.ProbeAsync(target, timeout.Token), timeout.Token)
                    .WaitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!_lifetime.IsCancellationRequested) { }
            await minimumDisplay;
            _lifetime.Token.ThrowIfCancellationRequested();
            if (!OverlayDialogService.IsOpen(this)) return;
            if (success) CloseWith(true);
            else
            {
                _progress.Visibility = Visibility.Collapsed;
                _status.Text = LocalizationService.GetString("Str_Lang_BetaProbeFailed");
                _cancel.Content = LocalizationService.GetString("Str_Lang_BetaProbeBack");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ErrorPresenter.LogFallback("Test experimental interface language", ex);
            if (OverlayDialogService.IsOpen(this))
            {
                _progress.Visibility = Visibility.Collapsed;
                _status.Text = LocalizationService.GetString("Str_Lang_BetaProbeFailed");
                _cancel.Content = LocalizationService.GetString("Str_Lang_BetaProbeBack");
            }
        }
        finally { _finished = true; _lifetime.Dispose(); }
    }

    public void RequestDismiss()
    {
        if (!_finished) _lifetime.Cancel();
        CloseWith(false);
    }
}
