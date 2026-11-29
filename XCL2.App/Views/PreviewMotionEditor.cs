using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal sealed class PreviewMotionEditor : StackPanel
{
    private readonly ComboBox _transition = new() { MinHeight = 34, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Slider _speed = SliderFor(50, 200);
    private readonly Slider _distance = SliderFor(0, 175);
    private readonly Label _speedLabel = new();
    private readonly Label _distanceLabel = new();
    private readonly Button _replay = new() { HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 8, 0, 2) };
    private readonly Func<bool> _canAnimate;
    private bool _loading;

    internal event Action? Changed;
    internal Button ReplayButton => _replay;
    internal PreviewPageTransition Transition => _transition.SelectedItem is ComboBoxItem { Tag: PreviewPageTransition value }
        ? value : PreviewPageTransition.FollowStyle;
    internal int Speed => (int)Math.Round(_speed.Value);
    internal int Distance => (int)Math.Round(_distance.Value);

    internal PreviewMotionEditor(Func<bool> canAnimate)
    {
        _canAnimate = canAnimate;
        var type = T("Str_Preview_TransitionType", "切换方式");
        Children.Add(new Label { Target = _transition, Content = type, Padding = new Thickness(0, 0, 0, 4) });
        AutomationProperties.SetName(_transition, type);
        AddChoice(PreviewPageTransition.FollowStyle, "Str_Preview_TransitionFollow", "跟随预设");
        AddChoice(PreviewPageTransition.Fade, "Str_Preview_TransitionFade", "淡入");
        AddChoice(PreviewPageTransition.Slide, "Str_Preview_TransitionSlide", "侧滑");
        AddChoice(PreviewPageTransition.Rise, "Str_Preview_TransitionRise", "上浮");
        AddChoice(PreviewPageTransition.None, "Str_Preview_TransitionNone", "无动画");
        Children.Add(_transition);
        AddSlider(_speedLabel, _speed, T("Str_Preview_TransitionSpeed", "切换速度"));
        AddSlider(_distanceLabel, _distance, T("Str_Preview_TransitionDistance", "移动幅度"));
        _replay.Content = T("Str_Preview_TransitionReplay", "重播示例");
        _transition.SelectionChanged += (_, _) => Update();
        _speed.ValueChanged += (_, _) => Update();
        _distance.ValueChanged += (_, _) => Update();
        Loaded += (_, _) => Update(notify: false);
        Load(PreviewPageTransition.FollowStyle, 100, 100);
    }

    internal void Load(PreviewPageTransition transition, int speed, int distance)
    {
        _loading = true;
        try
        {
            _transition.SelectedItem = _transition.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => Equals(item.Tag, transition)) ?? _transition.Items[0];
            _speed.Value = Math.Clamp(speed, 50, 200);
            _distance.Value = Math.Clamp(distance, 0, 175);
        }
        finally { _loading = false; }
        Update(notify: false);
    }

    private void AddChoice(PreviewPageTransition value, string key, string fallback) =>
        _transition.Items.Add(new ComboBoxItem { Content = T(key, fallback), Tag = value });

    private void AddSlider(Label label, Slider slider, string name)
    {
        label.Target = slider;
        label.Padding = new Thickness(0, 8, 0, 3);
        AutomationProperties.SetName(slider, name);
        Children.Add(label);
        Children.Add(slider);
    }

    private static Slider SliderFor(double min, double max) => new()
    {
        Minimum = min, Maximum = max, TickFrequency = 5,
        SmallChange = 5, LargeChange = 25, IsSnapToTickEnabled = true,
        Margin = new Thickness(0, 2, 0, 2)
    };

    private void Update(bool notify = true)
    {
        if (_loading) return;
        bool enabled = Transition != PreviewPageTransition.None;
        _speed.IsEnabled = _speedLabel.IsEnabled = enabled;
        _distance.IsEnabled = _distanceLabel.IsEnabled = enabled && Transition != PreviewPageTransition.Fade;
        _speedLabel.Content = AutomationProperties.GetName(_speed) + " · " + Speed + "%";
        _distanceLabel.Content = AutomationProperties.GetName(_distance) + " · " + Distance + "%";
        bool canAnimate = _canAnimate();
        _replay.IsEnabled = enabled && canAnimate;
        _replay.ToolTip = canAnimate ? null : T("Str_Preview_TransitionDisabled", "页面动画已在全局或系统设置中关闭。");
        ToolTipService.SetShowOnDisabled(_replay, !canAnimate);
        if (notify) Changed?.Invoke();
    }

    internal void RefreshAvailability() => Update(notify: false);

    private static string T(string key, string fallback) => Loc.T(key, fallback);
}
