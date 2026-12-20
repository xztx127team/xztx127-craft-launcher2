using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private enum HelpStage { Closed, Welcome, Entry, Picker, Loading, Tour }

    private HelpStage _helpStage;
    private bool _firstHelpPending;
    private DispatcherTimer? _helpIdleTimer;
    private long _lastHelpInput;
    private TaskCompletionSource? _firstHelpSession;
    private Task _currentPageLoad = Task.CompletedTask;
    private OverlayDialogControl? _guideDialog;
    private Task _guideDialogClosed = Task.CompletedTask;
    private int _helpRevision;
    private HelpTopic[] _helpQueue = [];
    private HelpTip[] _pageTips = [];
    private int _topicIndex, _tipIndex;

    private void InitializeLauncherHelp()
    {
        var cfg = ConfigService.Config;
        _firstHelpPending = !cfg.FirstRunWizardCompleted && !cfg.LauncherHelpFirstSessionStarted;
        if (_firstHelpPending)
        {
            cfg.LauncherHelpFirstSessionStarted = true;
            try { ConfigService.Save(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ErrorPresenter.LogFallback("无法保存首次帮助状态", ex);
            }
        }
        Guide.PreviewDragOver += (_, e) => { e.Effects = DragDropEffects.None; e.Handled = true; };
        Guide.PreviewDrop += (_, e) => e.Handled = true;
        Guide.Advance += AdvanceLauncherHelp;
        Guide.Back += BackLauncherHelp;
        Guide.Dismissed += CloseLauncherHelp;
        PreviewKeyDown += HelpKeyDown;
        PreviewGotKeyboardFocus += (_, e) =>
        {
            if (Guide.IsVisible && e.NewFocus != null && (e.NewFocus is not UIElement next || !Guide.IsAncestorOf(next)))
                e.Handled = true;
        };
        Closed += (_, _) => CloseLauncherHelp();
    }

    private void ArmHelpIdleTimer()
    {
        if (!_firstHelpPending || _isWindowClosed || _helpIdleTimer != null) return;
        _lastHelpInput = Stopwatch.GetTimestamp();
        _helpIdleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _helpIdleTimer.Tick += HelpIdleTick;
        InputManager.Current.PreProcessInput += RecordHelpInput;
        Activated += ResetHelpIdle;
        _helpIdleTimer.Start();
    }

    private void ResetHelpIdle(object? sender, EventArgs e) => _lastHelpInput = Stopwatch.GetTimestamp();

    private void RecordHelpInput(object sender, PreProcessInputEventArgs e)
    {
        if (!IsActive) return;
        var input = e.StagingItem.Input;
        if (input is KeyboardEventArgs or MouseButtonEventArgs or MouseWheelEventArgs or TouchEventArgs ||
            input.RoutedEvent == Mouse.PreviewMouseMoveEvent || input.RoutedEvent == Stylus.PreviewStylusMoveEvent)
            _lastHelpInput = Stopwatch.GetTimestamp();
    }

    private void HelpIdleTick(object? sender, EventArgs e)
    {
        if (_helpIdleTimer == null) return;
        if (!IsActive || OverlayRoot.IsVisible || !_firstHelpPending || !IsVisible)
            _lastHelpInput = Stopwatch.GetTimestamp();
        var remaining = TimeSpan.FromSeconds(5) - Stopwatch.GetElapsedTime(_lastHelpInput);
        if (remaining > TimeSpan.Zero) _helpIdleTimer.Interval = remaining;
        else _ = OfferFirstSessionHelpAsync();
    }

    private void StopHelpTimer()
    {
        if (_helpIdleTimer == null) return;
        _helpIdleTimer.Stop();
        _helpIdleTimer.Tick -= HelpIdleTick;
        _helpIdleTimer = null;
        InputManager.Current.PreProcessInput -= RecordHelpInput;
        Activated -= ResetHelpIdle;
    }

    private Task OfferFirstSessionHelpAsync()
    {
        if (!_firstHelpPending || _isWindowClosed) return Task.CompletedTask;
        _firstHelpPending = false;
        StopHelpTimer();
        _firstHelpSession = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _helpStage = HelpStage.Welcome;
        Guide.Present(HelpText("FirstUse"), HelpText("Welcome"), HelpText("WelcomeText"),
            HelpText("NewUser"), HelpText("Skip"));
        return _firstHelpSession.Task;
    }

    private async void LauncherHelp_Click(object sender, RoutedEventArgs e)
    {
        if (_helpStage != HelpStage.Closed || _isWindowClosed) return;
        var revision = ++_helpRevision;
        await _guideDialogClosed;
        if (_isWindowClosed || revision != _helpRevision || OverlayRoot.IsVisible || _helpStage != HelpStage.Closed) return;
        _firstHelpPending = false;
        StopHelpTimer();
        try { ShowHelpPicker(); }
        catch (Exception ex)
        {
            CloseLauncherHelp();
            ErrorPresenter.LogFallback("打开帮助窗口失败", ex);
        }
    }

    private void HelpKeyDown(object sender, KeyEventArgs e)
    {
        if (!Guide.IsVisible) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseLauncherHelp();
        }
        else if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 || ((int)e.Key >= (int)Key.F1 && (int)e.Key <= (int)Key.F12))
            e.Handled = true;
        else if (!Guide.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            Guide.Dismiss.Focus();
        }
    }

    private void AdvanceLauncherHelp()
    {
        switch (_helpStage)
        {
            case HelpStage.Welcome:
                if (!LauncherHelpButton.IsVisible)
                {
                    ShowHelpPicker();
                    break;
                }
                _helpStage = HelpStage.Entry;
                Guide.Present(HelpText("HelpEntry"), HelpText("EntryTitle"), HelpText("EntryText"),
                    HelpText("GotIt"), target: LauncherHelpButton, clickSpot: true);
                break;
            case HelpStage.Entry:
                ShowHelpPicker();
                break;
            case HelpStage.Picker:
                _helpQueue = Guide.Choices.Children.OfType<CheckBox>().Where(box => box.IsChecked == true)
                    .Select(box => (HelpTopic)box.Tag).OrderByDescending(topic => topic.PageType == MainContent.Content?.GetType()).ToArray();
                if (_helpQueue.Length == 0) return;
                _topicIndex = 0;
                _ = OpenHelpTopicAsync();
                break;
            case HelpStage.Tour:
                if (++_tipIndex < _pageTips.Length) PresentHelpTip();
                else if (++_topicIndex < _helpQueue.Length) _ = OpenHelpTopicAsync();
                else CloseLauncherHelp();
                break;
        }
    }

    private void BackLauncherHelp()
    {
        if (_helpStage == HelpStage.Tour && _tipIndex > 0)
        {
            _tipIndex--;
            PresentHelpTip();
        }
        else if (_helpStage == HelpStage.Tour) ShowHelpPicker();
        else CloseLauncherHelp();
    }

    private void ShowHelpPicker(string? notice = null)
    {
        _helpRevision++;
        ReleaseGuideDialog();
        _helpStage = HelpStage.Picker;
        _pageTips = [];
        _helpQueue = [];
        Guide.Present(HelpText("Entry"), HelpText("PickPages"), notice ?? HelpText("PickText"), HelpText("Start"), HelpText("Close"));
        foreach (var topic in AvailableHelpTopics().Where(topic => topic.IsAvailable()))
        {
            var box = new CheckBox
            {
                Content = topic.Title, Tag = topic, Width = 180, MinHeight = 32,
                VerticalContentAlignment = VerticalAlignment.Center,
                IsChecked = topic.PageType == MainContent.Content?.GetType(), Margin = new Thickness(0, 4, 4, 0)
            };
            box.Checked += HelpSelectionChanged;
            box.Unchecked += HelpSelectionChanged;
            Guide.Choices.Children.Add(box);
        }
        UpdateHelpSelection();
        var boxes = Guide.Choices.Children.OfType<CheckBox>();
        (boxes.FirstOrDefault(box => box.IsChecked == true) ?? boxes.FirstOrDefault())?.Focus();
    }

    private void HelpSelectionChanged(object sender, RoutedEventArgs e) => UpdateHelpSelection();

    private void UpdateHelpSelection()
    {
        var count = Guide.Choices.Children.OfType<CheckBox>().Count(box => box.IsChecked == true);
        Guide.Primary.IsEnabled = count > 0;
        Guide.Primary.Content = count == 0 ? HelpText("Start") : Loc.F("Str_LauncherHelp_StartCount", "开始讲解（{0}）", count);
    }

    private async Task OpenHelpTopicAsync()
    {
        var revision = ++_helpRevision;
        var topic = _helpQueue[_topicIndex];
        _helpStage = HelpStage.Loading;
        _pageTips = [];
        var closing = ReleaseGuideDialog();
        Guide.Present(HelpText("Entry"), topic.Title, HelpText("Loading"), HelpText("Wait"));
        Guide.Primary.IsEnabled = false;
        Guide.Dismiss.Focus();
        try
        {
            await closing;
            if (revision != _helpRevision) return;
            // Gates can change after the picker opens. Never use help to bypass a hidden entry.
            if (!topic.IsAvailable())
            {
                ShowHelpPicker(Loc.F("Str_LauncherHelp_Unavailable", "“{0}”当前不可直接进入，请选择其他页面。", topic.Title));
                return;
            }
            // Use the regular navigation commands, including agreement and unsaved-edit dialogs.
            Guide.Visibility = Visibility.Collapsed;
            if (topic.PageType != MainContent.Content?.GetType())
            {
                using var visibleDialogs = OverlayDialogService.RequireVisibleDialogs();
                topic.Open();
            }
            if (revision != _helpRevision) return;
            Guide.Visibility = Visibility.Visible;
            Guide.Dismiss.Focus();
            await _currentPageLoad;
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            if (revision != _helpRevision) return;
            var page = _guideDialog as FrameworkElement ?? MainContent.Content as FrameworkElement;
            if (page == null || page.GetType() != topic.PageType || !page.IsVisible)
            {
                ShowHelpPicker(Loc.F("Str_LauncherHelp_Cancelled", "未进入“{0}”。可以重新选择要了解的页面。", topic.Title));
                return;
            }
            page.UpdateLayout();
            _pageTips = topic.Tips(page).Where(tip => tip.Target.IsVisible && tip.Target.ActualWidth > 0 && tip.Target.ActualHeight > 0).ToArray();
            if (_pageTips.Length == 0)
            {
                ShowHelpPicker(Loc.F("Str_LauncherHelp_Hidden", "当前布局隐藏了“{0}”的讲解控件，请选择其他页面。", topic.Title));
                return;
            }
            _tipIndex = 0;
            _helpStage = HelpStage.Tour;
            PresentHelpTip();
        }
        catch (Exception ex)
        {
            if (revision != _helpRevision || _isWindowClosed) return;
            ErrorPresenter.LogFallback("打开页面帮助失败", ex);
            ShowHelpPicker(Loc.F("Str_LauncherHelp_Failed", "无法打开“{0}”，请重新选择页面。", topic.Title));
        }
    }

    private void PresentHelpTip()
    {
        var tip = _pageTips[_tipIndex];
        var topic = _helpQueue[_topicIndex];
        tip.Target.BringIntoView();
        Guide.Present($"{topic.Title}   ·   {_tipIndex + 1} / {_pageTips.Length}",
            HelpText(tip.Key + "Title"), HelpText(tip.Key + "Method"), HelpText("GotIt"), _tipIndex > 0 ? HelpText("Back") : HelpText("Reselect"), tip.Target);
    }

    private void ShowHelpAwareDialog(OverlayDialogControl dialog)
    {
        if (_helpStage != HelpStage.Loading || _topicIndex < 0 || _topicIndex >= _helpQueue.Length || _helpQueue[_topicIndex].PageType != dialog.GetType())
        {
            OverlayDialogService.ShowModal(dialog);
            return;
        }
        _guideDialog = dialog;
        _guideDialogClosed = OverlayDialogService.ShowModalAsync(dialog, forceVisible: true);
        dialog.OverlayClosed += (_, _) =>
        {
            if (ReferenceEquals(_guideDialog, dialog)) CloseLauncherHelp();
        };
    }

    private Task ReleaseGuideDialog()
    {
        var dialog = _guideDialog;
        _guideDialog = null;
        dialog?.Close();
        return _guideDialogClosed;
    }

    private void CloseLauncherHelp()
    {
        StopHelpTimer();
        _helpRevision++;
        _helpStage = HelpStage.Closed;
        Guide.Reset();
        ReleaseGuideDialog();
        _pageTips = [];
        _helpQueue = [];
        _firstHelpSession?.TrySetResult();
        _firstHelpSession = null;
        if (!_isWindowClosed && !OverlayRoot.IsVisible) LauncherHelpButton.Focus();
    }
}
