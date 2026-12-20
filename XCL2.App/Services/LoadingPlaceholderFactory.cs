using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using XCL2.App.Views.Controls;

namespace XCL2.App.Services;

/// <summary>主页面与二级页面共用的轻量加载占位。不要在页面构造函数中复制解码 GIF。</summary>
public static class LoadingPlaceholderFactory
{
    public static UIElement Create(string? detail = null)
    {
        var content = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16)
        };
        content.Children.Add(new LoadingIndicator
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 16)
        });

        var title = new TextBlock
        {
            Text = Loc.T("Str_Ui_LoadingTitle", "正在加载"),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        content.Children.Add(title);

        var subtitle = new TextBlock
        {
            Text = detail ?? Loc.T("Str_Ui_LoadingDetail", "正在准备界面与数据"),
            FontSize = 11,
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 280
        };
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        content.Children.Add(subtitle);

        // Keep the compact design for narrow panes. Only visible controls own clocks.
        var meter = new Border { Height = 3, Width = 144, CornerRadius = new CornerRadius(2),
            ClipToBounds = true, Margin = new Thickness(0,16,0,0) };
        meter.SetResourceReference(Border.BackgroundProperty, "BorderBrush2");
        var sweep = new TranslateTransform();
        var pulse = new Border { Width = 50, HorizontalAlignment = HorizontalAlignment.Left,
            RenderTransform = sweep, CornerRadius = new CornerRadius(2) };
        pulse.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        meter.Child = pulse;
        content.Children.Add(meter);
        AnimateWhileVisible(meter, sweep, TranslateTransform.XProperty, 0, 94, 900);
        var placeholder = new Border
        {
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(10),
            Child = content,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };
        placeholder.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        placeholder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush2");
        return placeholder;
    }

    public static FrameworkElement CreateList(string detail)
    {
        var stack = new StackPanel { Margin = new Thickness(14,18,14,0), MaxWidth = 760 };
        var caption = new TextBlock { Text = detail, FontSize = 14, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4,0,4,14) };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        stack.Children.Add(caption);
        for (int i = 0; i < 6; i++)
        {
            var row = new Grid { Height = 68, Margin = new Thickness(0,0,0,10) };
            Border Shape(double w, double h, double x, double y, string color, double opacity)
            {
                var block = new Border { Height = h, Width = w, Opacity = opacity, Margin = new Thickness(x,y,0,0),
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                    CornerRadius = new CornerRadius(Math.Min(h / 2, 10)) };
                block.SetResourceReference(Border.BackgroundProperty, color);
                row.Children.Add(block);
                return block;
            }
            var surface = new Border { CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1) };
            surface.SetResourceReference(Border.BackgroundProperty, "SideBrush");
            surface.SetResourceReference(Border.BorderBrushProperty, "BorderBrush2");
            row.Children.Add(surface);
            var icon = Shape(42,42,14,13,"AccentBrush",.17);
            Shape(19,19,25.5,24.5,"AccentBrush",.36).RenderTransform = new RotateTransform(45,9.5,9.5);
            Shape(108 + i * 37 % 81,11,70,19,"TextPrimaryBrush",.19);
            Shape(74 + i * 19 % 70,7,70,40,"TextSecondaryBrush",.14);
            var chip = Shape(64,24,0,22,"AccentBrush",.12);
            chip.HorizontalAlignment = HorizontalAlignment.Right;
            chip.Margin = new Thickness(0,22,14,0);
            row.SizeChanged += (_,_) => chip.Visibility = row.ActualWidth > 350 ? Visibility.Visible : Visibility.Collapsed;
            AnimateWhileVisible(row, icon, UIElement.OpacityProperty, .12, .39, 720, i * 90);
            stack.Children.Add(row);
        }
        var clip = new Grid { ClipToBounds = true };
        clip.Children.Add(stack);
        System.Windows.Automation.AutomationProperties.SetName(clip, detail);
        return clip;
    }

    private static void AnimateWhileVisible(FrameworkElement host, DependencyObject target, DependencyProperty property,
        double from, double to, int duration, int delay = 0)
    {
        void Refresh()
        {
            var time = AnimationSettingsService.Duration(duration, AnimationKind.Loading);
            var animation = !host.IsVisible || !host.IsLoaded || time <= TimeSpan.Zero ? null :
                new DoubleAnimation(from, to, time) { BeginTime = TimeSpan.FromMilliseconds(delay),
                    AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
            if (target is UIElement element) element.BeginAnimation(property, animation);
            else if (target is Animatable transform) transform.BeginAnimation(property, animation);
        }
        host.Loaded += (_,_) => { AnimationSettingsService.Changed += Refresh; Refresh(); };
        host.IsVisibleChanged += (_,_) => Refresh();
        host.Unloaded += (_,_) => { AnimationSettingsService.Changed -= Refresh; Refresh(); };
    }
}
