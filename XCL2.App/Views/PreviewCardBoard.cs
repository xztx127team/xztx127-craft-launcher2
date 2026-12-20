using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>Standard UniformGrid until preview mode is enabled. Children stay in their original
/// visual tree, including their button commands, automation peers, and bindings.</summary>
public sealed class PreviewCardBoard : UniformGrid
{
    private const double NarrowLimit = 460;
    private double MinimumWidth => _workspace ? 208 : 136;
    private const double MinimumHeight = 88;
    private const double Grip = 26;
    private readonly Dictionary<FrameworkElement, Rect> _slots = new();
    private Dictionary<string, PreviewCardBounds> _saved = new(StringComparer.Ordinal);
    private Dictionary<string, PreviewCardBounds>? _draft;
    private readonly Stack<Dictionary<string, PreviewCardBounds>> _undo = new();
    private ConfigService? _config;
    private string _section = "";
    private Func<FrameworkElement, string> _key = element => element.Name;
    private Func<FrameworkElement, string> _label = element => AutomationProperties.GetName(element);
    private PreviewCardGuides? _guides;
    private AdornerLayer? _layer;
    private FrameworkElement? _selected;
    private Gesture? _gesture;
    private TouchDevice? _touch;
    private ScrollViewer? _scrollHost;
    private readonly DispatcherTimer _edgeScroll = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly DispatcherTimer _keyboardSave = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private bool _active, _workspace;
    private bool _subscribed, _persisting;
    private bool _setTransparentBackground;
    private double _measuredWidth;
    internal bool Editing => _draft != null;
    internal bool CanUndo => _undo.Count > 0;
    internal bool CanReset => (_draft ?? _saved).Count > 0;
    internal event Action? EditorChanged;

    private sealed record Gesture(FrameworkElement Card, Rect Slot, Point Start, bool Resize,
        Dictionary<string, PreviewCardBounds> Before, KeyValuePair<FrameworkElement, Rect>[] InitialSlots);

    public PreviewCardBoard()
    {
        _keyboardSave.Tick += (_, _) => PersistDraft();
        _edgeScroll.Tick += (_, _) => ScrollDuringDrag();
        AddHandler(Mouse.QueryCursorEvent, new QueryCursorEventHandler(CursorOnBoard), handledEventsToo: true);
        Loaded += (_, _) => { SubscribeConfiguration(); ReloadSavedLayout(); RefreshGuides(); };
        Unloaded += (_, _) =>
        {
            UnsubscribeConfiguration();
            // Gestures commit on release. A detached page cannot retain its adorner or pointer capture.
            FinishEdit();
        };
        PreviewMouseLeftButtonDown += MouseDownOnBoard;
        PreviewMouseMove += MouseMovedOnBoard;
        PreviewMouseLeftButtonUp += MouseUpOnBoard;
        LostMouseCapture += (_, _) => { if (_touch == null) CancelGesture(); };
        PreviewTouchDown += TouchDownOnBoard;
        PreviewTouchMove += TouchMovedOnBoard;
        PreviewTouchUp += TouchUpOnBoard;
        LostTouchCapture += (_, e) => { if (_touch == e.TouchDevice) CancelGesture(); };
        PreviewKeyDown += KeyOnBoard;
    }

    internal void Configure(ConfigService config, string section, Func<FrameworkElement, string> key,
        Func<FrameworkElement, string> label, bool workspace = false)
    {
        UnsubscribeConfiguration();
        _config = config;
        _section = section;
        _key = key;
        _label = label;
        _workspace = workspace;
        ReloadSavedLayout();
        if (IsLoaded) SubscribeConfiguration();
    }

    private void SubscribeConfiguration()
    {
        if (_subscribed || _config == null) return;
        _config.Saved += ConfigurationSaved;
        _subscribed = true;
    }

    private void UnsubscribeConfiguration()
    {
        if (!_subscribed || _config == null) return;
        _config.Saved -= ConfigurationSaved;
        _subscribed = false;
    }

    private void ConfigurationSaved()
    {
        if (_persisting || Dispatcher.HasShutdownStarted) return;
        if (Dispatcher.CheckAccess()) ReloadSavedLayout();
        else Dispatcher.BeginInvoke(new Action(() => { if (IsLoaded && !_persisting) ReloadSavedLayout(); }));
    }

