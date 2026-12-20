using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>Count three visible seconds in the launcher before starting the guest session.</summary>
internal sealed class GuestRestartDialog : OverlayDialogControl, IRequiredOverlayDialog, IOverlayHostCloseGuard
{
    public bool IsHostCloseBlocked => true;

    public GuestRestartDialog()
    {
        MaxWidth = 420;
        var panel = new StackPanel { Margin = new Thickness(24), VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new TextBlock
        {
            Text = Loc.T("Str_Home_Toggle_GuestMode", "访客模式"),
            FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap
        });
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
        panel.Children.Add(message);
        Content = panel;
        void DisplaySeconds(int seconds) => message.Text = Loc.F("Str_Guest_RestartCountdown",
            "启动器将在 {0} 秒后重启，使用临时访客账户。", seconds);
        DisplaySeconds(3);

        var elapsed = new Stopwatch();
        var timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            var seconds = (int)Math.Ceiling(3 - elapsed.Elapsed.TotalSeconds);
            if (seconds > 0) DisplaySeconds(seconds);
            else
            {
                timer.Stop();
                CloseWith(true);
            }
        };
        Loaded += (_, _) => { elapsed.Start(); timer.Start(); };
        Unloaded += (_, _) => { elapsed.Stop(); timer.Stop(); };
        OverlayClosed += (_, _) => timer.Stop();
    }
}
