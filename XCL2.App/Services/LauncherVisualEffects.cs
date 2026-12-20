using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using XCL2.App.Views;

namespace XCL2.App.Services;

public static class LauncherVisualEffects
{
    public enum Kind { Rise, Fall, Spin, Pendulum, Orbit, Shake, Breathe, Flip, Skew, Wave, Bounce, Zoom, Confetti, Stars }
    public static IReadOnlyList<(Kind Kind, string Title)> Catalog { get; } = new[]
    {
        (Kind.Rise, "反重力上浮"), (Kind.Fall, "重力下坠"), (Kind.Spin, "旋转舞台"),
        (Kind.Pendulum, "钟摆摇晃"), (Kind.Orbit, "环绕飞行"), (Kind.Shake, "地震模式"),
        (Kind.Breathe, "呼吸缩放"), (Kind.Flip, "镜面翻转"), (Kind.Skew, "果冻倾斜"),
        (Kind.Wave, "海浪漂移"), (Kind.Bounce, "弹跳窗口"), (Kind.Zoom, "远近穿梭"),
        (Kind.Confetti, "彩纸雨"), (Kind.Stars, "星际穿行")
    };
    private static MainWindow? _owner;
    private static Grid? _stage;
    private static TransformGroup? _group;
    private static Transform? _previousTransform;
    private static Point _previousOrigin;
    private static TransformGroup? _appliedTransform;
    private static LauncherParticleLayer? _decoration;
    private static DispatcherTimer? _expiry;
    private static bool _rendering;
    private static double _lastFrame;
    private static readonly Stopwatch Clock = new();
    private static Kind _kind;
    private static bool _manual;
    private static TimeSpan? _duration;
    public const int DefaultDurationSeconds = 5;
    public static bool IsActive => _stage != null;

    public static void Initialize(MainWindow owner)
    {
        if (ReferenceEquals(_owner, owner)) return;
        Stop(); _owner = owner;
        void EmergencyKey(object sender, PreProcessInputEventArgs args)
        {
            if (args.StagingItem.Input is not KeyEventArgs { Key: Key.F1, IsDown: true } key ||
                (!IsActive && !AprilFoolsService.IsActive)) return;
            Stop();
            if (AprilFoolsService.IsActive) AprilFoolsService.DismissForToday();
            key.Handled = true;
        }
        InputManager.Current.PreProcessInput += EmergencyKey;
        owner.Closed += (_, _) =>
        {
            AprilArcade.Close(); Stop(); AprilFoolsService.StateChanged -= UpdateAprilEffect;
            InputManager.Current.PreProcessInput -= EmergencyKey; _owner = null;
        };
        AprilFoolsService.StateChanged += UpdateAprilEffect;
        UpdateAprilEffect();
    }

    private static void UpdateAprilEffect()
    {
        if (_owner == null) return;
        if (!_owner.Dispatcher.CheckAccess()) { _owner.Dispatcher.BeginInvoke(new Action(UpdateAprilEffect)); return; }
        // The simple transforms remain available in the manual animation laboratory only.
        AprilArcade.Sync(_owner);
        if (!_manual) Stop();
    }

