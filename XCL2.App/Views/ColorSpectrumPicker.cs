using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>A vector colour field; dragging does not allocate a bitmap or re-theme the window.</summary>
public sealed class ColorSpectrumPicker : UserControl
{
    public static readonly DependencyProperty SelectedColorProperty = DependencyProperty.Register(
        nameof(SelectedColor), typeof(Color), typeof(ColorSpectrumPicker),
        new FrameworkPropertyMetadata(Color.FromRgb(76, 154, 255), FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (owner, _) => ((ColorSpectrumPicker)owner).Synchronize()));
    public Color SelectedColor { get => (Color)GetValue(SelectedColorProperty); set => SetValue(SelectedColorProperty, value); }
    public event EventHandler? ColorChanged;
    public event EventHandler? ColorCommitted;
    private readonly SpectrumField _field;
    private readonly Slider _hue;
    private bool _synchronizing;
    private bool _userEditPending;

    public ColorSpectrumPicker()
    {
        FlowDirection = FlowDirection.LeftToRight;
        var panel = new StackPanel();
        _field = new SpectrumField { Height = 160, MinWidth = 160, Focusable = true, Cursor = Cursors.Cross };
        _field.SetResourceReference(AutomationProperties.NameProperty, "Str_Color_Field");
        _field.Changed += UpdateColor;
        _field.Committed += (_, _) => CommitSelection();
        panel.Children.Add(_field);
        _hue = new Slider { Minimum = 0, Maximum = 359.99, SmallChange = 1, LargeChange = 15, Margin = new Thickness(0, 10, 0, 4) };
        var rainbow = new LinearGradientBrush();
        foreach (var (color, offset) in new[] { (Colors.Red, 0d), (Colors.Yellow, 1d/6), (Colors.Lime, 2d/6),
                     (Colors.Cyan, .5), (Colors.Blue, 4d/6), (Colors.Magenta, 5d/6), (Colors.Red, 1d) })
            rainbow.GradientStops.Add(new GradientStop(color, offset));
        rainbow.Freeze();
        _hue.Background = rainbow;
        _hue.SetResourceReference(AutomationProperties.NameProperty, "Str_Color_Hue");
        _hue.ValueChanged += (_, _) => { if (!_synchronizing) { _field.Hue = _hue.Value; UpdateColor(); } };
        _hue.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => CommitSelection()));
        _hue.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) => CommitSelection()), true);
        _hue.KeyUp += (_, _) => CommitSelection();
        panel.Children.Add(_hue);
        Content = panel;
        Synchronize();
    }

    private void Synchronize()
    {
        if (_synchronizing || _field == null) return;
        _userEditPending = false;
        var hsv = ColorSelectionMath.ToHsv(SelectedColor.R, SelectedColor.G, SelectedColor.B);
        _synchronizing = true;
        try
        {
            // Keep the chosen hue when moving through black/grey.
            if (hsv.Saturation > 0) _hue.Value = hsv.Hue;
            _field.Hue = _hue.Value;
            _field.Saturation = hsv.Saturation;
            _field.Value = hsv.Value;
            _field.InvalidateVisual();
        }
        finally { _synchronizing = false; }
    }

    private void UpdateColor()
    {
        var (r, g, b) = ColorSelectionMath.FromHsv(_field.Hue, _field.Saturation, _field.Value);
        var nextColor = Color.FromRgb(r, g, b);
        _field.InvalidateVisual();
        if (SelectedColor == nextColor) return;
        _userEditPending = true;
        _synchronizing = true;
        try { SetCurrentValue(SelectedColorProperty, nextColor); }
        finally { _synchronizing = false; }
        _field.InvalidateVisual();
        ColorChanged?.Invoke(this, EventArgs.Empty);
    }

    private void CommitSelection()
    {
        if (!_userEditPending) return;
        _userEditPending = false;
        ColorCommitted?.Invoke(this, EventArgs.Empty);
    }

    private sealed class SpectrumField : FrameworkElement
    {
        private static readonly LinearGradientBrush WhiteOverlay = FreezeGradient(Colors.White, Colors.Transparent, 0);
        private static readonly LinearGradientBrush BlackOverlay = FreezeGradient(Colors.Transparent, Colors.Black, 90);
        private static readonly Pen OuterCursor = FreezePen(Brushes.Black, 3);
        private static readonly Pen InnerCursor = FreezePen(Brushes.White, 1.5);
        private static readonly Pen FocusBorder = FreezePen(Brushes.White, 2);
        private readonly SolidColorBrush _hueBrush = new();
        public double Hue, Saturation, Value;

        private static LinearGradientBrush FreezeGradient(Color start, Color end, double angle)
        {
            var brush = new LinearGradientBrush(start, end, angle);
            brush.Freeze();
            return brush;
        }

        private static Pen FreezePen(Brush brush, double width)
        {
            var pen = new Pen(brush, width);
            pen.Freeze();
            return pen;
        }
        public event Action? Changed;
        public event EventHandler? Committed;
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            var rect = new Rect(RenderSize);
            var (r, g, b) = ColorSelectionMath.FromHsv(Hue, 1, 1);
            _hueBrush.Color = Color.FromRgb(r, g, b);
            dc.DrawRectangle(_hueBrush, null, rect);
            dc.DrawRectangle(WhiteOverlay, null, rect);
            dc.DrawRectangle(BlackOverlay, null, rect);
            var point = new Point(Saturation * ActualWidth, (1 - Value) * ActualHeight);
            dc.DrawEllipse(null, OuterCursor, point, 5, 5);
            dc.DrawEllipse(null, InnerCursor, point, 5, 5);
            if (IsKeyboardFocused) dc.DrawRectangle(null, FocusBorder, rect);
        }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        { base.OnMouseLeftButtonDown(e); Focus(); CaptureMouse(); Select(e.GetPosition(this)); e.Handled = true; }
        protected override void OnMouseMove(MouseEventArgs e)
        { base.OnMouseMove(e); if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) Select(e.GetPosition(this)); }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        { base.OnMouseLeftButtonUp(e); if (IsMouseCaptured) { Select(e.GetPosition(this)); ReleaseMouseCapture(); e.Handled = true; } }
        protected override void OnLostMouseCapture(MouseEventArgs e)
        { base.OnLostMouseCapture(e); Committed?.Invoke(this, EventArgs.Empty); }
        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        { base.OnGotKeyboardFocus(e); InvalidateVisual(); }
        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
        { base.OnLostKeyboardFocus(e); InvalidateVisual(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? .1 : .01;
            switch (e.Key)
            {
                case Key.Left: Saturation -= step; break;
                case Key.Right: Saturation += step; break;
                case Key.Up: Value += step; break;
                case Key.Down: Value -= step; break;
                default: return;
            }
            Saturation = Math.Clamp(Saturation, 0, 1); Value = Math.Clamp(Value, 0, 1);
            Changed?.Invoke(); Committed?.Invoke(this, EventArgs.Empty); e.Handled = true;
        }
        private void Select(Point point)
        {
            if (ActualWidth <= 0 || ActualHeight <= 0) return;
            Saturation = Math.Clamp(point.X / ActualWidth, 0, 1);
            Value = 1 - Math.Clamp(point.Y / ActualHeight, 0, 1);
            Changed?.Invoke();
        }
    }
}
