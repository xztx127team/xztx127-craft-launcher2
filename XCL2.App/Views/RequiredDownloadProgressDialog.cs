using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>A visible decision/progress surface independent of notification preferences.</summary>
internal sealed class RequiredDownloadProgressDialog : OverlayDialogControl, IRequiredOverlayDialog
{
    internal RequiredDownloadProgressDialog(DownloadQueueItem item)
    {
        DataContext = item;
        Width = 520;
        if (Application.Current?.MainWindow is { } owner) OverlayViewportSizing.Observe(this, owner, viewport =>
        { Width = Math.Min(520, viewport.Width); MaxHeight = viewport.Height; });
        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = item.Name, FontSize = 19, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        status.SetBinding(TextBlock.TextProperty, new Binding(nameof(item.StatusText))); panel.Children.Add(status);
        var progress = new ProgressBar { Minimum = 0, Maximum = 100, Height = 6, Margin = new Thickness(0, 0, 0, 10) };
        progress.SetBinding(ProgressBar.ValueProperty, new Binding(nameof(item.ProgressPercent)));
        progress.SetBinding(ProgressBar.IsIndeterminateProperty, new Binding(nameof(item.IsIndeterminate))); panel.Children.Add(progress);
        foreach (var property in new[] { nameof(item.DetailText), nameof(item.StateReason) })
        {
            var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
            detail.SetBinding(TextBlock.TextProperty, new Binding(property)); panel.Children.Add(detail);
        }
        panel.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_3391dc741e70680f", "此任务正在被当前操作等待。关闭进度窗口只收起显示，任务仍在下载列表中；取消任务会停止本次等待。"), TextWrapping = TextWrapping.Wrap });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_a8a701bfbaec6876", "取消任务"), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 7, 12, 7) };
        cancel.SetBinding(IsEnabledProperty, new Binding(nameof(item.CanCancel)));
        cancel.Click += (_, _) => DownloadQueueService.Instance.Cancel(item);
        var hide = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_1476fce934f20af6", "收起进度窗口"), Padding = new Thickness(12, 7, 12, 7) };
        hide.Click += (_, _) => CloseWith(false);
        buttons.Children.Add(cancel); buttons.Children.Add(hide); panel.Children.Add(buttons);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}