    /// <summary>duration 为 null 表示不限时（仅手动停止或按 F1）。</summary>
    public static void Start(Kind kind, bool manual = true, TimeSpan? duration = null)
    {
        Stop();
        if (_owner == null) return;
        _manual = manual;
        _kind = kind;
        _duration = duration;
        _group = new TransformGroup();
        _group.Children.Add(new ScaleTransform());
        _group.Children.Add(new SkewTransform());
        _group.Children.Add(new RotateTransform());
        _group.Children.Add(new TranslateTransform());

        _stage = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            ClipToBounds = true, IsHitTestVisible = false, Focusable = false
        };
        if (kind is Kind.Confetti or Kind.Stars)
        {
            _decoration = new LauncherParticleLayer(kind);
            _stage.Children.Add(_decoration);
        }
        else
        {
            var body = _owner.AppBodyGrid;
            _previousTransform = body.RenderTransform;
            _previousOrigin = body.RenderTransformOrigin;
            _appliedTransform = new TransformGroup();
            if (_previousTransform != null) _appliedTransform.Children.Add(_previousTransform);
            _appliedTransform.Children.Add(_group);
            body.SetCurrentValue(UIElement.RenderTransformOriginProperty, new Point(.5, .5));
            body.SetCurrentValue(UIElement.RenderTransformProperty, _appliedTransform);
        }
        var caption = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(218, 17, 25, 46)), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 2, 7, 3), Margin = new Thickness(8),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            Child = new TextBlock { Text = Catalog[(int)kind].Title + "   ·   F1 退出", Foreground = Brushes.White, FontSize = 11 }
        };
        _stage.Children.Add(caption);
        Grid.SetRowSpan(_stage, Math.Max(1, _owner.RootWindowGrid.RowDefinitions.Count));
        Grid.SetColumnSpan(_stage, Math.Max(1, _owner.RootWindowGrid.ColumnDefinitions.Count));
        Panel.SetZIndex(_stage, 90);
        _owner.RootWindowGrid.Children.Add(_stage);
        Clock.Restart();
        _lastFrame = -1;
        _owner.IsVisibleChanged += VisibilityChanged;
        _owner.StateChanged += StateChanged;
        SyncRendering();
        if (duration is { } timeout)
        {
            _expiry = new DispatcherTimer(DispatcherPriority.Background, _owner.Dispatcher)
            { Interval = timeout > TimeSpan.Zero ? timeout : TimeSpan.FromMilliseconds(1) };
            _expiry.Tick += Expired;
            _expiry.Start();
        }
    }

    private static void Expired(object? sender, EventArgs args)
    {
        Stop();
    }

    private static void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs args) => SyncRendering();
    private static void StateChanged(object? sender, EventArgs args) => SyncRendering();

    private static void SyncRendering()
    {
        var show = _owner is { IsVisible: true } && _owner.WindowState != WindowState.Minimized && IsActive;
        if (_rendering == show) return;
        _rendering = show;
        if (show) CompositionTarget.Rendering += Tick;
        else CompositionTarget.Rendering -= Tick;
    }

    private static void Tick(object? sender, EventArgs e)
    {
        if (_stage == null || _group == null || _owner == null) return;
        var t = Clock.Elapsed.TotalSeconds;
        var fps = _owner.ConfigService.Config.LowPerformanceMode ? 24 : 60;
        if (t - _lastFrame < .95 / fps) return;
        _lastFrame = t;
        var envelope = Math.Clamp(t / .32, 0, 1);
        if (_duration is { } end) envelope = Math.Min(envelope, Math.Clamp((end.TotalSeconds - t) / .40, 0, 1));
        envelope *= envelope * (3 - 2 * envelope);
        if (_decoration != null)
        {
            _decoration.Frame(t, envelope);
            return;
        }
        var scale = (ScaleTransform)_group.Children[0]; var skew = (SkewTransform)_group.Children[1];
        var rotate = (RotateTransform)_group.Children[2]; var move = (TranslateTransform)_group.Children[3];
        var w = Math.Max(1, _stage.ActualWidth); var h = Math.Max(1, _stage.ActualHeight);
        switch (_kind)
        {
            case Kind.Rise: scale.ScaleX = scale.ScaleY = .82; move.Y = -h * .15 * (1 - Math.Cos(t * 3)); break;
            case Kind.Fall: scale.ScaleX = scale.ScaleY = .82; move.Y = h * .15 * (1 - Math.Cos(t * 3)); break;
            case Kind.Spin: scale.ScaleX = scale.ScaleY = .74; rotate.Angle = Math.IEEERemainder(t * 140, 360); break;
            case Kind.Pendulum: scale.ScaleX = scale.ScaleY = .84; rotate.Angle = Math.Sin(t * 4) * 24; break;
            case Kind.Orbit: scale.ScaleX = scale.ScaleY = .72; move.X = Math.Cos(t * 3) * w * .12; move.Y = Math.Sin(t * 3) * h * .12; break;
            case Kind.Shake: move.X = Math.Sin(t * 34) * 22; move.Y = Math.Cos(t * 29) * 17; break;
            case Kind.Breathe: scale.ScaleX = scale.ScaleY = .84 + Math.Sin(t * 2) * .14; break;
            case Kind.Flip: scale.ScaleX = Math.Cos(t * 2); scale.ScaleY = .9; break;
            case Kind.Skew: scale.ScaleX = scale.ScaleY = .8; skew.AngleX = Math.Sin(t * 3) * 18; skew.AngleY = Math.Cos(t * 2) * 10; break;
            case Kind.Wave: move.X = Math.Sin(t * 3) * 30; move.Y = Math.Sin(t * 6) * 18; rotate.Angle = Math.Sin(t * 2) * 3; break;
            case Kind.Bounce:
                var phase = t * 1.15 % 1;
                var lift = 4 * phase * (1 - phase);
                var squash = Math.Pow(1 - lift, 8);
                scale.ScaleX = .85 + .09 * squash;
                scale.ScaleY = .88 - .12 * squash;
                move.Y = (.08 - .21 * lift) * h;
                break;
            case Kind.Zoom: scale.ScaleX = scale.ScaleY = .6 + (1 + Math.Sin(t * 3)) * .2; rotate.Angle = Math.Sin(t * 3) * 8; break;
        }
        scale.ScaleX = 1 + (scale.ScaleX - 1) * envelope;
        scale.ScaleY = 1 + (scale.ScaleY - 1) * envelope;
        skew.AngleX *= envelope; skew.AngleY *= envelope;
        rotate.Angle *= envelope;
        move.X *= envelope; move.Y *= envelope;
    }

    public static void Stop()
    {
        if (_rendering) { CompositionTarget.Rendering -= Tick; _rendering = false; }
        if (_expiry != null) { _expiry.Stop(); _expiry.Tick -= Expired; _expiry = null; }
        if (_owner != null) { _owner.IsVisibleChanged -= VisibilityChanged; _owner.StateChanged -= StateChanged; }
        if (_stage?.Parent is Panel host) host.Children.Remove(_stage);
        if (_owner != null && _appliedTransform != null && ReferenceEquals(_owner.AppBodyGrid.RenderTransform, _appliedTransform))
        {
            _owner.AppBodyGrid.SetCurrentValue(UIElement.RenderTransformProperty, _previousTransform ?? Transform.Identity);
            _owner.AppBodyGrid.SetCurrentValue(UIElement.RenderTransformOriginProperty, _previousOrigin);
        }
        _appliedTransform = null;
        _previousTransform = null;
        _manual = false; _duration = null; _stage = null; _decoration = null; _group = null; Clock.Reset();
    }
}
