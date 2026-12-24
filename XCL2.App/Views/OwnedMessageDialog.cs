using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>
/// Messages for independent settings/tool windows stay inside their visible owner.
/// A hidden owner can still use a separate owned window as a background fallback.
/// </summary>
internal static class OwnedMessageDialog
{
    private sealed record Choice(string Text, MessageBoxResult Result);
    private static readonly Dictionary<Window, Stack<Grid>> EmbeddedDialogs = new();

    private sealed class MessageAdorner : Adorner
    {
        private readonly UIElement _child;
        internal MessageAdorner(UIElement owner, UIElement child) : base(owner)
        {
            _child = child;
            AddVisualChild(child);
            AddLogicalChild(child);
        }
        protected override int VisualChildrenCount => 1;
        protected override System.Collections.IEnumerator LogicalChildren
        {
            get { yield return _child; }
        }
        protected override Visual GetVisualChild(int index) => index == 0 ? _child : throw new ArgumentOutOfRangeException(nameof(index));
        protected override Size MeasureOverride(Size constraint)
        {
            _child.Measure(AdornedElement.RenderSize);
            return AdornedElement.RenderSize;
        }
        protected override Size ArrangeOverride(Size finalSize)
        {
            _child.Arrange(new Rect(finalSize));
            return finalSize;
        }
    }

    internal static MessageBoxResult Show(Window owner, string message, string title,
        MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.Information,
        MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        var (choices, dismiss) = buttons switch
        {
            MessageBoxButton.OK => (new[] { new Choice(XCL2.App.Services.Loc.T("Str_Legacy_a5134905fed96604", "确定"), MessageBoxResult.OK) }, MessageBoxResult.OK),
            MessageBoxButton.OKCancel => (new[] { new Choice(XCL2.App.Services.Loc.T("Str_Legacy_a5134905fed96604", "确定"), MessageBoxResult.OK), new Choice(XCL2.App.Services.Loc.T("Str_Legacy_d1a0fa0d9708fa2b", "取消"), MessageBoxResult.Cancel) }, MessageBoxResult.Cancel),
            MessageBoxButton.YesNo => (new[] { new Choice(XCL2.App.Services.Loc.T("Str_Common_Yes", "是"), MessageBoxResult.Yes), new Choice(XCL2.App.Services.Loc.T("Str_Common_No", "否"), MessageBoxResult.No) }, MessageBoxResult.None),
            MessageBoxButton.YesNoCancel => (new[] { new Choice(XCL2.App.Services.Loc.T("Str_Common_Yes", "是"), MessageBoxResult.Yes), new Choice(XCL2.App.Services.Loc.T("Str_Common_No", "否"), MessageBoxResult.No), new Choice(XCL2.App.Services.Loc.T("Str_Legacy_d1a0fa0d9708fa2b", "取消"), MessageBoxResult.Cancel) }, MessageBoxResult.Cancel),
            _ => throw new ArgumentOutOfRangeException(nameof(buttons))
        };
        return ShowCore(owner, message, title, choices,
            choices.Any(choice => choice.Result == defaultResult) ? defaultResult : choices[0].Result, dismiss, image);
    }