    private void ReloadSavedLayout()
    {
        var boards = _config?.Config.PreviewCardLayouts;
        var saved = boards?.TryGetValue(_section, out var geometry) == true && geometry != null
            ? geometry.Where(pair => pair.Value != null && Valid(pair.Value))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
            : new Dictionary<string, PreviewCardBounds>(StringComparer.Ordinal);
        if (Same(_saved, saved)) return;
        // Imported/restored settings also apply to pages already cached by navigation.
        // End an obsolete drag before it can overwrite the freshly restored layout.
        CancelGesture();
        _keyboardSave.Stop();
        _saved = saved;
        if (_draft != null) _draft = Copy(saved);
        _undo.Clear();
        InvalidateMeasure();
        EditorChanged?.Invoke();
    }

    internal void SetActive(bool active)
    {
        if (_active == active) return;
        _active = active;
        if (active && Background == null)
        {
            SetCurrentValue(BackgroundProperty, Brushes.Transparent);
            _setTransparentBackground = true;
        }
        if (!active)
        {
            FinishEdit();
            if (_setTransparentBackground) ClearValue(BackgroundProperty);
            _setTransparentBackground = false;
        }
        InvalidateMeasure();
    }

    internal List<FrameworkElement> Cards() => InternalChildren.OfType<FrameworkElement>()
        .Where(element => element.Visibility != Visibility.Collapsed && !string.IsNullOrEmpty(_key(element))).ToList();

    internal void CardsChanged()
    {
        if (_gesture != null && !Children.Contains(_gesture.Card)) CancelGesture();
        var available = Cards();
        if (_selected != null && !available.Contains(_selected))
            _selected = available.FirstOrDefault(card => _key(card) == _key(_selected)) ?? available.FirstOrDefault();
        InvalidateMeasure();
        EditorChanged?.Invoke();
    }

    internal string Label(FrameworkElement card)
    {
        string text = _label(card);
        return string.IsNullOrWhiteSpace(text) ? _key(card) : text;
    }

    internal FrameworkElement? Selected => _selected;
    internal void SelectCard(FrameworkElement? card, bool bringIntoView = false)
    {
        if (card == null || !Children.Contains(card)) return;
        _selected = card;
        if (bringIntoView) card.BringIntoView();
        _guides?.InvalidateVisual();
        EditorChanged?.Invoke();
    }

    internal void BeginEdit()
    {
        if (!_active || _config == null || Editing) return;
        _draft = Copy(_saved);
        _undo.Clear();
        _selected = Cards().FirstOrDefault();
        Focusable = true;
        Focus();
        Mouse.UpdateCursor();
        RefreshGuides();
        EditorChanged?.Invoke();
    }

    private bool PersistDraft()
    {
        _keyboardSave.Stop();
        if (_draft == null || _config == null) return false;
        var config = _config.Config;
        var old = config.PreviewCardLayouts;
        var updated = old == null
            ? new Dictionary<string, Dictionary<string, PreviewCardBounds>>()
            : new Dictionary<string, Dictionary<string, PreviewCardBounds>>(old, StringComparer.Ordinal);
        if (_draft.Count == 0) updated.Remove(_section);
        else updated[_section] = Copy(_draft);
        try
        {
            _persisting = true;
            config.PreviewCardLayouts = updated;
            _config.Save();
        }
        catch (Exception ex)
        {
            config.PreviewCardLayouts = old!;
            _draft = Copy(_saved);
            _undo.Clear();
            InvalidateMeasure();
            EditorChanged?.Invoke();
            ToastService.ShowWarning(ex.Message);
            return false;
        }
        finally { _persisting = false; }
        _saved = Copy(_draft);
        EditorChanged?.Invoke();
        return true;
    }

    internal void FinishEdit()
    {
        CancelGesture();
        if (_keyboardSave.IsEnabled) PersistDraft();
        Focusable = false;
        _draft = null;
        _undo.Clear();
        _selected = null;
        Mouse.UpdateCursor();
        RemoveGuides();
        InvalidateMeasure();
        EditorChanged?.Invoke();
    }

    internal void ResetDraft()
    {
        if (_draft == null || _draft.Count == 0) return;
        PushUndo(Copy(_draft));
        _draft.Clear();
        PersistDraft();
        InvalidateMeasure();
    }

    internal void Undo()
    {
        if (_draft == null || !_undo.TryPop(out var previous)) return;
        _draft = previous;
        PersistDraft();
        InvalidateMeasure();
    }

