using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>
/// Before switching to an online beta locale, obtain an explicit
/// Yes/No agreement. Yes selects the locale AND starts its automatic online translation;
/// there is no separate manual translation switch. No leaves the existing locale intact.
/// </summary>
internal sealed class OnlineBetaLanguageNoticeDialog : OverlayDialogControl
{
    public OnlineBetaLanguageNoticeDialog(string nativeName)
    {
        Width = 545;
        var content = new StackPanel { Margin = new Thickness(24) };
        content.Children.Add(new TextBlock
        {
            Text = LocalizationService.GetString("Str_Lang_BetaNoticeTitle"), FontSize = 21, FontWeight = FontWeights.SemiBold
        });
        content.Children.Add(new TextBlock
        {
            Text = string.Format(LocalizationService.GetString("Str_Lang_BetaNoticeSelected"), nativeName), FontSize = 15,
            Margin = new Thickness(0, 14, 0, 8), TextWrapping = TextWrapping.Wrap
        });
        var networkNote = new TextBlock
        {
            Text = LocalizationService.GetString("Str_Lang_BetaNoticeNetworkSummary"),
            FontSize = 14, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        };
        networkNote.SetResourceReference(TextBlock.ForegroundProperty, "WarningTextBrush");
        content.Children.Add(networkNote);
        content.Children.Add(new TextBlock
        {
            Text = LocalizationService.GetString("Str_Lang_BetaNoticeBody"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 22)
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button
        {
            Content = LocalizationService.GetString("Str_Lang_BetaNoticeCancel"), MinWidth = 80, Padding = new Thickness(16, 8, 16, 8),
            IsCancel = false, Style = (Style)FindResource("SecondaryButton")
        };
        cancel.Click += (_, _) => CloseWith(false);
        var accept = new Button
        {
            Content = LocalizationService.GetString("Str_Lang_BetaNoticeConfirm"), MinWidth = 160, Padding = new Thickness(16, 8, 16, 8),
            // Enter in the language picker must never approve the agreement.
            IsDefault = false, Margin = new Thickness(12, 0, 0, 0),
            Style = (Style)FindResource("PrimaryButton")
        };
        accept.Click += (_, _) => CloseWith(true);
        buttons.Children.Add(cancel);
        buttons.Children.Add(accept);
        content.Children.Add(buttons);
        Content = new ScrollViewer
        {
            MaxHeight = 520,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = content
        };
    }
}
