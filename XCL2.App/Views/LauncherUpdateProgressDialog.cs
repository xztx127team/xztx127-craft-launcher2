using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>Cancellation stays available until handoff; dismissal never leaves an invisible updater running.</summary>
internal sealed class LauncherUpdateProgressDialog : OverlayDialogControl, IOverlayDialogDismissGuard, IOverlayHostCloseGuard
{
    private readonly Action _cancel;
    private readonly ProgressBar _bar = new() { IsIndeterminate = true, Height = 8, Margin = new Thickness(0, 16, 0, 12) };
    private readonly TextBlock _detail = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _cancelButton;
    private bool _finished;
    public bool IsHostCloseBlocked => !_finished;
    public IProgress<ProgressInfo> Progress { get; }

    internal LauncherUpdateProgressDialog(string title, Action cancel)
    {
        _cancel = cancel;
        Width = 500;
        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 19, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(_bar);
        panel.Children.Add(_detail);
        _cancelButton = new Button { Content = Loc.T("Str_Update_Cancel", "取消更新"), Padding = new Thickness(16, 7, 16, 7),
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        _cancelButton.Click += (_, _) => RequestDismiss();
        panel.Children.Add(_cancelButton);
        Content = panel;
        Progress = new Progress<ProgressInfo>(info =>
        {
            if (_finished || !_cancelButton.IsEnabled) return;
            _bar.IsIndeterminate = info.Total <= 0;
            _bar.Value = info.Total > 0 ? Math.Clamp((double)info.Done / info.Total * 100, 0, 100) : 0;
            _detail.Text = info.Stage + "\n" + info.CurrentFile;
        });
    }

    internal void SetStage(string message)
    {
        if (_finished) return;
        _bar.IsIndeterminate = true;
        _detail.Text = message;
    }

    public void RequestDismiss()
    {
        if (_finished || !_cancelButton.IsEnabled) return;
        _cancelButton.IsEnabled = false;
        _detail.Text = Loc.T("Str_Update_Canceling", "正在取消并清理临时更新文件…");
        _cancel();
    }

    internal void Finish()
    {
        _finished = true;
        Close();
    }
}