    private void PushUndo(Dictionary<string, PreviewCardBounds> snapshot)
    {
        if (_undo.Count >= 32)
        {
            var latest = _undo.Take(31).Reverse().ToArray();
            _undo.Clear();
            foreach (var previous in latest) _undo.Push(previous);
        }
        _undo.Push(snapshot);
    }

    private static Dictionary<string, PreviewCardBounds> Copy(Dictionary<string, PreviewCardBounds> source) =>
        new(source, StringComparer.Ordinal);

    private static bool Valid(PreviewCardBounds value) => double.IsFinite(value.Left) && double.IsFinite(value.Top)
        && double.IsFinite(value.Width) && value.Width > 0 && double.IsFinite(value.Height) && value.Height > 0;

    protected override Size MeasureOverride(Size available)
    {
        if (!_active) return base.MeasureOverride(available);
        _measuredWidth = double.IsFinite(available.Width) ? Math.Max(1, available.Width) : Math.Max(640, ActualWidth);
        return new Size(_measuredWidth, ComputeSlots(_measuredWidth));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!_active) return base.ArrangeOverride(finalSize);
        if (Math.Abs(finalSize.Width - _measuredWidth) > .5) ComputeSlots(Math.Max(1, finalSize.Width));
        foreach (var (card, slot) in _slots) card.Arrange(slot);
        _guides?.InvalidateVisual();
        return finalSize;
    }

    private double ComputeSlots(double width)
    {
        _slots.Clear();
        var cards = Cards();
        if (cards.Count == 0) return 0;
        var positions = _draft ?? _saved;
        var defaults = DefaultSlots(cards, width);
        bool stacked = width < NarrowLimit;
        double bottom = 0;
        if (stacked)
        {
            cards = cards.OrderBy(card => positions.TryGetValue(_key(card), out var p) && p.NarrowOrder.HasValue
                    ? p.NarrowOrder.Value : int.MaxValue)
                .ThenBy(card => positions.TryGetValue(_key(card), out var p) && p.HasGeometry ? p.Top : defaults[card].Top)
                .ThenBy(card => positions.TryGetValue(_key(card), out var p) && p.HasGeometry ? p.Left : defaults[card].Left / width).ToList();
        }
        foreach (var card in cards)
        {
            Rect slot = defaults[card];
            positions.TryGetValue(_key(card), out var saved);
            if (saved?.HasGeometry == true && Valid(saved))
            {
                double w = Math.Clamp(saved.Width * width, Math.Min(MinimumWidth, width), width);
                slot = new Rect(Math.Clamp(saved.Left * width, 0, width - w), Math.Clamp(saved.Top, 0, 16000),
                    w, Math.Clamp(saved.Height, MinimumHeight, 3200));
            }
            if (stacked)
            {
                double h = saved?.NarrowHeight is { } requested && double.IsFinite(requested)
                    ? Math.Clamp(requested, MinimumHeight, 3200) : slot.Height;
                slot = new Rect(0, bottom, width, h);
            }
            // Defaults were already measured at their exact width. Only an explicit new
            // viewport needs a second measurement (e.g. the resizable instance list).
            if (saved?.HasGeometry == true || (stacked && saved?.NarrowHeight != null))
                card.Measure(slot.Size);
            _slots[card] = slot;
            bottom = Math.Max(bottom, slot.Bottom + (stacked ? 8 : 0));
        }
        return bottom;
    }

    private static FrameworkElement[] ReadingOrder(Dictionary<FrameworkElement, Rect> slots) =>
        slots.OrderBy(pair => pair.Value.Y).ThenBy(pair => pair.Value.X).Select(pair => pair.Key).ToArray();

    private Dictionary<FrameworkElement, Rect> DefaultSlots(List<FrameworkElement> cards, double width)
    {
        var slots = new Dictionary<FrameworkElement, Rect>();
        if (_workspace && cards.Count == 3)
        {
            // Workspace consists of the launch summary, instance library and tools.
            bool split = width >= 770;
            double toolsWidth = split ? 230 : width;
            double libraryWidth = split ? width - toolsWidth - 14 : width;
            double summary = NaturalHeight(cards[0], width);
            double library = NaturalHeight(cards[1], libraryWidth);
            double tools = NaturalHeight(cards[2], toolsWidth);
            slots[cards[0]] = new Rect(0, 0, width, summary);
            // The instance list is the primary task. In a narrow viewport it stays
            // directly below the summary; optional shortcuts follow the list.
            slots[cards[1]] = new Rect(0, summary + 12, libraryWidth, library);
            slots[cards[2]] = new Rect(split ? libraryWidth + 14 : 0,
                summary + 12 + (split ? 0 : library + 12), toolsWidth, tools);
            return slots;
        }
        double originY = 0;
        if (cards.FirstOrDefault(card => _key(card) == "summary") is { } summaryCard)
        {
            originY = NaturalHeight(summaryCard, width);
            slots[summaryCard] = new Rect(0, 0, width, originY);
            cards = cards.Where(card => card != summaryCard).ToList();
            if (cards.Count == 0) return slots;
        }
        int columns = width < NarrowLimit ? 1 : Math.Clamp(Columns > 0 ? Columns : (int)(width / 235), 1, cards.Count);
        double cellWidth = width / columns;
        for (int first = 0; first < cards.Count; first += columns)
        {
            int count = Math.Min(columns, cards.Count - first);
            var row = cards.GetRange(first, count);
            double height = row.Max(card => NaturalHeight(card, cellWidth));
            for (int column = 0; column < row.Count; column++)
                slots[row[column]] = new Rect(column * cellWidth, originY, cellWidth, height);
            originY += height;
        }
        return slots;
    }

    private static double NaturalHeight(FrameworkElement card, double width)
    {
        card.Measure(new Size(width, double.PositiveInfinity));
        return Math.Max(MinimumHeight, card.DesiredSize.Height);
    }

    private FrameworkElement? HitCard(Point point)
    {
        if (_selected != null && _slots.TryGetValue(_selected, out var selected) && selected.Contains(point))
            return _selected;
        return _slots.Where(pair => pair.Value.Contains(point)).Select(pair => pair.Key).Reverse().FirstOrDefault();
    }

    private bool BeginGesture(Point position)
    {
        if (_draft == null || _gesture != null || HitCard(position) is not { } card) return false;
        if (_keyboardSave.IsEnabled) PersistDraft();
        SelectCard(card);
        var rect = _slots[card];
        bool resize = OnGrip(rect, position);
        _gesture = new Gesture(card, rect, position, resize, Copy(_draft), _slots.ToArray());
        for (DependencyObject? parent = this; parent != null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not ScrollViewer scroll) continue;
            _scrollHost = scroll;
            _edgeScroll.Start();
            break;
        }
        Focusable = true;
        Focus();
        return true;
    }

    private static bool OnGrip(Rect slot, Point point) =>
        slot.Right - point.X <= Grip && slot.Bottom - point.Y <= Grip;

    private void CursorOnBoard(object sender, QueryCursorEventArgs e)
    {
        if (!Editing) return;
        var point = Mouse.GetPosition(this);
        if (_gesture == null && HitCard(point) == null) return;
        bool resize = _gesture?.Resize ?? OnGrip(_slots[HitCard(point)!], point);
        e.Cursor = resize ? (FlowDirection == FlowDirection.RightToLeft ? Cursors.SizeNESW : Cursors.SizeNWSE) : Cursors.SizeAll;
        e.Handled = true;
    }

    private void ScrollDuringDrag()
    {
        if (_gesture == null || _scrollHost is not { } scroll || scroll.ActualHeight < 60) return;
        double y = _touch?.GetTouchPoint(scroll).Position.Y ?? Mouse.GetPosition(scroll).Y;
        double edge = Math.Min(46, scroll.ActualHeight / 5);
        double distance = y < edge ? y - edge : y > scroll.ActualHeight - edge ? y - (scroll.ActualHeight - edge) : 0;
        if (distance == 0) return;
        var target = Math.Clamp(scroll.VerticalOffset + Math.Clamp(distance * .6, -28, 28), 0, scroll.ScrollableHeight);
        if (Math.Abs(target - scroll.VerticalOffset) < .5) return;
        scroll.ScrollToVerticalOffset(target);
        // The next pointer tick also runs when the user holds the handle still at the edge.
        MoveGesture(_touch?.GetTouchPoint(this).Position ?? Mouse.GetPosition(this));
    }

    private void MoveGesture(Point position)
    {
        if (_gesture is not { } drag || _draft == null) return;
        Vector delta = position - drag.Start;
        if (Math.Abs(delta.X) < 2 && Math.Abs(delta.Y) < 2 && Same(_draft, drag.Before)) return;
        if (_measuredWidth < NarrowLimit && !drag.Resize)
        {
            var others = drag.InitialSlots.Where(pair => pair.Key != drag.Card)
                .OrderBy(pair => pair.Value.Top).ToList();
            int index = others.FindIndex(pair => position.Y < pair.Value.Top + pair.Value.Height / 2);
            var order = others.Select(pair => pair.Key).ToList();
            order.Insert(index < 0 ? order.Count : index, drag.Card);
            SaveOrder(order);
        }
        else
        {
            ApplyDelta(drag.Card, drag.Slot, delta, drag.Resize);
        }
        InvalidateMeasure();
    }

    private void ApplyDelta(FrameworkElement card, Rect rect, Vector delta, bool resize)
    {
        if (_draft == null) return;
        double width = Math.Max(1, _measuredWidth);
        string key = _key(card);
        var prior = GetPosition(card);
        if (width < NarrowLimit)
        {
            if (resize)
                _draft[key] = prior with { NarrowHeight = Math.Clamp(rect.Height + delta.Y, MinimumHeight, 3200) };
            return;
        }
        double w = resize ? Math.Clamp(rect.Width + delta.X, Math.Min(MinimumWidth, width), Math.Max(MinimumWidth, width - rect.Left)) : rect.Width;
        double h = resize ? Math.Clamp(rect.Height + delta.Y, MinimumHeight, 3200) : rect.Height;
        double x = resize ? rect.Left : Math.Clamp(rect.Left + delta.X, 0, Math.Max(0, width - w));
        double y = resize ? rect.Top : Math.Clamp(rect.Top + delta.Y, 0, 16000);
        _draft[key] = prior with { Left = x / width, Width = w / width, Top = y, Height = h, HasGeometry = true };
    }

    private PreviewCardBounds GetPosition(FrameworkElement card) =>
        _draft!.TryGetValue(_key(card), out var value)
            ? value : new(0, 0, 1, MinimumHeight, HasGeometry: false);

    private void SaveOrder(List<FrameworkElement> cards)
    {
        for (int index = 0; index < cards.Count; index++)
        {
            var card = cards[index];
            _draft![_key(card)] = GetPosition(card) with { NarrowOrder = index };
        }
    }

    private static bool Same(Dictionary<string, PreviewCardBounds> a, Dictionary<string, PreviewCardBounds> b) =>
        a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out var other) && pair.Value == other);

    private void CompleteGesture()
    {
        if (_gesture is not { } drag || _draft == null) return;
        _gesture = null;
        ReleasePointer();
        if (Same(_draft, drag.Before)) return;
        PushUndo(drag.Before);
        PersistDraft();
    }

    private void CancelGesture()
    {
        if (_gesture == null) return;
        _draft = _gesture.Before;
        _gesture = null;
        ReleasePointer();
        InvalidateMeasure();
    }

    private void ReleasePointer()
    {
        _edgeScroll.Stop();
        _scrollHost = null;
        var touch = _touch;
        _touch = null;
        if (touch?.Captured == this) touch.Capture(null);
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    private void MouseDownOnBoard(object sender, MouseButtonEventArgs e)
    {
        if (_touch != null || !BeginGesture(e.GetPosition(this))) return;
        if (!CaptureMouse()) CancelGesture();
        e.Handled = true;
    }

    private void MouseMovedOnBoard(object sender, MouseEventArgs e)
    {
        if (_gesture == null || _touch != null) return;
        if (e.LeftButton != MouseButtonState.Pressed) CancelGesture();
        else MoveGesture(e.GetPosition(this));
        e.Handled = true;
    }

    private void MouseUpOnBoard(object sender, MouseButtonEventArgs e)
    {
        if (_gesture == null || _touch != null) return;
        CompleteGesture();
        e.Handled = true;
    }

    private void TouchDownOnBoard(object? sender, TouchEventArgs e)
    {
        if (_touch != null || !BeginGesture(e.GetTouchPoint(this).Position)) return;
        _touch = e.TouchDevice;
        if (!_touch.Capture(this)) CancelGesture();
        e.Handled = true;
    }

    private void TouchMovedOnBoard(object? sender, TouchEventArgs e)
    {
        if (_gesture == null || _touch != e.TouchDevice) return;
        MoveGesture(e.GetTouchPoint(this).Position);
        e.Handled = true;
    }

    private void TouchUpOnBoard(object? sender, TouchEventArgs e)
    {
        if (_gesture == null || _touch != e.TouchDevice) return;
        CompleteGesture();
        e.Handled = true;
    }

    internal void Step(int horizontal, int vertical, bool resize, bool fine = false, bool debounce = false)
    {
        if (_selected == null || _draft == null || !_slots.TryGetValue(_selected, out var rect)) return;
        var before = Copy(_draft);
        if (_measuredWidth < NarrowLimit && !resize)
        {
            if (vertical == 0) return;
            var order = ReadingOrder(_slots).ToList();
            int index = order.IndexOf(_selected);
            int target = Math.Clamp(index + vertical, 0, order.Count - 1);
            if (index == target) return;
            order.RemoveAt(index);
            order.Insert(target, _selected);
            SaveOrder(order);
        }
        else
        {
            int scale = fine ? 1 : 12;
            ApplyDelta(_selected, rect, new Vector(horizontal * scale, vertical * scale), resize);
        }
        if (Same(before, _draft)) return;
        PushUndo(before);
        if (debounce)
        {
            _keyboardSave.Stop();
            _keyboardSave.Start();
            EditorChanged?.Invoke();
        }
        else PersistDraft();
        InvalidateMeasure();
    }

    private void KeyOnBoard(object sender, KeyEventArgs e)
    {
        if (!Editing) return;
        if (e.Key == Key.Escape)
        {
            if (_gesture != null) CancelGesture();
            else FinishEdit();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Undo();
            e.Handled = true;
            return;
        }
        if (e.Key is Key.Enter or Key.Space) { e.Handled = true; return; }
        var (x, y) = e.Key switch
        {
            Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), Key.Down => (0, 1), _ => (0, 0)
        };
        if (x == 0 && y == 0) return;
        if (FlowDirection == FlowDirection.RightToLeft) x = -x;
        Step(x, y, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), Keyboard.Modifiers.HasFlag(ModifierKeys.Control), debounce: true);
        e.Handled = true;
    }

    private void RefreshGuides()
    {
        if (!Editing || !IsLoaded || _guides != null) return;
        _layer = AdornerLayer.GetAdornerLayer(this);
        if (_layer == null) return;
        _guides = new PreviewCardGuides(this) { IsHitTestVisible = false };
        _layer.Add(_guides);
    }

    private void RemoveGuides()
    {
        if (_guides != null) _layer?.Remove(_guides);
        _guides = null;
        _layer = null;
    }

    private sealed class PreviewCardGuides(PreviewCardBoard board) : Adorner(board)
    {
        protected override void OnRender(DrawingContext drawing)
        {
            var accent = SystemParameters.HighContrast ? SystemColors.HighlightBrush
                : board.TryFindResource("AccentBrush") as Brush ?? SystemColors.HighlightBrush;
            var ink = SystemParameters.HighContrast ? SystemColors.HighlightTextBrush
                : board.TryFindResource("TextPrimaryBrush") as Brush ?? SystemColors.ControlTextBrush;
            var surface = SystemParameters.HighContrast ? SystemColors.HighlightBrush
                : board.TryFindResource("PanelBrush") as Brush ?? SystemColors.ControlBrush;
            foreach (var (card, slot) in board._slots.OrderBy(pair => ReferenceEquals(board._selected, pair.Key)))
            {
                if (slot.Width < Grip || slot.Height < Grip) continue;
                bool selected = ReferenceEquals(board._selected, card);
                var frame = new Pen(accent, selected ? 2.5 : 1) { DashStyle = selected ? DashStyles.Solid : DashStyles.Dash };
                var inner = new Rect(slot.Left + 2, slot.Top + 2, slot.Width - 4, slot.Height - 4);
                drawing.DrawRoundedRectangle(null, frame, inner, 6, 6);
                var grip = new Rect(inner.Right - Grip, inner.Bottom - Grip, Grip, Grip);
                drawing.DrawRoundedRectangle(surface, frame, grip, 4, 4);
                var stroke = new Pen(ink, 1.5);
                for (int offset = 0; offset <= 8; offset += 4)
                    drawing.DrawLine(stroke, new Point(grip.Left + 6 + offset, grip.Bottom - 6),
                        new Point(grip.Right - 6, grip.Top + 6 + offset));
            }
        }
    }
}
