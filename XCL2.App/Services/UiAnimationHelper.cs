using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>可打断的可见过渡；播放速度决定时长，分类强度决定淡入与位移幅度。</summary>
public static class UiAnimationHelper
{
    // 弹窗准备首帧时保持可绘制且可见，避免 0 透明度把冷启动布局变成一段空白等待。
    private const double PopupEntranceOpacity = 0.15;

    private sealed class Transition
    {
        public int Generation;
        public TranslateTransform? Move;
        public ScaleTransform? Scale;
        public DispatcherTimer? Fallback;
        public Action? Finish;
        public bool Prepared;
        public bool PageTransition;
        public bool Popup;
        public CancellationTokenSource? PreparationCancellation;
        public TaskCompletionSource<bool>? Settled;
        public AnimationKind Kind;
        public double Strength;
        public int ReferenceMilliseconds;
        public TimeSpan Duration;
        public double FromScale = 1;
        public double FromOpacity;
        public double FromX;
        public double FromY;
    }
    private sealed class EntranceTransforms
    {
        public readonly TranslateTransform Move = new();
    }
    private static readonly ConditionalWeakTable<UIElement, Transition> Transitions = new();
    private static readonly ConditionalWeakTable<FrameworkElement, EntranceTransforms> Entrances = new();
    private static readonly List<WeakReference<UIElement>> ActiveElements = new();

    static UiAnimationHelper() => AnimationSettingsService.Changed += FinishActiveTransitions;

    // 只收尾参数真的改变的分类。调通知/加载的滑杆不能打断页面等其它过渡。
    private static void FinishActiveTransitions()
    {
        ActiveElements.RemoveAll(weak => !weak.TryGetTarget(out _));
        var active = ActiveElements.ToArray();
        foreach (var weak in active)
        {
            if (!weak.TryGetTarget(out var element)) continue;
            void Finish()
            {
                if (!Transitions.TryGetValue(element, out var state)) return;
                if (state.Strength == AnimationSettingsService.Intensity(state.Kind)
                    && state.Duration == AnimationSettingsService.Duration(state.ReferenceMilliseconds, state.Kind)) return;
                state.Finish?.Invoke();
            }
            if (element.Dispatcher.CheckAccess()) Finish();
            else if (!element.Dispatcher.HasShutdownStarted) element.Dispatcher.BeginInvoke((Action)Finish);
        }
    }

    public static void Reset(UIElement element, TranslateTransform? move = null, ScaleTransform? scale = null)
        => ResetCore(element, move, scale, settled: false);

