using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class BubbleVm
{
    private readonly AiReplyTimeline _timeline = new();
    public ObservableCollection<object> ReplyParts => _timeline.ReplyParts;
    private long _elapsedSeconds = -1;
    private string _quietRunHint = "";
    public string QuietRunHint => _quietRunHint;
    public Visibility QuietRunHintVisibility => IsGenerating && _quietRunHint.Length > 0
        ? Visibility.Visible : Visibility.Collapsed;
    internal void SetQuietRunHint(string? hint)
    {
        var next = hint ?? "";
        if (next == _quietRunHint) return;
        _quietRunHint = next;
        Raise(nameof(QuietRunHint));
        Raise(nameof(QuietRunHintVisibility));
    }
    public string RunStatus => IsGenerating ? Loc.F("Str_AiChat_RunningElapsed", "正在运行任务，请耐心等待，已用 {0} 秒", Math.Max(0, _elapsedSeconds)) : "";

    internal void ShowElapsed(long seconds)
    {
        if (seconds == _elapsedSeconds) return;
        _elapsedSeconds = seconds;
        Raise(nameof(RunStatus));
    }

    private void RefreshReplyParts()
    {
        if (IsAssistantMessage) _timeline.Refresh(DisplayContent, VisibleActivities, IsGenerating);
    }
}

public partial class AiAssistantPanel
{
    private readonly ScrollViewer MessagesScroll;
    private bool _followingLatest = true;
    private bool _scrollQueued;
    private readonly Dictionary<string, double> _readingOffsets = new(StringComparer.Ordinal);
    private void JumpToLatest_Click(object sender, RoutedEventArgs e) => ScrollToBottom();

    private void RememberReadingPosition()
    {
        if (_followingLatest) _readingOffsets.Remove(_session.Id);
        else _readingOffsets[_session.Id] = MessagesScroll.VerticalOffset;
    }

    private void RestoreReadingPosition()
    {
        ScrollWheelBehavior.CancelPendingScroll(MessagesScroll);
        if (!_readingOffsets.TryGetValue(_session.Id, out double offset)) { ScrollToBottom(); return; }
        _followingLatest = false;
        var target = _session;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (ReferenceEquals(target, _session) && !_followingLatest)
                MessagesScroll.ScrollToVerticalOffset(offset);
        }));
    }

    private void InitializeTranscriptScroll()
    {
        // Fast-wheel handling can mark the preview event handled before this observer runs.
        // Always observe it so a queued FollowLatest cannot pull the reader back to the end.
        MessagesScroll.AddHandler(Mouse.PreviewMouseWheelEvent, new MouseWheelEventHandler((_, args) =>
        {
            if (args.Delta > 0) _followingLatest = false;
        }), handledEventsToo: true);
        void PauseForDisclosure(object sender, RoutedEventArgs args)
        {
            if (args.OriginalSource is not Expander) return;
            _followingLatest = false;
            ScrollWheelBehavior.CancelPendingScroll(MessagesScroll);
        }
        MessagesItemsControl.AddHandler(Expander.ExpandedEvent, new RoutedEventHandler(PauseForDisclosure));
        MessagesItemsControl.AddHandler(Expander.CollapsedEvent, new RoutedEventHandler(PauseForDisclosure));
        MessagesItemsControl.RequestBringIntoView += (_, args) =>
        {
            if (args.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase text && text.IsReadOnly
                && !text.IsKeyboardFocusWithin) args.Handled = true;
        };
        MessagesScroll.ScrollChanged += (_, args) =>
        {
            if (!ReferenceEquals(args.OriginalSource, MessagesScroll)) return;
            if (args.ExtentHeightChange == 0 && args.ViewportHeightChange == 0 && args.VerticalChange != 0)
                _followingLatest = MessagesScroll.ScrollableHeight - args.VerticalOffset <= 4;
            JumpToLatestButton.Visibility = !_followingLatest && MessagesScroll.ScrollableHeight - args.VerticalOffset > 4
                ? Visibility.Visible : Visibility.Collapsed;
            if (_followingLatest && (args.ExtentHeightChange != 0 || args.ViewportHeightChange != 0))
                FollowLatest();
        };
    }

    private void FollowLatest()
    {
        if (!_followingLatest || _scrollQueued || !IsLoaded) return;
        _scrollQueued = true;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _scrollQueued = false;
            if (_followingLatest && MessagesScroll.ScrollableHeight - MessagesScroll.VerticalOffset > 1)
                MessagesScroll.ScrollToEnd();
        }));
    }

    private void ScrollToBottom()
    {
        ScrollWheelBehavior.CancelPendingScroll(MessagesScroll);
        _followingLatest = true;
        JumpToLatestButton.Visibility = Visibility.Collapsed;
        FollowLatest();
    }

    // Providers may report hundreds of cumulative snapshots per second. Keep the latest under a
    // lock, and let the UI take at most one per frame interval without queuing every token.
    private sealed class ReplyTextProgress : IProgress<string>, IDisposable
    {
        private readonly object _gate = new();
        private readonly DispatcherTimer _timer;
        private readonly Action<string> _render;
        private string? _latest;

        internal ReplyTextProgress(Dispatcher dispatcher, Action<string> render)
        {
            _render = render;
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(WindowsCompatibilityService.Current.IsEnabled ? 240 : 100), DispatcherPriority.Background,
                (_, _) => Flush(), dispatcher);
        }
        public void Report(string value) { lock (_gate) _latest = value; }
        internal void Flush()
        {
            string? value;
            lock (_gate) { value = _latest; _latest = null; }
            if (value != null) _render(value);
        }
        public void Dispose() => _timer.Stop();
    }
}