    internal static bool ConfirmCustom(Window owner, string message, string title, string cancelText, string confirmText)
        => ShowCore(owner, message, title,
            new[] { new Choice(cancelText, MessageBoxResult.No), new Choice(confirmText, MessageBoxResult.Yes) },
            MessageBoxResult.No, MessageBoxResult.No, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    private static MessageBoxResult ShowCore(Window owner, string message, string title, Choice[] choices,
        MessageBoxResult defaultResult, MessageBoxResult dismissResult, MessageBoxImage image)
    {
        ArgumentNullException.ThrowIfNull(owner);
        owner.Dispatcher.VerifyAccess();
        // 异步模型测试/保存回调可能晚于其独立宿主关闭。不要重新创建/唤醒窗口，
        // 也不要把“宿主失效”当成用户确认。仅读取现有 HWND，不调用 EnsureHandle。
        if (owner.Dispatcher.HasShutdownStarted || new WindowInteropHelper(owner).Handle == IntPtr.Zero)
            return dismissResult;
        if ((owner.Topmost || (owner.IsVisible && owner.WindowState != WindowState.Minimized)) && owner.Content is UIElement originalContent)
            return ShowEmbedded(owner, originalContent, message, title, choices, defaultResult, dismissResult);
        var maximumHeight = Math.Max(220, SystemParameters.WorkArea.Height - 48);
        var window = new Window
        {
            Owner = owner, Title = title, Width = Math.Min(500, Math.Max(260, SystemParameters.WorkArea.Width - 40)),
            SizeToContent = SizeToContent.Height, MaxHeight = maximumHeight,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = owner.Topmost,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        window.SetResourceReference(Window.BackgroundProperty, "PopupSurfaceBrush");
        window.SetResourceReference(Window.ForegroundProperty, "PopupTextPrimaryBrush");
        var body = new Grid { Margin = new Thickness(22) };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var messageRow = new Grid();
        messageRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        messageRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var (glyph, color) = image switch
        {
            MessageBoxImage.Warning => ("⚠", "WarningTextBrush"),
            MessageBoxImage.Error => ("✖", "DangerBrush"),
            MessageBoxImage.Question => ("?", "AccentBrush"),
            _ => ("ℹ", "AccentBrush")
        };
        var icon = new TextBlock
        {
            Text = glyph, FontSize = 25, FontFamily = new FontFamily("Segoe UI Emoji"),
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 14, 0)
        };
        icon.SetResourceReference(TextBlock.ForegroundProperty, color);
        messageRow.Children.Add(icon);
        var messageText = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 21 };
        messageText.SetResourceReference(TextBlock.ForegroundProperty, "PopupTextPrimaryBrush");
        var scroll = new ScrollViewer
        {
            Content = messageText, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = Math.Max(100, maximumHeight - 140)
        };
        Grid.SetColumn(scroll, 1);
        messageRow.Children.Add(scroll);
        body.Children.Add(messageRow);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        Grid.SetRow(buttons, 1);
        body.Children.Add(buttons);
        window.Content = body;
        if (dismissResult == MessageBoxResult.None)
        {
            window.SourceInitialized += (_, _) =>
            {
                var handle = new WindowInteropHelper(window).Handle;
                var menu = GetSystemMenu(handle, false);
                if (menu != IntPtr.Zero) EnableMenuItem(menu, 0xF060, 0x0001); // SC_CLOSE / MF_BYCOMMAND | MF_GRAYED
                DrawMenuBar(handle);
            };
        }

        var result = dismissResult;
        var selected = false;
        var closing = false;
        var committed = false;
        var closed = false;
        void Choose(MessageBoxResult value)
        {
            if (closing || closed) return;
            selected = true;
            result = value;
            window.Close();
        }
        foreach (var choice in choices)
        {
            var button = new Button
            {
                Content = choice.Text, IsDefault = choice.Result == defaultResult,
                MinWidth = 76, Padding = new Thickness(18, 7, 18, 7), Margin = new Thickness(8, 0, 0, 0),
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
            };
            button.SetResourceReference(FrameworkElement.StyleProperty, choice.Result == defaultResult ? "PrimaryButton" : "SecondaryButton");
            button.Click += (_, _) => Choose(choice.Result);
            buttons.Children.Add(button);
        }
        void OnClosing(object? sender, CancelEventArgs args)
        {
            if (committed || owner.Dispatcher.HasShutdownStarted) return;
            args.Cancel = true;
            if (closing || (!selected && dismissResult == MessageBoxResult.None)) return;
            closing = true;
            body.IsEnabled = false;
            UiAnimationHelper.FadeOut(body, () => window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (closed) return;
                committed = true;
                window.Close();
            })), from: body.Opacity);
        }
        window.Closing += OnClosing;
        window.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape || dismissResult == MessageBoxResult.None) return;
            args.Handled = true;
            Choose(dismissResult);
        };
        window.IsVisibleChanged += (_, args) =>
        {
            if ((bool)args.NewValue && !closing) UiAnimationHelper.PopupFadeIn(body);
            else if (!(bool)args.NewValue) UiAnimationHelper.Reset(body);
        };
        window.Closed += (_, _) => { closed = true; UiAnimationHelper.Reset(body); };
        // 主窗口正在退出时也结束本地模态等待；不持有独立设置窗口到下一次打开。
        void OwnerClosed(object? sender, EventArgs args)
        {
            result = dismissResult;
            if (closed) return;
            committed = true;
            window.Close();
        }
        owner.Closed += OwnerClosed;
        try { window.ShowDialog(); }
        finally
        {
            owner.Closed -= OwnerClosed;
            UiAnimationHelper.Reset(body);
        }
        return result;
    }

    private static MessageBoxResult ShowEmbedded(Window owner, UIElement originalContent, string message,
        string title, Choice[] choices, MessageBoxResult defaultResult, MessageBoxResult dismissResult)
    {
        var result = dismissResult;
        var frame = new DispatcherFrame();
        var finished = false;
        var previousFocus = Keyboard.FocusedElement;
        var wasEnabled = originalContent.IsEnabled;
        var container = new Grid();
        var shade = new Grid { Background = new SolidColorBrush(Color.FromArgb(105, 0, 0, 0)) };
        if (!EmbeddedDialogs.TryGetValue(owner, out var dialogs))
            EmbeddedDialogs[owner] = dialogs = new Stack<Grid>();
        var previousDialog = dialogs.TryPeek(out var previous) ? previous : null;
        var previousDialogEnabled = previousDialog?.IsEnabled ?? false;
        bool IsTop() => dialogs.TryPeek(out var top) && ReferenceEquals(top, shade);
        var body = new StackPanel { Margin = new Thickness(22) };
        var heading = new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "PopupTextPrimaryBrush");
        body.Children.Add(heading);
        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 21 };
        text.SetResourceReference(TextBlock.ForegroundProperty, "PopupTextPrimaryBrush");
        body.Children.Add(text);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        body.Children.Add(buttons);
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var surface = new Border { Child = scroll, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
            Margin = new Thickness(16), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        surface.SetResourceReference(Border.BackgroundProperty, "PopupSurfaceBrush");
        surface.SetResourceReference(Border.BorderBrushProperty, "BorderBrush2");
        KeyboardNavigation.SetTabNavigation(surface, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(surface, KeyboardNavigationMode.Cycle);
        shade.Children.Add(surface);
        Button? initialFocus = null;
        void Finish(MessageBoxResult value)
        {
            if (finished) return;
            finished = true;
            result = value;
            frame.Continue = false;
        }
        foreach (var choice in choices)
        {
            var button = new Button { Content = choice.Text, MinWidth = 76, Padding = new Thickness(18, 7, 18, 7),
                Margin = new Thickness(8, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Center };
            button.SetResourceReference(FrameworkElement.StyleProperty,
                choice.Result == defaultResult ? "PrimaryButton" : "SecondaryButton");
            button.Click += (_, _) => Finish(choice.Result);
            if (choice.Result == defaultResult) initialFocus = button;
            buttons.Children.Add(button);
        }
        void Resize(object? sender, SizeChangedEventArgs args)
        {
            surface.Width = Math.Min(500, Math.Max(1, owner.ActualWidth - 32));
            surface.MaxHeight = Math.Max(1, owner.ActualHeight - 64);
        }
        void OwnerClosed(object? sender, EventArgs args) => Finish(dismissResult);
        void OnKeyDown(object sender, KeyEventArgs args)
        {
            // Window-level handlers are invoked in registration order. Only the top
            // message may consume a key; otherwise Enter would confirm its parent first.
            if (finished || !IsTop()) return;
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                if (dismissResult != MessageBoxResult.None) Finish(dismissResult);
            }
            else if (args.Key == Key.Enter)
            {
                args.Handled = true;
                Finish(Keyboard.FocusedElement is Button focused && buttons.Children.Contains(focused)
                    ? choices[buttons.Children.IndexOf(focused)].Result : defaultResult);
            }
        }
        var layer = AdornerLayer.GetAdornerLayer(originalContent);
        // A root AdornerDecorator can return a layer inside the content being disabled.
        // Such a layer would also disable its prompt; use the sibling host in that case.
        if (layer != null && originalContent.IsAncestorOf(layer)) layer = null;
        MessageAdorner? adorner = null;
        DispatcherOperation? focusOperation = null;
        var attached = false;
        var reparenting = false;
        var contentDisabled = false;
        var pushed = false;
        try
        {
            dialogs.Push(shade);
            pushed = true;
            if (previousDialog != null) previousDialog.SetCurrentValue(UIElement.IsEnabledProperty, false);
            owner.Closed += OwnerClosed;
            owner.Dispatcher.ShutdownStarted += OwnerClosed;
            owner.SizeChanged += Resize;
            owner.PreviewKeyDown += OnKeyDown;
            if (layer != null)
            {
                // Leave the page loaded; opening a confirmation must not retrigger
                // its load/unload/save handlers. The layer is outside that page.
                adorner = new MessageAdorner(originalContent, shade);
                layer.Add(adorner);
                attached = true;
            }
            else
            {
                reparenting = true;
                owner.Content = null;
                container.Children.Add(originalContent);
                container.Children.Add(shade);
                owner.Content = container;
            }
            contentDisabled = true;
            originalContent.SetCurrentValue(UIElement.IsEnabledProperty, false);
            surface.Width = Math.Min(500, Math.Max(1, owner.ActualWidth - 32));
            surface.MaxHeight = Math.Max(1, owner.ActualHeight - 64);
            focusOperation = owner.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (!finished && IsTop()) initialFocus?.Focus();
            }));
            if (!finished && !owner.Dispatcher.HasShutdownStarted) Dispatcher.PushFrame(frame);
        }
        finally
        {
            // PushFrame also returns during dispatcher shutdown, and setup itself may
            // throw. Both paths must release handlers, focus work and disabled content.
            finished = true;
            frame.Continue = false;
            focusOperation?.Abort();
            owner.Closed -= OwnerClosed;
            owner.Dispatcher.ShutdownStarted -= OwnerClosed;
            owner.SizeChanged -= Resize;
            owner.PreviewKeyDown -= OnKeyDown;
            try
            {
                if (attached) layer!.Remove(adorner!);
                if (reparenting && (ReferenceEquals(owner.Content, container) || owner.Content == null))
                {
                    owner.Content = null;
                    container.Children.Remove(originalContent);
                    owner.Content = originalContent;
                }
            }
            finally
            {
                // Always release modal state, even if a page handler throws while
                // the fallback host is being restored.
                if (pushed && IsTop()) dialogs.Pop();
                if (dialogs.Count == 0) EmbeddedDialogs.Remove(owner);
                if (previousDialog != null) previousDialog.SetCurrentValue(UIElement.IsEnabledProperty, previousDialogEnabled);
                if (contentDisabled) originalContent.SetCurrentValue(UIElement.IsEnabledProperty, wasEnabled);
                if (!owner.Dispatcher.HasShutdownStarted && owner.IsVisible &&
                    previousFocus is UIElement { IsVisible: true, IsEnabled: true })
                    Keyboard.Focus(previousFocus);
            }
        }
        return result;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetSystemMenu(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool revert);

    [DllImport("user32.dll")]
    private static extern uint EnableMenuItem(IntPtr menu, uint item, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DrawMenuBar(IntPtr window);
}