    private static void ResetCore(UIElement element, TranslateTransform? move = null,
        ScaleTransform? scale = null, bool settled = false)
    {
        var state = Transitions.GetValue(element, _ => new Transition());
        state.Generation++;
        state.PreparationCancellation?.Cancel();
        state.PreparationCancellation?.Dispose();
        state.PreparationCancellation = null;
        state.Prepared = false;
        state.PageTransition = false;
        state.Settled?.TrySetResult(settled);
        state.Settled = null;
        state.Finish = null;
        state.Fallback?.Stop();
        state.Fallback = null;
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.SetCurrentValue(UIElement.OpacityProperty, 1.0);
        ResetMove(state.Move);
        ResetScale(state.Scale);
        ResetMove(move);
        ResetScale(scale);
        state.Move = null;
        state.Scale = null;
        ActiveElements.RemoveAll(weak => !weak.TryGetTarget(out var target) || ReferenceEquals(target, element));
    }
    private static void ResetMove(TranslateTransform? move)
    {
        if (move == null) return;
        move.BeginAnimation(TranslateTransform.XProperty, null);
        move.BeginAnimation(TranslateTransform.YProperty, null);
        move.X = move.Y = 0;
    }
    private static void ResetScale(ScaleTransform? scale)
    {
        if (scale == null) return;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        scale.ScaleX = scale.ScaleY = 1;
    }
    private static DoubleAnimation Animation(double from, double to, TimeSpan duration, bool exiting)
        => new(from, to, new Duration(duration))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = exiting ? EasingMode.EaseIn : EasingMode.EaseOut }
        };

    private static void Run(UIElement element, double fromOpacity, double toOpacity, int milliseconds,
        AnimationKind kind, TranslateTransform? move = null, double fromY = 0, double toY = 0,
        ScaleTransform? scale = null, double fromScale = 1, Action? onCompleted = null,
        double fromX = 0, double toX = 0)
    {
        var strength = AnimationSettingsService.Intensity(kind);
        Reset(element, move, scale);
        var state = Transitions.GetValue(element, _ => new Transition());
        var generation = state.Generation;
        state.Move = move;
        state.Scale = scale;
        state.PageTransition = kind == AnimationKind.Page;
        state.Kind = kind;
        state.Strength = strength;
        state.ReferenceMilliseconds = milliseconds;
        state.Duration = AnimationSettingsService.Duration(milliseconds, kind);
        state.FromScale = fromScale;
        state.Settled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        element.SetCurrentValue(UIElement.OpacityProperty, toOpacity);
        if (move != null) { move.X = toX * strength; move.Y = toY * strength; }
        if (strength <= 0)
        {
            state.PageTransition = false;
            state.Settled.TrySetResult(true);
            onCompleted?.Invoke();
            return;
        }

        var duration = state.Duration;
        var entering = toOpacity >= fromOpacity;
        // 强度只减弱可见的过渡，最终状态仍由调用者决定。退场完成与隐藏在同一回调。
        var animatedFrom = entering ? 1 - (1 - fromOpacity) * strength : fromOpacity;
        var animatedTo = entering ? toOpacity : fromOpacity + (toOpacity - fromOpacity) * strength;
        var finished = false;
        void Finish()
        {
            if (finished || state.Generation != generation) return;
            finished = true;
            state.Finish = null;
            state.Fallback?.Stop();
            state.Fallback = null;
            state.PageTransition = false;
            element.BeginAnimation(UIElement.OpacityProperty, null);
            if (move != null)
            {
                move.BeginAnimation(TranslateTransform.XProperty, null);
                move.BeginAnimation(TranslateTransform.YProperty, null);
            }
            ResetScale(scale);
            ActiveElements.RemoveAll(weak => !weak.TryGetTarget(out var target) || ReferenceEquals(target, element));
            state.Settled?.TrySetResult(true);
            onCompleted?.Invoke();
        }
        state.Finish = Finish;
        ActiveElements.RemoveAll(weak => !weak.TryGetTarget(out var target) || ReferenceEquals(target, element));
        ActiveElements.Add(new WeakReference<UIElement>(element));
        // Finish the fade before the movement settles: text becomes readable early,
        // while the longer, soft deceleration gives the page a natural landing.
        var fadeDuration = kind == AnimationKind.Page && entering
            ? TimeSpan.FromTicks((long)(duration.Ticks * 0.75)) : duration;
        var fade = Animation(animatedFrom, animatedTo, fadeDuration, !entering);
        var hasMovement = move != null && (fromX != toX || fromY != toY);
        if (!hasMovement || fadeDuration == duration) fade.Completed += (_, _) => Finish();
        if (move != null && (fromX != 0 || toX != 0))
        {
            var motion = Animation(fromX * strength, toX * strength, duration, !entering);
            if (kind == AnimationKind.Page && entering) motion.EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut };
            motion.Completed += (_, _) => Finish();
            move.BeginAnimation(TranslateTransform.XProperty, motion);
        }
        if (move != null && (fromY != 0 || toY != 0))
        {
            var motion = Animation(fromY * strength, toY * strength, duration, !entering);
            if (kind == AnimationKind.Page && entering) motion.EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut };
            motion.Completed += (_, _) => Finish();
            move.BeginAnimation(TranslateTransform.YProperty, motion);
        }
        if (scale != null && fromScale != 1)
        {
            var animatedScale = 1 - (1 - fromScale) * strength;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, Animation(animatedScale, 1, duration, !entering));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, Animation(animatedScale, 1, duration, !entering));
        }
        element.BeginAnimation(UIElement.OpacityProperty, fade);
        // 渲染暂停时仍收尾；新过渡取消旧回调。完成后停止计时器并移除时钟。
        state.Fallback = new DispatcherTimer(DispatcherPriority.Normal, element.Dispatcher)
            { Interval = duration + TimeSpan.FromMilliseconds(100) };
        state.Fallback.Tick += (_, _) => Finish();
        state.Fallback.Start();
    }
    public static void FadeOut(UIElement element, Action? onCompleted = null, double from = 1.0,
        AnimationKind kind = AnimationKind.Popup)
        => Run(element, from, 0, 160, kind, onCompleted: onCompleted);
    public static void PopupFadeIn(UIElement element, Action? onCompleted = null, ScaleTransform? scale = null)
    {
        if (element is FrameworkElement popup)
        {
            // Overlay / Popup 刚挂载时先完成布局与首帧，再启动时钟；
            // 否则复杂弹窗的首布局会消耗整段动画，首次真正显示时已经没有过渡。
            PrepareEntrance(popup, page: false, scale: scale);
            _ = CompletePopupEntranceAsync(popup, onCompleted);
            return;
        }
        Run(element, PopupEntranceOpacity, 1, 220, AnimationKind.Popup, onCompleted: onCompleted);
    }
    private static async Task CompletePopupEntranceAsync(FrameworkElement popup, Action? onCompleted)
    {
        if (await StartPreparedEntranceAsync(popup)) onCompleted?.Invoke();
    }
    public static void FadeIn(UIElement element, double to = 1.0, Action? onCompleted = null,
        AnimationKind kind = AnimationKind.Popup)
        => Run(element, 0.35, to, 180, kind, onCompleted: onCompleted);

    internal static void PlayDetailAccent(FrameworkElement element, bool horizontal)
    {
        if (!element.IsLoaded || !element.IsVisible || !AnimationSettingsService.IsEnabled(AnimationKind.More)) return;
        var move = GetEntranceTransforms(element).Move;
        Run(element, .65, 1, 150, AnimationKind.More, move: move,
            fromX: horizontal ? (element.FlowDirection == FlowDirection.RightToLeft ? -5 : 5) : 0,
            fromY: horizontal ? 0 : -5);
    }

    internal static void StopDetailAccent(FrameworkElement element)
    {
        if (Transitions.TryGetValue(element, out var state) && state.Kind == AnimationKind.More && state.Finish != null)
            Reset(element);
    }

    internal static void PlayStepAccent(FrameworkElement indicator)
    {
        if (!indicator.IsLoaded || !indicator.IsVisible || !AnimationSettingsService.IsEnabled(AnimationKind.More)) return;
        if (indicator.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
        {
            scale = new ScaleTransform();
            indicator.RenderTransform = scale;
        }
        indicator.RenderTransformOrigin = new Point(indicator.FlowDirection == FlowDirection.RightToLeft ? 1 : 0, .5);
        Run(indicator, .45, 1, 180, AnimationKind.More, scale: scale, fromScale: .6);
    }
    public static void CrossFade(UIElement element, Action applyChange, double to = 1.0,
        AnimationKind kind = AnimationKind.Sidebar)
    {
        // 同步布局变更后播放一次完整淡入；无动画模式同步展示终态。
        Reset(element);
        applyChange();
        FadeIn(element, to, kind: kind);
    }
    public static void FadeInMove(UIElement element, TranslateTransform move, double offset = 8,
        Action? onCompleted = null, AnimationKind kind = AnimationKind.WindowOpen)
        => Run(element, kind == AnimationKind.WindowRestore ? 0.92 : 0.35, 1, 180, kind, move: move, fromY: offset, onCompleted: onCompleted);
    public static void FadeOutMove(UIElement element, TranslateTransform move, double offset = 10,
        Action? onCompleted = null, AnimationKind kind = AnimationKind.WindowClose)
        => Run(element, element.Opacity, kind == AnimationKind.WindowMinimize ? 0.25 : 0, 180, kind,
            move: move, fromY: move.Y, toY: offset, onCompleted: onCompleted);
    public static void BeforeMinimize(UIElement element, TranslateTransform move, Action minimize)
        => Run(element, 1, .65, 95, AnimationKind.WindowMinimize,
            move: move, fromY: 0, toY: 2, onCompleted: minimize);

    public static void SettleScale(UIElement element, ScaleTransform scale, Action? onCompleted = null,
        AnimationKind kind = AnimationKind.WindowRestore)
    {
        // 等尺寸变化后的首帧完成再播放，避免复杂页面布局耗掉整段窗口过渡。
        Reset(element, scale: scale);
        if (element is FrameworkElement content && AnimationSettingsService.Intensity(kind) > 0)
        {
            var state = Transitions.GetValue(element, _ => new Transition());
            var generation = state.Generation;
            var cancellation = new CancellationTokenSource();
            state.PreparationCancellation = cancellation;
            state.Kind = kind;
            state.Strength = AnimationSettingsService.Intensity(kind);
            state.ReferenceMilliseconds = 190;
            state.Duration = AnimationSettingsService.Duration(190, kind);
            state.Scale = scale;
            state.Finish = () => { ResetCore(element, scale: scale, settled: true); onCompleted?.Invoke(); };
            ActiveElements.Add(new WeakReference<UIElement>(element));
            var from = kind == AnimationKind.WindowOpen ? .4 : .78;
            element.SetCurrentValue(UIElement.OpacityProperty, 1 - (1 - from) * state.Strength);
            _ = SettleAfterRenderAsync(content, generation, cancellation, kind, onCompleted);
        }
        else Run(element, kind == AnimationKind.WindowOpen ? .4 : .78, 1, 190, kind, onCompleted: onCompleted);
    }

    private static async Task SettleAfterRenderAsync(FrameworkElement content, int generation,
        CancellationTokenSource cancellation, AnimationKind kind, Action? onCompleted)
    {
        var token = cancellation.Token;
        try
        {
            await UiRenderScheduler.AfterRenderAsync(content, token, waitForVisible: true);
            if (!Transitions.TryGetValue(content, out var state) || state.Generation != generation || token.IsCancellationRequested) return;
            state.PreparationCancellation = null;
            if (!content.IsLoaded || !content.IsVisible || Window.GetWindow(content)?.WindowState == WindowState.Minimized)
            { Reset(content); return; }
            Run(content, kind == AnimationKind.WindowOpen ? .4 : .78, 1, 190, kind, onCompleted: onCompleted);
        }
        catch (OperationCanceledException) { }
        finally { cancellation.Dispose(); }
    }
    public static void BeforeWindowStateChange(UIElement element, ScaleTransform scale, Action applyChange)
    {
        Run(element, 1, .84, 85, AnimationKind.WindowFullscreen, scale: scale, onCompleted: applyChange);
    }
    /// <summary>Short outgoing motion; never wait for any page data or network request.</summary>
    public static async Task PageExitAsync(FrameworkElement element, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!element.IsLoaded || !element.IsVisible || !AnimationSettingsService.IsEnabled(AnimationKind.Page)) return;
        var preview = PreviewFluentTheme.GetIsActive(element)
            ? PreviewStylePolicy.Normalize(ConfigService.Active?.Config.PreviewStyle) : null;
        if (preview?.PageTransition == PreviewPageTransition.None) { Reset(element); return; }
        var move = GetEntranceTransforms(element).Move;
        double x = 0, y = -4;
        int milliseconds = 90;
        if (preview != null)
        {
            milliseconds = (int)Math.Round(90 * 100d / preview.PageTransitionSpeedPercent);
            double amount = preview.PageTransitionDistancePercent / 100d;
            x = preview.PageTransition == PreviewPageTransition.Slide
                ? (element.FlowDirection == FlowDirection.RightToLeft ? 8 : -8) * amount : 0;
            y = preview.PageTransition switch
            {
                PreviewPageTransition.Fade or PreviewPageTransition.Slide => 0,
                PreviewPageTransition.Rise => -7 * amount,
                _ => -4 * amount
            };
        }
        Run(element, element.Opacity, 0, milliseconds, AnimationKind.Page, move: move, toX: x, toY: y);
        var state = Transitions.GetValue(element, _ => new Transition());
        var generation = state.Generation;
        try
        {
            if (state.Settled != null) await state.Settled.Task.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (state.Generation == generation) Reset(element);
            throw;
        }
    }

    public static void PageEntrance(UIElement element, TranslateTransform move, ScaleTransform scale)
    {
        if (element is not FrameworkElement frameworkElement) return;
        PrepareEntrance(frameworkElement);
        StartPreparedEntrance(frameworkElement);
    }

    /// <summary>子面板首次随主页面一起挂载时，由父页面完成一段入场，避免透明度和位移叠乘。</summary>
    public static bool HasActivePageAncestor(FrameworkElement element)
    {
        DependencyObject? parent = VisualTreeHelper.GetParent(element) ?? element.Parent;
        while (parent != null)
        {
            if (parent is UIElement visual && Transitions.TryGetValue(visual, out var state) && state.PageTransition)
                return true;
            parent = parent is Visual || parent is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(parent) : LogicalTreeHelper.GetParent(parent);
        }
        return false;
    }

    private static EntranceTransforms GetEntranceTransforms(FrameworkElement element)
    {
        var transforms = Entrances.GetValue(element, _ => new EntranceTransforms());
        // 主题或页面可能替换 RenderTransform；不能继续动画已脱离可视树的旧变换。
        // 重复入场时复用同一个 Move，不在每次导航时不断套 TransformGroup。
        if (ContainsTransform(element.RenderTransform, transforms.Move)) return transforms;
        var group = new TransformGroup();
        if (element.RenderTransform != null && element.RenderTransform != Transform.Identity)
            group.Children.Add(element.RenderTransform);
        group.Children.Add(transforms.Move);
        element.SetCurrentValue(UIElement.RenderTransformProperty, group);
        return transforms;
    }

    private static bool ContainsTransform(Transform? root, Transform target)
        => ReferenceEquals(root, target) || root is TransformGroup group && group.Children.Any(child => ContainsTransform(child, target));

    /// <summary>挂载或显示内容前设定起点；此时不启动时钟，不消耗首布局阶段的动画时间。</summary>
    public static void PrepareEntrance(FrameworkElement element, bool page = true, ScaleTransform? scale = null,
        int depth = 1, int direction = 1)
        => PrepareEntranceCore(element, page, scale, depth, direction, draft: null);

    internal static void ReplayPreviewEntrance(FrameworkElement sample, PreviewStylePreferences draft)
    {
        PrepareEntranceCore(sample, page: true, scale: null, depth: 1, direction: 1, draft: draft);
        StartPreparedEntrance(sample);
    }

    private static void PrepareEntranceCore(FrameworkElement element, bool page, ScaleTransform? scale,
        int depth, int direction, PreviewStylePreferences? draft)
    {
        Reset(element, scale: scale);
        var kind = page ? AnimationKind.Page : AnimationKind.Popup;
        var strength = AnimationSettingsService.Intensity(kind);
        if (strength <= 0 || (page && HasActivePageAncestor(element))) return;
        var preview = draft ?? (page && PreviewFluentTheme.GetIsActive(element) ? ConfigService.Active?.Config.PreviewStyle : null);
        var motion = preview == null ? PreviewStylePolicy.PageMotion(PreviewBrandStyle.Ordinary) : PreviewStylePolicy.PageMotion(preview);
        if (page && motion.Milliseconds == 0) return;
        var state = Transitions.GetValue(element, _ => new Transition());
        state.Prepared = true;
        state.PageTransition = page;
        state.Popup = !page;
        state.Kind = kind;
        state.Strength = strength;
        state.ReferenceMilliseconds = page ? motion.Milliseconds : 180;
        state.Duration = AnimationSettingsService.Duration(state.ReferenceMilliseconds, kind);
        state.Move = page ? GetEntranceTransforms(element).Move : null;
        var transition = preview?.PageTransition ?? PreviewPageTransition.FollowStyle;
        bool slide = transition == PreviewPageTransition.Slide;
        bool rise = transition == PreviewPageTransition.Rise;
        int readingDirection = preview != null && element.FlowDirection == FlowDirection.RightToLeft ? -1 : 1;
        state.FromX = page && (slide || depth > 1)
            ? motion.HorizontalDistance * (depth >= 3 ? 1.25 : 1) * (direction < 0 ? -readingDirection : readingDirection) : 0;
        state.FromY = page && (rise || depth <= 1) ? motion.VerticalDistance : 0;
        state.Scale = scale;
        state.FromScale = scale == null ? 1 : 0.985;
        state.Settled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        // 页面和弹窗准备帧均保留少量可见内容；交互解锁由宿主挂载流程负责。
        state.FromOpacity = page ? motion.InitialOpacity : PopupEntranceOpacity;
        element.SetCurrentValue(UIElement.OpacityProperty, Math.Max(0.001, 1 - (1 - state.FromOpacity) * strength));
        if (state.Move != null) { state.Move.X = state.FromX * strength; state.Move.Y = state.FromY * strength; }
        if (scale != null) scale.ScaleX = scale.ScaleY = 1 - (1 - state.FromScale) * strength;
        // 修改动画设置是正常收尾；关闭/覆盖则通过 Reset 取消，不能激活旧弹窗。
        state.Finish = () => ResetCore(element, settled: true);
        ActiveElements.Add(new WeakReference<UIElement>(element));
    }

    public static void StartPreparedEntrance(FrameworkElement element)
        => _ = StartPreparedEntranceAsync(element);

    /// <summary>等待首次布局与一次合成提交，再启动单次入场；任务在完成或被新导航打断后结束。</summary>
    public static async Task<bool> StartPreparedEntranceAsync(FrameworkElement element,
        Action? onStarting = null, CancellationToken cancellationToken = default)
    {
        if (!Transitions.TryGetValue(element, out var state) || !state.Prepared)
        {
            onStarting?.Invoke();
            return true;
        }
        if (state.PreparationCancellation != null) return false;
        var generation = state.Generation;
        var preparedSettlement = state.Settled;
        var preparation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        state.PreparationCancellation = preparation;
        var ready = await UiRenderScheduler.AfterRenderAsync(element, preparation.Token, waitForVisible: true);
        if (state.Generation != generation)
        {
            var settled = preparedSettlement?.Task.IsCompletedSuccessfully == true && preparedSettlement.Task.Result;
            if (settled) onStarting?.Invoke();
            return settled;
        }
        if (preparation.IsCancellationRequested)
        {
            Reset(element);
            return false;
        }
        state.PreparationCancellation = null;
        preparation.Dispose();
        var popup = state.Popup;
        var move = state.Move;
        var scale = state.Scale;
        var fromScale = state.FromScale;
        var fromX = state.FromX;
        var fromY = state.FromY;
        var fromOpacity = state.FromOpacity;
        var referenceMilliseconds = state.ReferenceMilliseconds;
        // 合成通知有界等待失败时，只要元素已完成布局仍播放过渡。以前直接 Reset
        // 会在远程桌面/忙碌渲染下悄悄跳过动画；隐藏、未挂载或无尺寸则安全收尾。
        var hasLayout = element.IsMeasureValid && element.IsArrangeValid
            && element.ActualWidth > 0 && element.ActualHeight > 0;
        if (!element.IsLoaded || !element.IsVisible
            || Window.GetWindow(element)?.WindowState == WindowState.Minimized)
        {
            Reset(element);
            return false;
        }
        if ((!ready && !hasLayout) || (!popup && HasActivePageAncestor(element)))
        {
            Reset(element);
            onStarting?.Invoke();
            return true;
        }
        onStarting?.Invoke();
        // Host callbacks can synchronously navigate again. Never resurrect that old entrance.
        if (state.Generation != generation || cancellationToken.IsCancellationRequested) return false;
        Run(element, fromOpacity, 1, referenceMilliseconds,
            popup ? AnimationKind.Popup : AnimationKind.Page,
            move: move, fromY: fromY, scale: scale, fromScale: fromScale, fromX: fromX);
        var runningGeneration = state.Generation;
        try { return state.Settled == null || await state.Settled.Task.WaitAsync(cancellationToken); }
        catch (OperationCanceledException)
        {
            // Cancellation must not leave a cached page translucent or stop a newer navigation.
            if (state.Generation == runningGeneration) Reset(element);
            return false;
        }
    }
    public static void Entrance(FrameworkElement element, bool page = true)
    {
        // Popup HWND 的尺寸是固定的，位移会被窗口边缘裁剪，使用完整淡入。
        if (!page) { PopupFadeIn(element); return; }
        PrepareEntrance(element);
        StartPreparedEntrance(element);
    }
}
