using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>Always hosted by the launcher overlay, including when native approval dialogs are enabled.</summary>
internal sealed class LanguageRestartDialog : OverlayDialogControl
{
    public LanguageRestartDialog(string languageName)
    {
        Width = 480;
        if (Application.Current.MainWindow is Window owner)
            OverlayViewportSizing.Observe(this, owner, size => { Width = Math.Min(480, size.Width); MaxHeight = size.Height; });
        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock
        {
            Text = LocalizationService.GetString("Str_Lang_RestartTitle"),
            FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(new TextBlock
        {
            Text = string.Format(CultureInfo.CurrentUICulture,
                LocalizationService.GetString("Str_Lang_RestartMessage"), languageName),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 20)
        });
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var later = new Button
        {
            Content = LocalizationService.GetString("Str_Lang_RestartLater"),
            Padding = new Thickness(16, 8, 16, 8), IsCancel = true,
            Style = (Style)FindResource("SecondaryButton")
        };
        later.Click += (_, _) => CloseWith(false);
        var restart = new Button
        {
            Content = LocalizationService.GetString("Str_Lang_RestartNow"),
            Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(12, 0, 0, 0), IsDefault = true,
            Style = (Style)FindResource("PrimaryButton")
        };
        restart.Click += (_, _) => CloseWith(true);
        actions.Children.Add(later);
        actions.Children.Add(restart);
        panel.Children.Add(actions);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }
}
