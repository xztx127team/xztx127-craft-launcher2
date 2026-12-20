using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using XCL2.App.Views;

namespace XCL2.App.Services;

public static class ToastService
{
    private static MainWindow? _host;
    private sealed class CardState
    {
        public required ItemsControl Owner;
        public DispatcherTimer? Timer;
        public DispatcherTimer? TransitionFallback;
        public double? LifetimeSeconds;
        public bool Entering;
        public int Generation;
        public bool Dismissing;
        public Guid ReminderId;
        public bool TouchActive;
    }
    private static readonly Dictionary<Border, CardState> Cards = new();

    static ToastService()
    {
        AnimationSettingsService.Changed += () =>
        {
            if (AnimationSettingsService.IsEnabled(AnimationKind.Toast) || _host == null) return;
            void FinishTransitions()
            {
                foreach (var pair in Cards.ToArray())
                {
                    if (pair.Value.Dismissing) RemoveCard(pair.Key);
                    else CompleteEntrance(pair.Key, pair.Value);
                }
            }
            if (_host.Dispatcher.CheckAccess()) FinishTransitions();
            else if (!_host.Dispatcher.HasShutdownStarted)
                _host.Dispatcher.BeginInvoke(new Action(FinishTransitions));
        };
    }

    /// <summary>MainWindow 构造完成后注册一次，跟 OverlayDialogService.Register 同一个时机。</summary>
    public static void Register(MainWindow host)
    {
        if (ReferenceEquals(_host, host)) return;
        if (_host != null)
        {
            _host.Closed -= HostClosed;
            foreach (var card in Cards.Keys.ToArray()) RemoveCard(card);
        }
        _host = host;
        host.Closed += HostClosed;
    }

