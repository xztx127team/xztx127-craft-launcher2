using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private string? _loadedTitleBarImagePath;
    private BitmapSource? _loadedTitleBarImage;
    private DateTime _loadedTitleBarImageWriteTime;
    private long _loadedTitleBarImageLength;
    private TitleBarAppearance? _titleBarPreview;

    private void InitializeTitleBarAppearance()
    {
        // WPF fixes the per-pixel surface when its HWND is created. Configure before any interop service attaches.
        if (ConfigService.Config.TitleBarBackground == TitleBarBackgroundMode.Desktop)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
        }
        ThemeService.AppearanceChanged += RefreshTitleBarAppearance;
        Loaded += (_, _) => RefreshTitleBarAppearance();
        Closed += (_, _) => ThemeService.AppearanceChanged -= RefreshTitleBarAppearance;
        RefreshTitleBarAppearance();
    }

    internal void PreviewTitleBarAppearance(TitleBarAppearance appearance)
    {
        _titleBarPreview = appearance;
        RefreshTitleBarAppearance();
    }

    public void EndTitleBarPreview()
    {
        _titleBarPreview = null;
        RefreshTitleBarAppearance();
    }

    public void RefreshTitleBarAppearance()
    {
        if (CustomTitleBar == null) return;
        var appearance = _titleBarPreview ?? TitleBarAppearance.Read(ConfigService.Config);
        var mode = appearance.Background;
        var colorText = appearance.Color;
        var side = (TryFindResource("SideBrush") as SolidColorBrush)?.Color ?? Colors.Black;
        side.A = 255;
        TitleBarText.TextAlignment = appearance.CenterTitle ? TextAlignment.Center
            : FlowDirection == FlowDirection.RightToLeft ? TextAlignment.Right : TextAlignment.Left;
        TitleBarIconImage.Visibility = appearance.ShowIcon ? Visibility.Visible : Visibility.Collapsed;
        CaptionTouchpadLabel.Visibility = appearance.CompactTools ? Visibility.Collapsed : Visibility.Visible;
        TitleBarImageTint.Opacity = mode == TitleBarBackgroundMode.Image ? appearance.ImageTint / 100d : 0;
        TitleBarImageTint.Background = new SolidColorBrush(side);
        var desktop = mode == TitleBarBackgroundMode.Desktop && AllowsTransparency;
        if (AllowsTransparency)
        {
            Background = Brushes.Transparent;
            // Only the caption exposes other windows. Content remains opaque, including space between cards.
            TitleBarContentBase.Background = new SolidColorBrush(side);
            TitleBarContentBase.Visibility = Visibility.Visible;
        }
        else TitleBarContentBase.Visibility = Visibility.Collapsed;
        Grid.SetRow(CustomBackgroundSurface, desktop ? 1 : 0);
        Grid.SetRowSpan(CustomBackgroundSurface, desktop ? 1 : 2);
        if (mode == TitleBarBackgroundMode.Theme)
            CustomTitleBar.SetResourceReference(Border.BackgroundProperty, "SideBrush");
        else if (mode == TitleBarBackgroundMode.Solid)
            CustomTitleBar.Background = new SolidColorBrush(ParseTitleColor(colorText, side));
        else if (mode == TitleBarBackgroundMode.Image && LoadTitleBarImage(appearance.ImagePath) is { } image)
            CustomTitleBar.Background = new ImageBrush(image)
            {
                Stretch = Stretch.UniformToFill,
                AlignmentY = appearance.ImageFocus switch
                {
                    TitleBarImageFocus.Top => AlignmentY.Top,
                    TitleBarImageFocus.Bottom => AlignmentY.Bottom,
                    _ => AlignmentY.Center
                }
            };
        else if (mode == TitleBarBackgroundMode.Image)
            CustomTitleBar.Background = new SolidColorBrush(side);
        else
        {
            // A nonzero alpha preserves the native titlebar hit test on a layered window.
            side.A = (byte)Math.Max(1, Math.Round(255d * appearance.Opacity / 100));
            CustomTitleBar.Background = new SolidColorBrush(side);
        }
        TitleBarLauncherBase.Background = new SolidColorBrush(ParseTitleColor(colorText, side) with { A = 255 });
        TitleBarLauncherBase.Visibility = !desktop && (AllowsTransparency || mode != TitleBarBackgroundMode.Theme) ? Visibility.Visible : Visibility.Collapsed;
        if (AllowsTransparency)
            ThemeService.ApplyGlobalOpacityToWindow(this);
    }

    private static Color ParseTitleColor(string? value, Color fallback)
    {
        try { return (Color)ColorConverter.ConvertFromString(value ?? "")!; }
        catch { return fallback; }
    }

    private BitmapSource? LoadTitleBarImage(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            var file = new FileInfo(path);
            if (_loadedTitleBarImage != null && string.Equals(path, _loadedTitleBarImagePath, StringComparison.OrdinalIgnoreCase)
                && _loadedTitleBarImageWriteTime == file.LastWriteTimeUtc && _loadedTitleBarImageLength == file.Length)
                return _loadedTitleBarImage;
            using var stream = File.OpenRead(path);
            var bitmap = new BitmapImage();
            bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.DecodePixelWidth = 1600;
            bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze();
            _loadedTitleBarImage = bitmap;
            _loadedTitleBarImagePath = path;
            _loadedTitleBarImageWriteTime = file.LastWriteTimeUtc;
            _loadedTitleBarImageLength = file.Length;
            return _loadedTitleBarImage;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.IO.FileFormatException or ArgumentException)
        { return null; }
    }
}
