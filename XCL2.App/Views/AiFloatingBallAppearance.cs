using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal static class AiFloatingBallAppearance
{
    private static readonly ConditionalWeakTable<Button, AppearanceState> Appearances = new();

    private sealed class AppearanceState
    {
        private readonly Button _button;
        private AiFloatingBetaSettings? _settings;
        private double _size;
        private bool _subscribed;
        internal AppearanceState(Button button)
        {
            _button = button;
            button.Loaded += (_, _) => { Subscribe(); Refresh(); };
            button.Unloaded += (_, _) => { if (_subscribed) ThemeService.AppearanceChanged -= Refresh; _subscribed = false; };
        }
        internal void Update(AiFloatingBetaSettings settings, double size)
        { _settings = settings; _size = size; if (_button.IsLoaded) Subscribe(); Refresh(); }
        internal void Stop()
        {
            _settings = null;
            if (_subscribed) ThemeService.AppearanceChanged -= Refresh;
            _subscribed = false;
        }
        private void Subscribe()
        { if (_subscribed) return; ThemeService.AppearanceChanged += Refresh; _subscribed = true; }
        private void Refresh()
        {
            if (_settings == null || _button.Dispatcher.HasShutdownStarted) return;
            if (!_button.Dispatcher.CheckAccess()) { _ = _button.Dispatcher.BeginInvoke(new Action(Refresh)); return; }
            ApplyCore(_button, _settings, _size);
        }
    }
    internal static bool TryColor(string? text, out Color color)
    {
        color = Colors.DodgerBlue;
        try
        {
            if (string.IsNullOrWhiteSpace(text) || !text.Trim().StartsWith('#') || text.Trim().Length is not (7 or 9)) return false;
            color = (Color)ColorConverter.ConvertFromString(text.Trim());
            return color.A >= 64;
        }
        catch (FormatException) { return false; }
        catch (NotSupportedException) { return false; }
    }

    internal static BitmapImage? ReadImage(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        using var stream = File.OpenRead(path);
        if (stream.Length > 10 * 1024 * 1024) throw new InvalidDataException(XCL2.App.Services.Loc.T("Str_Legacy_a838a1c47d411bc4", "图片不能超过 10 MB。"));
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        if (decoder.Frames.Count == 0) throw new InvalidDataException(XCL2.App.Services.Loc.T("Str_Legacy_a87c622e318618b6", "图片没有可显示的画面。"));
        var portrait = decoder.Frames[0].PixelHeight > decoder.Frames[0].PixelWidth;
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        if (portrait) image.DecodePixelHeight = 128;
        else image.DecodePixelWidth = 128;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    internal static void Apply(Button button, AiFloatingBetaSettings settings, double size)
        => Appearances.GetValue(button, static item => new AppearanceState(item)).Update(settings, size);

    internal static void StopApplying(Button button)
    {
        if (Appearances.TryGetValue(button, out var state)) state.Stop();
    }

    private static void ApplyCore(Button button, AiFloatingBetaSettings settings, double size)
    {
        if (!TryColor(settings.Color, out var color)) color = Color.FromRgb(59, 130, 246);
        static uint Rgb(Color value) => (uint)(value.R << 16 | value.G << 8 | value.B);
        static Brush BrushFor(uint value)
        { var brush = new SolidColorBrush(Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value)); brush.Freeze(); return brush; }
        var surface = (button.TryFindResource("PopupSurfaceBrush") as SolidColorBrush)?.Color ?? SystemColors.WindowColor;
        var palette = AiFloatingColorPolicy.Resolve(Rgb(color), color.A, settings.Style == AiFloatingBallStyle.Outline, Rgb(surface));
        var radius = settings.Style == AiFloatingBallStyle.RoundedSquare ? size * .24 : size / 2;
        var border = new FrameworkElementFactory(typeof(Border));
        border.Name = "BallBorder";
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        border.SetValue(Border.BackgroundProperty, BrushFor(palette.Background));
        border.SetValue(Border.BorderBrushProperty, BrushFor(palette.Border));
        if (SystemParameters.HighContrast)
        {
            border.SetResourceReference(Border.BackgroundProperty, SystemColors.WindowBrushKey);
            border.SetResourceReference(Border.BorderBrushProperty, SystemColors.WindowTextBrushKey);
        }
        border.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        presenter.SetBinding(TextElement.ForegroundProperty, new Binding(nameof(Control.Foreground)) { RelativeSource = RelativeSource.TemplatedParent });
        border.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(3), "BallBorder"));
        template.Triggers.Add(hover);
        var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(4), "BallBorder"));
        template.Triggers.Add(pressed);
        button.Template = template;
        button.Width = button.Height = size;
        button.Padding = new Thickness(0);
        if (SystemParameters.HighContrast) button.SetResourceReference(Control.ForegroundProperty, SystemColors.WindowTextBrushKey);
        else button.Foreground = BrushFor(palette.Foreground);
        button.ToolTip = !settings.Enabled
            ? Loc.T("Str_Legacy_ac2b3d7e3e345582", "点击打开 AI 菜单；右键可配置悬浮球样式、颜色和 Beta 聊天窗口。")
            : settings.Scope == AiFloatingBallScope.Desktop && settings.LockDesktopPosition
            ? Loc.T("Str_Legacy_920ab73b67b0289c", "打开聊天悬浮窗")
            : settings.Scope == AiFloatingBallScope.Desktop
            ? XCL2.App.Services.Loc.T("Str_Legacy_cf3f4cf6650218ee", "点击打开 AI助手聊天；按住左键拖动位置。右键可搜索、切换模型，设置颜色和置顶，或关闭悬浮球。")
            : XCL2.App.Services.Loc.T("Str_Legacy_8ad29bfef728fe02", "点击打开 AI助手聊天；右键可搜索、切换模型，设置颜色和样式，或切换为桌面悬浮球。");
        ToolTipService.SetShowDuration(button, 12000);
        System.Windows.Automation.AutomationProperties.SetName(button, XCL2.App.Services.Loc.T("Str_Legacy_e67e4c4c274b3e87", "AI助手"));
        BitmapImage? image = null;
        try { image = ReadImage(settings.ImagePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException or System.Security.SecurityException)
        { /* A removed/broken custom asset falls back to a usable AI label. */ }
        if (image == null)
        {
            var label = new TextBlock { Text = "AI", FontSize = size * .32, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.NoWrap };
            label.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(Control.Foreground)) { Source = button });
            button.Content = new Viewbox
            {
                Width = size * .75, Height = size * .44, Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly, IsHitTestVisible = false,
                Child = label
            };
            return;
        }
        var imageSize = size - 8;
        button.Content = new Image { Source = image, Width = imageSize, Height = imageSize, Stretch = Stretch.UniformToFill,
            Clip = new RectangleGeometry(new Rect(0, 0, imageSize, imageSize), Math.Max(1, radius - 4), Math.Max(1, radius - 4)),
            IsHitTestVisible = false };
    }
}