    private static void HostClosed(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, _host)) return;
        foreach (var card in Cards.Keys.ToArray()) RemoveCard(card);
        _host!.Closed -= HostClosed;
        _host = null;
    }

    private static void TrackCard(Border card, ItemsControl owner, Guid reminderId)
    {
        Cards.Add(card, new CardState { Owner = owner, ReminderId = reminderId });
        card.Unloaded += Card_Unloaded;
        card.MouseEnter += (_, _) => PauseLifetime(card);
        card.MouseLeave += (_, _) => ResumeLifetime(card);
        card.IsKeyboardFocusWithinChanged += (_, _) => ResumeLifetime(card);
        card.PreviewTouchDown += (_, _) =>
        {
            if (Cards.TryGetValue(card, out var state)) state.TouchActive = true;
            PauseLifetime(card);
        };
        card.PreviewTouchUp += (_, _) =>
        {
            if (Cards.TryGetValue(card, out var state)) state.TouchActive = false;
            ResumeLifetime(card);
        };
        card.LostTouchCapture += (_, _) =>
        {
            if (Cards.TryGetValue(card, out var state)) state.TouchActive = false;
            ResumeLifetime(card);
        };
    }

    private static void PauseLifetime(Border card)
    {
        if (!Cards.TryGetValue(card, out var state)) return;
        state.Timer?.Stop();
        state.Timer = null;
    }

    private static void ResumeLifetime(Border card)
    {
        if (!Cards.TryGetValue(card, out var state) || state.Dismissing) return;
        PauseLifetime(card);
        if (state.LifetimeSeconds is { } seconds) StartLifetime(card, seconds);
    }

    private static void Card_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is Border card) RemoveCard(card);
    }

    private static void StopAnimations(Border card, CardState state)
    {
        state.Generation++;
        state.TransitionFallback?.Stop();
        state.TransitionFallback = null;
        state.Entering = false;
        card.BeginAnimation(UIElement.OpacityProperty, null);
        card.Opacity = 1;
        if (card.RenderTransform is TranslateTransform slide)
        {
            slide.BeginAnimation(TranslateTransform.XProperty, null);
            slide.X = 0;
        }
    }

    private static void ReleaseCard(Border card)
    {
        if (!Cards.Remove(card, out var state)) return;
        state.Timer?.Stop();
        state.Timer = null;
        StopAnimations(card, state);
        card.Unloaded -= Card_Unloaded;
    }

    private static void RemoveCard(Border card)
    {
        if (!Cards.TryGetValue(card, out var state))
        {
            _host?.ToastHost.Items.Remove(card);
            _host?.ActionToastHost.Items.Remove(card);
            return;
        }
        var owner = state.Owner;
        ReleaseCard(card);
        owner.Items.Remove(card);
        ReminderCenterService.Archive(state.ReminderId);
    }

    internal static void ArchiveVisible()
    {
        foreach (var card in Cards.Keys.ToArray()) RemoveCard(card);
    }

    internal static void RemoveReminder(Guid reminderId)
    {
        foreach (var pair in Cards.Where(pair => pair.Value.ReminderId == reminderId).ToArray())
            RemoveCard(pair.Key);
    }

    private static TranslateTransform ShowCard(Border card, double direction)
    {
        var slide = new TranslateTransform();
        card.RenderTransform = slide;
        var state = Cards[card];
        StopAnimations(card, state);
        var intensity = AnimationSettingsService.Intensity(AnimationKind.Toast);
        if (intensity <= 0) return slide;

        var generation = state.Generation;
        state.Entering = true;
        card.Opacity = 1 - 0.6 * intensity;
        slide.X = direction * 8 * intensity;
        _ = ShowCardAfterRenderAsync(card, slide, direction, generation, intensity);
        return slide;
    }

    private static async Task ShowCardAfterRenderAsync(Border card, TranslateTransform slide,
        double direction, int generation, double intensity)
    {
        // 等待通知卡片的首布局，避免批量消息或冷启动时在第一帧前就耗尽动画。
        await UiRenderScheduler.AfterRenderAsync(card);
        if (!Cards.TryGetValue(card, out var state) || state.Generation != generation || state.Dismissing) return;
        if (!card.IsVisible || !AnimationSettingsService.IsEnabled(AnimationKind.Toast))
        {
            CompleteEntrance(card, state);
            return;
        }
        card.Opacity = 1;
        slide.X = 0;
        var duration = AnimationSettingsService.Duration(180, AnimationKind.Toast);
        var fade = new DoubleAnimation(1 - 0.6 * intensity, 1, duration) { FillBehavior = FillBehavior.Stop };
        fade.Completed += (_, _) =>
        {
            if (Cards.TryGetValue(card, out var current) && current.Generation == generation)
                CompleteEntrance(card, current);
        };
        StartTransitionFallback(card, state, duration, generation, () => CompleteEntrance(card, state));
        slide.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(direction * 8 * intensity, 0, duration)
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            }, HandoffBehavior.SnapshotAndReplace);
        card.BeginAnimation(UIElement.OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
    }

    private static void CompleteEntrance(Border card, CardState state)
    {
        var wasEntering = state.Entering;
        StopAnimations(card, state);
        if (state.LifetimeSeconds is { } seconds && !state.Dismissing && (wasEntering || state.Timer == null))
            StartLifetime(card, seconds);
    }

    private static void StartTransitionFallback(Border card, CardState state, TimeSpan duration, int generation, Action finish)
    {
        state.TransitionFallback?.Stop();
        var fallback = new DispatcherTimer(DispatcherPriority.Background, card.Dispatcher)
            { Interval = duration + TimeSpan.FromMilliseconds(100) };
        state.TransitionFallback = fallback;
        fallback.Tick += (_, _) =>
        {
            fallback.Stop();
            if (Cards.TryGetValue(card, out var current) && current.Generation == generation) finish();
        };
        fallback.Start();
    }

    private static void StartLifetime(Border card, double seconds)
    {
        if (!Cards.TryGetValue(card, out var state)) return;
        state.LifetimeSeconds = seconds;
        // 停留时间从入场完成算起，短提示不会在首次布局/0.2秒入场还没结束时就被移除。
        if (state.Entering || state.Dismissing || card.IsMouseOver || card.IsKeyboardFocusWithin || state.TouchActive) return;
        state.Timer?.Stop();
        var timer = new DispatcherTimer(DispatcherPriority.Background, card.Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(double.IsFinite(seconds) ? Math.Max(0.05, seconds) : 3)
        };
        state.Timer = timer;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!Cards.TryGetValue(card, out var current)) return;
            current.Timer = null;
            if (card.IsMouseOver || card.IsKeyboardFocusWithin || current.TouchActive) return;
            DismissCard(card);
        };
        timer.Start();
    }

    private static void DismissCard(Border card, double? slideTarget = null)
    {
        if (!Cards.TryGetValue(card, out var state) || state.Dismissing) return;
        state.Dismissing = true;
        card.IsHitTestVisible = false;
        if (card.IsMouseCaptured) card.ReleaseMouseCapture();
        card.ReleaseAllTouchCaptures();
        state.Timer?.Stop();
        state.Timer = null;
        slideTarget ??= 10;
        var intensity = AnimationSettingsService.Intensity(AnimationKind.Toast);
        if (intensity <= 0) { RemoveCard(card); return; }
        var from = card.Opacity;
        var fromX = (card.RenderTransform as TranslateTransform)?.X ?? 0;
        StopAnimations(card, state);
        var generation = state.Generation;
        var duration = AnimationSettingsService.Duration(150, AnimationKind.Toast);
        // 强度控制退场幅度；即使只轻微淡出，完成后也照常移除通知。
        var fade = new DoubleAnimation(from, from * (1 - intensity), duration)
        { FillBehavior = FillBehavior.Stop };
        fade.Completed += (_, _) =>
        {
            if (Cards.TryGetValue(card, out var current) && current.Generation == generation)
                RemoveCard(card);
        };
        if (slideTarget.HasValue && card.RenderTransform is TranslateTransform slide)
            slide.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(fromX, fromX + (slideTarget.Value - fromX) * intensity, duration)
                {
                    FillBehavior = FillBehavior.Stop,
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
                }, HandoffBehavior.SnapshotAndReplace);
        StartTransitionFallback(card, state, duration, generation, () => RemoveCard(card));
        card.BeginAnimation(UIElement.OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
    }

    public enum ToastKind { Info, Success, Warning, Error }

    /// <summary>先悬浮显示；无人交互时默认三秒后收进通知中心。</summary>
    public static void Show(string message, ToastKind kind = ToastKind.Info, double durationSeconds = 3)
        => ReminderCenterService.PublishToast("toast-" + Guid.NewGuid().ToString("N"), KindTitle(kind), message,
            kind, durationSeconds);

    private static string KindTitle(ToastKind kind) => kind switch
    {
        ToastKind.Success => "操作完成", ToastKind.Warning => "请留意", ToastKind.Error => "发生错误", _ => "提示"
    };

    internal static bool ShowReminder(LauncherReminder reminder)
    {
        if (_host?.ToastHost == null || _host.Dispatcher.HasShutdownStarted) return false;
        try
        {
            var hasAction = reminder.Action != null || reminder.SecondaryAction != null;
            var owner = hasAction ? _host.ActionToastHost : _host.ToastHost;
            var message = reminder.IsTransient ? reminder.Description : reminder.Title + "\n" + reminder.Description;
            var card = hasAction
                ? BuildActionCard(message, "3 秒无操作后收进通知中心，可稍后继续处理。",
                    reminder.ActionLabel ?? "查看", () => _ = ReminderCenterService.ExecuteAsync(reminder.Id),
                    reminder.SecondaryLabel, reminder.SecondaryAction == null ? null :
                        () => _ = ReminderCenterService.ExecuteAsync(reminder.Id, secondary: true),
                    dismissible: true, kind: reminder.Kind)
                : BuildCard(message, reminder.Kind);
            card.Tag = reminder.Key;
            TrackCard(card, owner, reminder.Id);
            owner.Items.Add(card);
            // Both hosts share one right-bottom stack. Overflow is archived, never discarded.
            var visibleLimit = Math.Clamp((int)((_host.ActualHeight - 110) / 150), 1, 3);
            while (Cards.Count > visibleLimit)
            {
                var oldest = Cards.Keys.FirstOrDefault(candidate => !ReferenceEquals(candidate, card) &&
                    !candidate.IsMouseOver && !candidate.IsKeyboardFocusWithin && !Cards[candidate].TouchActive);
                if (oldest == null) oldest = card;
                RemoveCard(oldest);
            }
            if (Cards.ContainsKey(card))
            {
                var slide = ShowCard(card, 1);
                if (hasAction) EnableSwipeToDismiss(card, slide);
                StartLifetime(card, reminder.LifetimeSeconds);
            }
            return true;
        }
        catch (Exception ex)
        {
            RemoveReminder(reminder.Id);
            LauncherLogService.AppendLine("[ToastService] 提示显示失败：" + ex);
            return false;
        }
    }

    public static void ShowSuccess(string message) => Show(message, ToastKind.Success);
    public static void ShowInfo(string message) => Show(message, ToastKind.Info);
    public static void ShowWarning(string message) => Show(message, ToastKind.Warning);

    /// <summary>显示 Windows 系统原生通知（右下角系统通知中心）。</summary>
    public static void ShowSystemNotification(string message, string title = "XCL2")
    {
        if (!WindowsCompatibilityService.Current.SupportsNativeToasts)
        {
            Show(message, ToastKind.Info);
            return;
        }
        try
        {
            if (_host?.Dispatcher.CheckAccess() == false)
            {
                _host.Dispatcher.Invoke(() => ShowSystemNotification(message, title));
                return;
            }

            if (NativeApprovalService.IsLauncherForeground)
            {
                ReminderCenterService.Publish("foreground-notification-" + Guid.NewGuid().ToString("N"),
                    title, message, showToast: true);
                return;
            }
            ShowNativeSystemNotification(message, title);
        }
        catch
        {
            // 降级到普通 Toast
            Show(message, ToastKind.Info);
        }
    }

    // Keep WinRT type resolution outside the legacy path and its JIT compilation.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void ShowNativeSystemNotification(string message, string title)
    {
            // 使用 Windows 10+ Toast 通知
            var toastXml = $@"
<toast>
  <visual>
    <binding template='ToastGeneric'>
      <text>{System.Security.SecurityElement.Escape(title)}</text>
      <text>{System.Security.SecurityElement.Escape(message)}</text>
    </binding>
  </visual>
</toast>";

            var xmlDoc = new Windows.Data.Xml.Dom.XmlDocument();
            xmlDoc.LoadXml(toastXml);
            var toast = new Windows.UI.Notifications.ToastNotification(xmlDoc);
            Windows.UI.Notifications.ToastNotificationManager.CreateToastNotifier("XCL2").Show(toast);
    }

    /// <summary>操作提示先在右下角显示，收起后仍可从通知中心继续处理。</summary>
    public static void ShowActionPrompt(string message, string primaryText, Action primaryAction,
        string? secondaryText = null, Action? secondaryAction = null, string? hint = null,
        double? autoDismissSeconds = null, string? key = null, bool dismissible = false)
        => ReminderCenterService.PublishToast("toast-action:" + (key ?? Guid.NewGuid().ToString("N")),
            "操作提醒", string.IsNullOrWhiteSpace(hint) ? message : message + "\n" + hint,
            ToastKind.Info, autoDismissSeconds is > 0 ? autoDismissSeconds.Value : 3,
            primaryText, () => { primaryAction(); return Task.CompletedTask; }, secondaryText,
            secondaryAction == null ? null : () => { secondaryAction(); return Task.CompletedTask; });

    /// <summary>撤销本条操作提示，包括收进通知中心的旧按钮。</summary>
    public static void DismissActionPrompt(string key)
    {
        if (!string.IsNullOrWhiteSpace(key)) ReminderCenterService.Remove("toast-action:" + key);
    }

    private static void DismissActionCard(Border card)
        => DismissCard(card);

    /// <summary>支持按住卡片向左拖动（从右往左滑）关闭：拖过约 1/4 宽度松手即关闭，否则弹回。
    /// 按下后移动超过阈值才开始接管鼠标，所以卡片上的按钮仍可正常点击。</summary>
    private static void EnableSwipeToDismiss(Border card, TranslateTransform slide)
    {
        Point start = default;
        bool pressed = false, dragging = false;
        int? touchId = null;

        void RestorePosition()
        {
            if (!Cards.TryGetValue(card, out var state) || state.Dismissing) return;
            var fromX = slide.X;
            var fromOpacity = card.Opacity;
            StopAnimations(card, state);
            var intensity = AnimationSettingsService.Intensity(AnimationKind.Toast);
            if (intensity <= 0) { CompleteEntrance(card, state); return; }
            var generation = state.Generation;
            var duration = AnimationSettingsService.Duration(150, AnimationKind.Toast);
            var restore = new DoubleAnimation(1 - (1 - fromOpacity) * intensity, 1, duration)
                { FillBehavior = FillBehavior.Stop };
            restore.Completed += (_, _) =>
            {
                if (Cards.TryGetValue(card, out var current) && current.Generation == generation)
                    CompleteEntrance(card, current);
            };
            slide.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(fromX * intensity, 0, duration)
                {
                    FillBehavior = FillBehavior.Stop,
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                }, HandoffBehavior.SnapshotAndReplace);
            StartTransitionFallback(card, state, duration, generation, () => CompleteEntrance(card, state));
            card.BeginAnimation(UIElement.OpacityProperty, restore, HandoffBehavior.SnapshotAndReplace);
        }

        bool Move(Point point)
        {
            if (!Cards.TryGetValue(card, out var state) || state.Dismissing) return false;
            var dx = point.X - start.X;
            var dy = point.Y - start.Y;
            if (!dragging)
            {
                // 垂直滚动和普通点击不应被卡片误判成关闭手势。
                if (dx > -8 || Math.Abs(dx) < Math.Abs(dy) * 1.25) return false;
                StopAnimations(card, state);
                dragging = true;
            }
            slide.X = Math.Min(0, dx);
            card.Opacity = Math.Max(0.3, 1 + slide.X / Math.Max(card.ActualWidth, 1));
            return true;
        }

        void FinishDrag()
        {
            if (slide.X < -Math.Max(card.ActualWidth, 1) / 4)
                DismissCard(card, -card.ActualWidth - 24);
            else
                RestorePosition();
        }

        card.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (touchId.HasValue) return;
            if (!Cards.TryGetValue(card, out var state) || state.Dismissing) return;
            pressed = true; dragging = false;
            start = e.GetPosition(state.Owner);
        };
        card.PreviewMouseMove += (_, e) =>
        {
            if (touchId.HasValue || !pressed || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed ||
                !Cards.TryGetValue(card, out var state) || state.Dismissing) return;
            // 用不随卡片移动的宿主坐标计算，避免平移卡片后 dx 反复归零而抖动。
            if (Move(e.GetPosition(state.Owner)))
            {
                if (!card.IsMouseCaptured) card.CaptureMouse();
                e.Handled = true;
            }
        };
        card.PreviewMouseLeftButtonUp += (_, e) =>
        {
            var wasDragging = dragging;
            pressed = false; dragging = false;
            if (!wasDragging) return;
            card.ReleaseMouseCapture();
            e.Handled = true;
            FinishDrag();
        };
        card.LostMouseCapture += (_, e) =>
        {
            // 子按钮捕获转交给卡片时也会冒泡，只有卡片自身丢失捕获才取消手势。
            if (!ReferenceEquals(e.OriginalSource, card)) return;
            var restore = dragging;
            pressed = false; dragging = false;
            if (restore) RestorePosition();
        };
        card.PreviewTouchDown += (_, e) =>
        {
            if ((touchId.HasValue && dragging) || !Cards.TryGetValue(card, out var state) || state.Dismissing) return;
            touchId = e.TouchDevice.Id;
            start = e.GetTouchPoint(state.Owner).Position;
            pressed = false; dragging = false;
        };
        card.PreviewTouchMove += (_, e) =>
        {
            if (touchId != e.TouchDevice.Id || !Cards.TryGetValue(card, out var state)) return;
            if (Move(e.GetTouchPoint(state.Owner).Position))
            {
                e.TouchDevice.Capture(card);
                e.Handled = true;
            }
        };
        card.PreviewTouchUp += (_, e) =>
        {
            if (touchId != e.TouchDevice.Id) return;
            var wasDragging = dragging;
            touchId = null; dragging = false;
            if (!wasDragging) return; // 保留点按按钮的 WPF 鼠标提升行为。
            e.TouchDevice.Capture(null);
            e.Handled = true;
            FinishDrag();
        };
        card.LostTouchCapture += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, card) || touchId != e.TouchDevice.Id) return;
            var restore = dragging;
            touchId = null; dragging = false;
            if (restore) RestorePosition();
        };
    }

    private static Border BuildActionCard(string message, string? hint,
        string primaryText, Action primaryAction, string? secondaryText, Action? secondaryAction, bool dismissible = false,
        ToastKind kind = ToastKind.Info)
    {
        var accent = (Brush)Application.Current.FindResource(kind switch
        {
            ToastKind.Error => "DangerBrush", ToastKind.Warning => "WarningTextBrush",
            ToastKind.Success => "SuccessTextBrush", _ => "AccentBrush"
        });

        var text = new TextBlock
        {
            Text = message,
            FontSize = 13,
            MaxWidth = 320,
            MaxHeight = 104,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        var content = new StackPanel();
        content.Children.Add(text);

        if (!string.IsNullOrEmpty(hint))
        {
            var hintBlock = new TextBlock
            {
                Text = hint,
                FontSize = 12,
                MaxWidth = 320,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
            };
            hintBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            content.Children.Add(hintBlock);
        }

        var buttonRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };

        Border card = null!;

        var primaryBtn = new Button { Content = primaryText, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0) };
        primaryBtn.SetResourceReference(Button.StyleProperty, "SecondaryButton");
        primaryBtn.Click += (_, _) =>
        {
            if (!Cards.TryGetValue(card, out var state) || state.Dismissing) return;
            card.IsEnabled = false;
            try { primaryAction(); } finally { DismissActionCard(card); }
        };
        buttonRow.Children.Add(primaryBtn);

        if (!string.IsNullOrEmpty(secondaryText))
        {
            var secondaryBtn = new Button { Content = secondaryText, Padding = new Thickness(12, 4, 12, 4) };
            secondaryBtn.SetResourceReference(Button.StyleProperty, "SecondaryButton");
            secondaryBtn.Click += (_, _) =>
            {
                if (!Cards.TryGetValue(card, out var state) || state.Dismissing) return;
                card.IsEnabled = false;
                try { secondaryAction?.Invoke(); } finally { DismissActionCard(card); }
            };
            buttonRow.Children.Add(secondaryBtn);
        }

        content.Children.Add(buttonRow);

        UIElement cardChild = content;
        if (dismissible)
        {
            // 右上角关闭按钮：只是收起提示卡，不保存也不撤销（未保存的修改仍保留，离开页面时会再确认）。
            content.Margin = new Thickness(0, 0, 22, 0);
            var closeBtn = new Button
            {
                Content = "✕",
                FontSize = 12,
                Padding = new Thickness(5, 1, 5, 1),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -6, -8, 0),
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "收进通知中心",
            };
            closeBtn.SetResourceReference(Control.ForegroundProperty, "TextSecondaryBrush");
            closeBtn.Click += (_, _) => DismissActionCard(card);
            var grid = new Grid();
            grid.Children.Add(content);
            grid.Children.Add(closeBtn);
            cardChild = grid;
        }

        card = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 12, 16, 12),
            Margin = new Thickness(0, 8, 0, 0),
            BorderThickness = new Thickness(3, 1, 1, 1),
            Child = cardChild,
        };
        card.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        card.BorderBrush = accent;

        return card;
    }

    private static Border BuildCard(string message, ToastKind kind)
    {
        var (glyph, brushKey) = kind switch
        {
            ToastKind.Success => ("✔", "SuccessTextBrush"),
            ToastKind.Warning => ("!", "WarningTextBrush"),
            ToastKind.Error => ("×", "DangerBrush"),
            _ => ("i", "AccentBrush"),
        };

        var accent = (Brush)Application.Current.FindResource(brushKey);

        var icon = new TextBlock
        {
            Text = glyph,
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Foreground = accent,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
            MinWidth = 14,
            TextAlignment = TextAlignment.Center,
        };

        var text = new TextBlock
        {
            Text = message,
            FontSize = 13,
            MaxWidth = 340,
            MaxHeight = 96,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(text, 1);
        row.Children.Add(icon);
        row.Children.Add(text);

        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 11, 16, 11),
            Margin = new Thickness(0, 8, 0, 0),
            BorderThickness = new Thickness(1, 1, 1, 1),
            Child = row,
            // 左边一条 3px 的强调色竖线，用来一眼区分成功/警告/错误
            // （用 BorderThickness 的左边加粗 + BorderBrush 实现，不额外加元素）
        };
        card.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        card.BorderBrush = accent;
        card.BorderThickness = new Thickness(3, 1, 1, 1);

        var close = new Button
        {
            Content = "✕", ToolTip = "收进通知中心", Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0)
        };
        close.SetResourceReference(Control.ForegroundProperty, "TextSecondaryBrush");
        close.Click += (_, _) => DismissCard(card);
        Grid.SetColumn(close, 2);
        row.Children.Add(close);
        return card;
    }
}
