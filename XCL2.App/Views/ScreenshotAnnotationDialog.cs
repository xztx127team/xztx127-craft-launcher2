using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal sealed class ScreenshotAnnotationDialog : OverlayDialogControl
{
    private readonly Canvas _canvas = new() { Background = Brushes.Transparent, ClipToBounds = true, Cursor = Cursors.Cross };
    private readonly Grid _frame = new() { Width = 640, Height = 360, FlowDirection = FlowDirection.LeftToRight };
    private readonly Image _reference = new() { Stretch = Stretch.Fill };
    private readonly ComboBox _mode = new() { MinWidth = 100, Margin = new Thickness(0, 0, 6, 4) };
    private readonly TextBlock _status = new() { Margin = new Thickness(0, 6, 0, 8), TextWrapping = TextWrapping.Wrap };
    private readonly Button _undo;
    private readonly Button _clear;
    private readonly List<ScreenshotAnnotation>[] _layers;
    private readonly List<(int Layer, List<ScreenshotAnnotation> Before)> _changes = new();
    private readonly ScreenshotAnnotation[][] _initial;
    private readonly string[] _originalText;
    private Point? _start;
    private Rectangle? _draft;
    private bool _closed;

    internal string Masks => SerializeLayer(0);
    internal string Highlights => SerializeLayer(1);
    internal string Points => SerializeLayer(2);

    internal ScreenshotAnnotationDialog(string masks, string highlights, string points, Size referenceSize)
    {
        // Each layer uses the capture's original coordinates, before crop, rotation and resize.
        _layers = new[]
        {
            ScreenshotAnnotation.Parse(masks, true, Loc.T("Str_Capture_MaskType", "遮挡区域")).ToList(),
            ScreenshotAnnotation.Parse(highlights, true, Loc.T("Str_Capture_HighlightType", "高亮区域")).ToList(),
            ScreenshotAnnotation.Parse(points, false, Loc.T("Str_Capture_PointType", "编号标记")).ToList()
        };
        _initial = _layers.Select(layer => layer.ToArray()).ToArray();
        _originalText = new[] { masks, highlights, points };
        var owner = Application.Current.MainWindow;
        Width = Math.Clamp((owner?.ActualWidth ?? 860) - 80, 320, 800);
        Height = Math.Clamp((owner?.ActualHeight ?? 680) - 72, 280, 600);
        SetAspect(referenceSize.Width, referenceSize.Height);
        var root = new Grid { Margin = new Thickness(16) };
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            root.RowDefinitions.Add(new() { Height = height });
        root.Children.Add(new TextBlock { Text = Loc.T("Str_Capture_Annotate", "截图标注"), FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        var tools = new WrapPanel();
        Grid.SetRow(tools, 1); root.Children.Add(tools);
        _mode.ItemsSource = new[] { Loc.T("Str_Capture_Mask", "黑块遮挡"), Loc.T("Str_Capture_Highlight", "黄色高亮"), Loc.T("Str_Capture_PointType", "编号标记") };
        _mode.SelectedIndex = 0;
        tools.Children.Add(_mode);
        var browse = Button(Loc.T("Str_Capture_Reference", "选择参考图片…"));
        browse.ToolTip = Loc.T("Str_Capture_ReferenceTip", "从本机打开一张与捕获范围相同的图片，用作定位参考。");
        browse.Click += async (_, _) =>
        {
            var chooser = new Microsoft.Win32.OpenFileDialog { Title = Loc.T("Str_Capture_PickReference", "选择参考图片"), Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff" };
            if (chooser.ShowDialog(owner) != true) return;
            browse.IsEnabled = false;
            try
            {
                var preview = await Task.Run(() => CaptureImagePreview.Read(chooser.FileName, 1200, 1200));
                if (_closed) return;
                _reference.Source = preview;
                SetAspect(preview.PixelWidth, preview.PixelHeight);
                Redraw();
            }
            catch (Exception ex) { if (!_closed) _status.Text = Loc.T("Str_Capture_ReferenceError", "无法读取参考图片：") + ex.Message; }
            finally { browse.IsEnabled = true; }
        };
        tools.Children.Add(browse);
        _undo = Button(Loc.T("Str_Legacy_5743a6a193da56c4", "撤销"));
        _undo.ToolTip = "Ctrl+Z";
        _undo.Click += (_, _) => Undo();
        tools.Children.Add(_undo);
        _clear = Button(Loc.T("Str_Capture_ClearType", "清除此类"));
        _clear.Click += (_, _) =>
        {
            var index = _mode.SelectedIndex;
            if (_layers[index].Count == 0) return;
            Remember(index); _layers[index].Clear(); Redraw();
        };
        tools.Children.Add(_clear);
        var surround = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(4), Margin = new Thickness(0, 4, 0, 0) };
        surround.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        surround.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
        _frame.SetResourceReference(Panel.BackgroundProperty, "SideBrush");
        _frame.Children.Add(_reference); _frame.Children.Add(_canvas);
        surround.Child = new Viewbox { Child = _frame, Stretch = Stretch.Uniform };
        Grid.SetRow(surround, 2); root.Children.Add(surround);
        Grid.SetRow(_status, 3); root.Children.Add(_status);
        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = Button(Loc.T("Str_Preview_Cancel", "取消")); cancel.Click += (_, _) => CloseWith(false);
        var apply = Button(Loc.T("Str_Capture_ApplyAnnotations", "应用到截图设置")); apply.Click += (_, _) => CloseWith(true);
        footer.Children.Add(cancel); footer.Children.Add(apply);
        Grid.SetRow(footer, 4); root.Children.Add(footer);
        Content = root;
        _mode.SelectionChanged += (_, _) => { CancelDrag(); Redraw(); };
        _canvas.MouseLeftButtonDown += (_, e) =>
        {
            var point = Clamp(e.GetPosition(_canvas));
            var index = _mode.SelectedIndex;
            if (_layers[index].Count >= 64) { _status.Text = Loc.T("Str_Capture_LayerLimit", "每类最多 64 项。先撤销或清除此类，再添加新标注。"); return; }
            if (index == 2)
            {
                Remember(index);
                _layers[index].Add(new ScreenshotAnnotation(point.X / _frame.Width, point.Y / _frame.Height, 0, 0));
                Redraw();
            }
            else if (_canvas.CaptureMouse())
            {
                _start = point;
                _draft = Box(index);
                _canvas.Children.Add(_draft);
                Place(_draft, point, point);
            }
        };
        _canvas.MouseMove += (_, e) =>
        {
            if (_start is { } start && _draft != null) Place(_draft, start, Clamp(e.GetPosition(_canvas)));
        };
        _canvas.MouseLeftButtonUp += (_, e) =>
        {
            if (_start is not { } start) return;
            var end = Clamp(e.GetPosition(_canvas));
            var index = _mode.SelectedIndex;
            CancelDrag();
            if (Math.Abs(start.X - end.X) < 2 || Math.Abs(start.Y - end.Y) < 2) return;
            Remember(index);
            _layers[index].Add(new ScreenshotAnnotation(Math.Min(start.X, end.X) / _frame.Width,
                Math.Min(start.Y, end.Y) / _frame.Height, Math.Abs(end.X - start.X) / _frame.Width,
                Math.Abs(end.Y - start.Y) / _frame.Height));
            Redraw();
        };
        _canvas.MouseRightButtonUp += (_, e) =>
        {
            var index = _mode.SelectedIndex;
            var point = Clamp(e.GetPosition(_canvas));
            var current = _layers[index];
            int hit = current.FindLastIndex(a =>
            {
                double x = a.X * _frame.Width, y = a.Y * _frame.Height;
                if (index == 2) return Math.Abs(point.X - x) <= 10 && Math.Abs(point.Y - y) <= 10;
                return point.X >= x && point.Y >= y && point.X <= x + a.Width * _frame.Width && point.Y <= y + a.Height * _frame.Height;
            });
            if (hit < 0) return;
            Remember(index); current.RemoveAt(hit); Redraw(); e.Handled = true;
        };
        _canvas.LostMouseCapture += (_, _) => CancelDrag();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Z && (Keyboard.Modifiers & ModifierKeys.Control) != 0) { Undo(); e.Handled = true; }
        };
        OverlayClosed += (_, _) => { _closed = true; CancelDrag(); _reference.Source = null; };
        Redraw();
    }

    private static Button Button(string text) => new() { Content = text, Margin = new Thickness(0, 0, 6, 4), Padding = new Thickness(8, 4, 8, 4) };

    private void SetAspect(double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        double scale = Math.Min(640d / width, 480d / height);
        _frame.Width = Math.Max(1, width * scale);
        _frame.Height = Math.Max(1, height * scale);
    }

    private void Remember(int index)
    {
        if (_changes.Count == 64) _changes.RemoveAt(0);
        _changes.Add((index, _layers[index].ToList()));
    }
    private void Undo()
    {
        CancelDrag();
        if (_changes.Count == 0) return;
        var change = _changes[^1];
        _changes.RemoveAt(_changes.Count - 1);
        _layers[change.Layer] = change.Before;
        Redraw();
    }
    private void CancelDrag()
    {
        _start = null;
        if (_draft != null) { _canvas.Children.Remove(_draft); _draft = null; }
        if (_canvas.IsMouseCaptured) _canvas.ReleaseMouseCapture();
    }
    private Point Clamp(Point point) => new(Math.Clamp(point.X, 0, _frame.Width), Math.Clamp(point.Y, 0, _frame.Height));

    private static Rectangle Box(int layer) => new()
    {
        StrokeThickness = 2, Stroke = layer == 0 ? Brushes.White : Brushes.Gold,
        Fill = layer == 0 ? Brushes.Black : Brushes.Transparent, IsHitTestVisible = false
    };
    private static void Place(Rectangle box, Point a, Point b)
    {
        Canvas.SetLeft(box, Math.Min(a.X, b.X));
        Canvas.SetTop(box, Math.Min(a.Y, b.Y));
        box.Width = Math.Abs(b.X - a.X); box.Height = Math.Abs(b.Y - a.Y);
    }
    private void Redraw()
    {
        _canvas.Children.Clear();
        for (int layer = 0; layer < _layers.Length; layer++)
        {
            int number = 0;
            foreach (var region in _layers[layer])
            {
                number++;
                var point = new Point(region.X * _frame.Width, region.Y * _frame.Height);
                if (layer < 2)
                {
                    var box = Box(layer);
                    Place(box, point, new Point(point.X + region.Width * _frame.Width, point.Y + region.Height * _frame.Height));
                    _canvas.Children.Add(box);
                }
                else
                {
                    var marker = new Border { Background = Brushes.DarkBlue, CornerRadius = new CornerRadius(9), MinWidth = 18, Height = 18,
                        Child = new TextBlock { Text = number.ToString(CultureInfo.InvariantCulture), Foreground = Brushes.White,
                            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 11 } };
                    Canvas.SetLeft(marker, point.X - 9); Canvas.SetTop(marker, point.Y - 9); _canvas.Children.Add(marker);
                }
            }
        }
        _undo.IsEnabled = _changes.Count > 0;
        _clear.IsEnabled = _layers[_mode.SelectedIndex].Count > 0;
        _status.Text = (_mode.SelectedIndex == 2 ? Loc.T("Str_Capture_AddPoint", "点击添加编号，右键点击已有编号可删除。") : Loc.T("Str_Capture_AddBox", "拖动绘制矩形，右键点击可移除当前类型的标注。"))
            + Loc.F("Str_Capture_LayerCount", "  遮挡 {0}，高亮 {1}，编号 {2}。", _layers[0].Count, _layers[1].Count, _layers[2].Count);
    }

    private string SerializeLayer(int layer)
    {
        if (_layers[layer].SequenceEqual(_initial[layer])) return _originalText[layer];
        static decimal P(double fraction, bool upper = false)
        {
            decimal scaled = (decimal)fraction * 100_000_000m;
            return Math.Clamp((upper ? decimal.Ceiling(scaled) : decimal.Floor(scaled)) / 1_000_000m, 0m, 100m);
        }
        static string F(decimal value) => value.ToString("0.######", CultureInfo.InvariantCulture);
        return string.Join(";", _layers[layer].Select(a =>
        {
            decimal x = P(a.X), y = P(a.Y);
            if (layer == 2) return string.Join(",", F(x), F(y));
            // Round rectangle edges outwards so exporting cannot expose an originally covered edge.
            x = Math.Min(x, 99.999999m);
            y = Math.Min(y, 99.999999m);
            decimal w = Math.Max(.000001m, P(a.X + a.Width, true) - x);
            decimal h = Math.Max(.000001m, P(a.Y + a.Height, true) - y);
            return string.Join(",", F(x), F(y), F(w), F(h));
        }));
    }
}
