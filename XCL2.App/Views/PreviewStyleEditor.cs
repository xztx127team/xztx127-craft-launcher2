using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>Self-contained draft editor. Hosts explicitly save Draft; samples never change live configuration.</summary>
internal sealed class PreviewStyleEditor : UserControl
{
    private readonly Grid _choices = new() { Margin = new Thickness(0, 10, 0, 16) };
    private readonly Grid _options = new();
    private readonly Dictionary<PreviewBrandStyle, (Button Button, Border Card, TextBlock Mark, Border Swatch, Border Accent)> _cards = new();
    private readonly CheckBox _rounded = Check(XCL2.App.Services.Loc.T("Str_Legacy_3d62542dd95d6453", "圆角卡片"), XCL2.App.Services.Loc.T("Str_Legacy_819b20eec8375d43", "统一卡片与按钮的边角"));
    private readonly CheckBox _glass = Check(XCL2.App.Services.Loc.T("Str_Legacy_20da03d8b0ea532f", "通透玻璃"), XCL2.App.Services.Loc.T("Str_Legacy_e6fb1d978c10c1be", "仅影响卡片与抽屉背景"));
    private readonly CheckBox _waterdrop = Check(XCL2.App.Services.Loc.T("Str_Legacy_20ffe46c678d26fe", "水滴高光"), XCL2.App.Services.Loc.T("Str_Legacy_c47df738503bf1c9", "柔和的材质明暗过渡"));
    private readonly CheckBox _island = Check(XCL2.App.Services.Loc.T("Str_Legacy_ee6ab1528b737698", "灵动岛"), XCL2.App.Services.Loc.T("Str_Legacy_ed0910595d7aee4d", "集中显示启动器运行状态"));
    private readonly CheckBox _animation = Check(XCL2.App.Services.Loc.T("Str_Legacy_f36738ca5183179c", "展开动画"), XCL2.App.Services.Loc.T("Str_Legacy_8fe972bd77a7372a", "跟随全局减少动画设置"));
    private readonly CheckBox _praise = Check(XCL2.App.Services.Loc.T("Str_Legacy_f8c90342fa2d8a14", "展示优点"), XCL2.App.Services.Loc.T("Str_Legacy_394fb81801a33c5b", "展示所选风格的设计特点"));
    private readonly CheckBox _teasing = Check(XCL2.App.Services.Loc.T("Str_Legacy_93db7381793df4c7", "轻松吐槽"), XCL2.App.Services.Loc.T("Str_Legacy_a61f76b57e2958e5", "保留一小句风格彩蛋"));
    private readonly Slider _opacity = new() { Minimum = 0, Maximum = 80, TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 5, MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Slider _radius = new() { Minimum = 0, Maximum = 32, TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 4 };
    private readonly Label _radiusLabel = new() { Padding = new Thickness(0, 9, 0, 3) };
    private readonly ComboBox _elevation = new() { MinHeight = 34 };
    private readonly TextBlock _opacityLabel = Text("", 13);
    private readonly TextBlock _traits = Text("", 12);
    private readonly TextBlock _effectStatus = Text("", 12);
    private MainWindow? _wallpaperOwner;
    private readonly VisualBrush _wallpaper = new() { AutoLayoutContent = false, Stretch = Stretch.UniformToFill };
    private readonly Border _preview = new() { Padding = new Thickness(18), Margin = new Thickness(0, 10, 0, 12), BorderThickness = new Thickness(1) };
    private readonly Border _islandSample = new() { CornerRadius = new CornerRadius(18), Padding = new Thickness(12, 7, 12, 7), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12) };
    private readonly PreviewStyleResources _previewResources = new();
    private readonly PreviewMotionEditor _motion = new(() => AnimationSettingsService.IsEnabled(AnimationKind.Page));
    private readonly PreviewStyleDraftSession _draftSession = new();
    private PreviewBrandStyle _brand;
    private PreviewStylePreferences _baseline = new();
    private bool _loading;
    private bool _listening;
    internal PreviewStylePreferences Draft => ReadDraft();
    internal event Action? DraftChanged;
    internal bool HasChanges
    {
        get
        {
            var draft = Draft;
            return !PreviewStylePolicy.Equivalent(_baseline, draft) || _draftSession.HasChanges(draft);
        }
    }
    internal bool IsSynchronizingDraft { get; private set; }
    internal void AcceptSaved()
    {
        // Advance the model baseline before notifying visual observers. A failing
        // preview refresh cannot turn a durable save back into an unsaved draft.
        IsSynchronizingDraft = true;
        try
        {
            _baseline = Draft.Copy();
            _draftSession.Reload(_baseline, _draftSession.Export(_baseline, null));
            DraftChanged?.Invoke();
        }
        finally { IsSynchronizingDraft = false; }
    }
    internal Dictionary<string, PreviewStylePreferences> ExportProfiles(IReadOnlyDictionary<string, PreviewStylePreferences>? latest)
        => _draftSession.Export(Draft, latest);
    internal void Reload(PreviewStylePreferences? value, IReadOnlyDictionary<string, PreviewStylePreferences>? profiles = null)
    {
        IsSynchronizingDraft = true;
        try
        {
            _baseline = PreviewStylePolicy.Normalize(value);
            _draftSession.Reload(_baseline, profiles);
            Load(_baseline);
        }
        finally { IsSynchronizingDraft = false; }
    }

    internal PreviewStyleEditor(PreviewStylePreferences? current, IReadOnlyDictionary<string, PreviewStylePreferences>? profiles = null)
    {
        UseLayoutRounding = true; SnapsToDevicePixels = true;
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        var body = new StackPanel(); Content = body;
        body.Children.Add(Text(XCL2.App.Services.Loc.T("Str_Legacy_9f504c51be9695a9", "选一种风格，再按喜好微调"), 17, true));
        var intro = Text("", 13);
        intro.SetResourceReference(TextBlock.TextProperty, "Str_Preview_DraftHint");
        intro.Margin = new Thickness(0, 7, 0, 0); body.Children.Add(intro);
        foreach (var brand in Enum.GetValues<PreviewBrandStyle>()) AddChoice(brand);
        body.Children.Add(_choices);
        var optionCard = new Border { Padding = new Thickness(14), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 16) };
        optionCard.SetResourceReference(Border.BackgroundProperty, "SideBrush");
        optionCard.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
        var optionBody = new StackPanel(); optionCard.Child = optionBody;
        optionBody.Children.Add(Text(XCL2.App.Services.Loc.T("Str_Legacy_c493cc04c6089aa6", "材质与布局"), 14, true));
        foreach (var option in new[] { _rounded, _glass, _waterdrop, _island, _animation }) _options.Children.Add(option);
        _options.Margin = new Thickness(0, 8, 0, 4); optionBody.Children.Add(_options);
        _opacityLabel.Margin = new Thickness(0, 8, 0, 4); optionBody.Children.Add(_opacityLabel);
        var transparencyLabel = Loc.T("Str_Legacy_f2512f25d959bb70", "面板透明度");
        AutomationProperties.SetName(_opacity, transparencyLabel);
        _opacity.ToolTip = $"{transparencyLabel} 0–80%";
        optionBody.Children.Add(_opacity);
        _radiusLabel.Target = _radius;
        var radiusName = Loc.T("Str_Preview_CardCornerRadius", "卡片圆角半径");
        AutomationProperties.SetName(_radius, radiusName);
        optionBody.Children.Add(_radiusLabel);
        optionBody.Children.Add(_radius);
        var elevationName = Loc.T("Str_Preview_CardElevation", "卡片阴影");
        optionBody.Children.Add(new Label { Target = _elevation, Content = elevationName, Padding = new Thickness(0, 9, 0, 3) });
        AutomationProperties.SetName(_elevation, elevationName);
        _elevation.Items.Add(Loc.T("Str_Preview_ElevationFlat", "无阴影"));
        _elevation.Items.Add(Loc.T("Str_Preview_ElevationSoft", "柔和"));
        _elevation.Items.Add(Loc.T("Str_Preview_ElevationRaised", "加深"));
        optionBody.Children.Add(_elevation);
        var copyOptions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        copyOptions.Children.Add(_praise); copyOptions.Children.Add(_teasing); optionBody.Children.Add(copyOptions);
        var mix = new Expander { Header = Text(XCL2.App.Services.Loc.T("Str_Legacy_cfe5d4fbe84a0b5a", "混搭细节 · 材质、布局与文案"), 14, true), Content = optionCard, Margin = new Thickness(0, 0, 0, 12) };
        body.Children.Add(mix);
        var motion = new Expander
        {
            Header = Text(Loc.T("Str_Preview_TransitionHeading", "页面切换动效"), 14, true),
            Content = _motion, Margin = new Thickness(0, 0, 0, 12)
        };
        _motion.Margin = new Thickness(12, 8, 12, 12);
        _motion.Changed += () => { if (!_loading) DraftChanged?.Invoke(); };
        body.Children.Add(motion);
        var reset = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_e256390046419e1f", "恢复当前风格的预设"), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 0, 14) };
        var restore = new Button
        {
            Content = Loc.T("Str_Preview_RestoreSaved", "恢复已保存的风格"),
            Padding = reset.Padding, Margin = new Thickness(0, 0, 0, 14), IsEnabled = false
        };
        reset.Margin = new Thickness(0, 0, 8, 14);
        reset.Click += (_, _) => Load(_draftSession.Reset(_brand));
        restore.Click += (_, _) => Reload(_baseline, _draftSession.SavedSnapshot());
        DraftChanged += () =>
        {
            restore.IsEnabled = HasChanges;
            reset.IsEnabled = !PreviewStylePolicy.Equivalent(Draft, PreviewStylePolicy.Preset(_brand));
        };
        var restoreActions = new WrapPanel();
        restoreActions.Children.Add(reset);
        restoreActions.Children.Add(restore);
        body.Children.Add(restoreActions);
        body.Children.Add(Text(XCL2.App.Services.Loc.T("Str_Legacy_f76be2d909a9ec44", "实际控件预览"), 14, true));
        _motion.ReplayButton.Margin = new Thickness(0, 4, 0, 4);
        _motion.ReplayButton.Click += (_, _) =>
        {
            _preview.BringIntoView();
            UiAnimationHelper.ReplayPreviewEntrance(_preview, Draft);
        };
        body.Children.Add(_motion.ReplayButton);
        BuildControlSample();
        var sampleSurface = new Grid { Margin = _preview.Margin };
        _preview.Margin = new Thickness(0);
        sampleSurface.Children.Add(new Border { Background = _wallpaper, IsHitTestVisible = false });
        sampleSurface.Children.Add(_preview);
        body.Children.Add(sampleSurface);
        _effectStatus.Margin = new Thickness(0, 0, 0, 6); body.Children.Add(_effectStatus);
        foreach (var box in new[] { _rounded, _glass, _waterdrop, _island, _animation, _praise, _teasing })
        {
            box.Checked += (_, _) => RefreshPreview(); box.Unchecked += (_, _) => RefreshPreview();
        }
        _opacity.ValueChanged += (_, _) => RefreshPreview();
        _radius.ValueChanged += (_, _) => RefreshPreview();
        _elevation.SelectionChanged += (_, _) => RefreshPreview();
        SizeChanged += (_, _) => ArrangeColumns();
        Loaded += (_, _) =>
        {
            if (!_listening) { ThemeService.AppearanceChanged += RefreshAppearancePreview; SystemParameters.StaticPropertyChanged += SystemAppearanceChanged; AnimationSettingsService.Changed += MotionSettingsChanged; _listening = true; }
            _wallpaperOwner = Window.GetWindow(this) as MainWindow;
            if (_wallpaperOwner != null) _wallpaperOwner.WallpaperMotionChanged += UpdateWallpaperSample;
            RefreshAppearancePreview(); ArrangeColumns();
        };
        Unloaded += (_, _) =>
        {
            if (_wallpaperOwner != null) _wallpaperOwner.WallpaperMotionChanged -= UpdateWallpaperSample;
            _wallpaperOwner = null;
            _wallpaper.Visual = null;
            UiAnimationHelper.Reset(_preview);
            if (_listening) { ThemeService.AppearanceChanged -= RefreshAppearancePreview; SystemParameters.StaticPropertyChanged -= SystemAppearanceChanged; AnimationSettingsService.Changed -= MotionSettingsChanged; _listening = false; }
        };
        Reload(current, profiles);
    }

    private static TextBlock Text(string value, double size, bool bold = false) => new()
    { Text = value, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.5 };
    private static CheckBox Check(string label, string help)
    {
        var box = new CheckBox { Content = Text(label, 13), ToolTip = help, Margin = new Thickness(0, 5, 14, 5), Padding = new Thickness(0, 3, 0, 3), HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, label); AutomationProperties.SetHelpText(box, help); return box;
    }
    private void AddChoice(PreviewBrandStyle brand)
    {
        var caption = Text(PreviewStyleText.Name(brand), 15, true);
        var mark = Text("", 11, true); mark.HorizontalAlignment = HorizontalAlignment.Right;
        var title = new DockPanel(); DockPanel.SetDock(mark, Dock.Right); title.Children.Add(mark); title.Children.Add(caption);
        var description = Text(PreviewStyleText.Description(brand), 12); description.Margin = new Thickness(0, 6, 0, 0);
        var swatch = new Border { Height = 28, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(7, 5, 7, 5), IsHitTestVisible = false };
        var mini = new Grid(); swatch.Child = mini;
        var accent = new Border { Width = 32, Height = 5, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        mini.Children.Add(accent);
        if (brand == PreviewBrandStyle.Apple) mini.Children.Add(new Border { Width = 28, Height = 10, CornerRadius = new CornerRadius(5), Background = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
        var content = new StackPanel(); content.Children.Add(title); content.Children.Add(description); content.Children.Add(swatch);
        var card = new Border { Child = content, Padding = new Thickness(13), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), MinHeight = 78 };
        var button = new Button { Content = card, Padding = new Thickness(0), BorderThickness = new Thickness(0), Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 10, 10) };
        AutomationProperties.SetName(button, PreviewStyleText.Name(brand));
        AutomationProperties.SetHelpText(button, PreviewStyleText.Description(brand));
        button.Click += (_, _) => Load(_draftSession.Switch(Draft, brand));
        button.PreviewKeyDown += (_, args) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            var brands = Enum.GetValues<PreviewBrandStyle>();
            var index = Array.IndexOf(brands, brand);
            var horizontal = FlowDirection == FlowDirection.RightToLeft ? -1 : 1;
            var next = args.Key switch
            {
                Key.Left => index - horizontal, Key.Right => index + horizontal,
                Key.Up => index - Math.Max(1, _choices.ColumnDefinitions.Count),
                Key.Down => index + Math.Max(1, _choices.ColumnDefinitions.Count),
                Key.Home => 0, Key.End => brands.Length - 1, _ => index
            };
            if (next == index) return;
            next = Math.Clamp(next, 0, brands.Length - 1);
            Load(_draftSession.Switch(Draft, brands[next]));
            _cards[brands[next]].Button.Focus();
            args.Handled = true;
        };
        _cards.Add(brand, (button, card, mark, swatch, accent)); _choices.Children.Add(button);
    }
    private void ArrangeColumns()
    {
        int columns = ActualWidth >= 630 ? 3 : ActualWidth >= 420 ? 2 : 1;
        Arrange(_choices, columns); Arrange(_options, ActualWidth >= 400 ? 2 : 1);
        static void Arrange(Grid grid, int columns)
        {
            if (grid.ColumnDefinitions.Count == columns) return;
            grid.ColumnDefinitions.Clear(); grid.RowDefinitions.Clear();
            for (int col = 0; col < columns; col++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int row = 0; row < (grid.Children.Count + columns - 1) / columns; row++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < grid.Children.Count; i++) { Grid.SetColumn(grid.Children[i], i % columns); Grid.SetRow(grid.Children[i], i / columns); }
        }
    }
    private void BuildControlSample()
    {
        _preview.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/XCL2;component/Resources/Themes/PreviewFluent.xaml", UriKind.Relative) });
        _preview.SetResourceReference(EffectProperty, "PreviewCardShadow");
        _preview.SetResourceReference(Border.BackgroundProperty, "PreviewCardBrush");
        _preview.SetResourceReference(Border.BorderBrushProperty, "PreviewCardBorderBrush");
        var sample = new StackPanel(); _preview.Child = sample;
        var islandText = Text(XCL2.App.Services.Loc.T("Str_Legacy_c0997a54270a5f41", "●  预览状态 · 已就绪"), 12); islandText.SetResourceReference(TextBlock.ForegroundProperty, "PreviewIslandTextBrush");
        _islandSample.SetResourceReference(Border.BackgroundProperty, "PreviewIslandBrush"); _islandSample.Child = islandText; sample.Children.Add(_islandSample);
        var heading = Text(XCL2.App.Services.Loc.T("Str_Legacy_4321cab32588a5e4", "让信息清楚，也让风格有特点"), 15, true);
        sample.Children.Add(heading);
        _traits.Margin = new Thickness(0, 7, 0, 12); sample.Children.Add(_traits);
        var input = new TextBox { Text = "XCL2 · Aa 0123", MinHeight = 38, Margin = new Thickness(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap, AcceptsReturn = false };
        AutomationProperties.SetName(input, XCL2.App.Services.Loc.T("Str_Legacy_07ce9a27a3c5c404", "预览输入框，不保存输入内容")); sample.Children.Add(input);
        var actions = new WrapPanel();
        var response = Text(XCL2.App.Services.Loc.T("Str_Legacy_b310e90922f6336e", "按 Tab 可以检查键盘焦点。"), 12); response.Margin = new Thickness(0, 9, 0, 0);
        foreach (var caption in new[] { heading, _traits, response })
        {
            caption.HorizontalAlignment = HorizontalAlignment.Left;
            caption.SetResourceReference(TextBlock.BackgroundProperty, "PreviewLabelBackdropBrush");
        }
        var action = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_594f3a4e99752243", "试试按钮"), Padding = new Thickness(15, 8, 15, 8), Margin = new Thickness(0, 0, 8, 6) };
        AutomationProperties.SetLiveSetting(response, AutomationLiveSetting.Polite);
        // A sample field should never activate the surrounding dialog's default Save button.
        input.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Return && Keyboard.Modifiers == ModifierKeys.None)
            {
                action.Focus();
                args.Handled = true;
            }
        };
        action.SetResourceReference(StyleProperty, "PrimaryButton"); action.Click += (_, _) => response.Text = XCL2.App.Services.Loc.T("Str_Legacy_a72f0973a722facc", "按钮预览成功，未启动游戏或修改设置。");
        actions.Children.Add(action); actions.Children.Add(new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_e939ff0921402bc1", "不可用状态"), IsEnabled = false, Padding = new Thickness(15, 8, 15, 8), Margin = new Thickness(0, 0, 0, 6) });
        sample.Children.Add(actions); sample.Children.Add(response);
    }
    private void Load(PreviewStylePreferences p)
    {
        _loading = true; _brand = p.Brand;
        _rounded.IsChecked = p.RoundedCards; _glass.IsChecked = p.Glass; _waterdrop.IsChecked = p.Waterdrop;
        _island.IsChecked = p.DynamicIsland; _animation.IsChecked = p.AnimateExpansion;
        _radius.Value = p.CardCornerRadius;
        _elevation.SelectedIndex = (int)p.CardElevation;
        _motion.Load(p.PageTransition, p.PageTransitionSpeedPercent, p.PageTransitionDistancePercent);
        _praise.IsChecked = p.ShowPraise; _teasing.IsChecked = p.ShowTeasing; _opacity.Value = 100 - p.SurfaceOpacityPercent;
        _loading = false; RefreshPreview(); ArrangeColumns();
    }
    private PreviewStylePreferences ReadDraft() => PreviewStylePolicy.Normalize(new()
    {
        Brand = _brand, RoundedCards = _rounded.IsChecked == true, Glass = _glass.IsChecked == true,
        Waterdrop = _waterdrop.IsChecked == true, DynamicIsland = _island.IsChecked == true,
        AnimateExpansion = _animation.IsChecked == true, ShowPraise = _praise.IsChecked == true, ShowTeasing = _teasing.IsChecked == true,
        SurfaceOpacityPercent = 100 - (int)_opacity.Value, CardCornerRadius = (int)_radius.Value,
        CardElevation = (PreviewCardElevation)_elevation.SelectedIndex,
        PageTransition = _motion.Transition, PageTransitionSpeedPercent = _motion.Speed, PageTransitionDistancePercent = _motion.Distance
    });
    private void MotionSettingsChanged()
    {
        if (Dispatcher.HasShutdownStarted) return;
        if (Dispatcher.CheckAccess()) _motion.RefreshAvailability();
        else Dispatcher.BeginInvoke(new Action(_motion.RefreshAvailability));
    }
    private void SystemAppearanceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast) && !Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(RefreshAppearancePreview));
    }
    private void UpdateWallpaperSample() => _wallpaper.Visual =
        IsLoaded && !SystemParameters.HighContrast && _wallpaperOwner is { HasMovingWallpaper: false } owner
            ? owner.CustomBackgroundSurface : null;

    private void RefreshAppearancePreview() => RefreshPreview(reportDraftChange: false);
    private void RefreshPreview() => RefreshPreview(reportDraftChange: true);
    private void RefreshPreview(bool reportDraftChange)
    {
        if (_loading) return;
        var p = Draft;
        UpdateWallpaperSample();
        bool lowPerformance = ConfigService.Active?.Config.LowPerformanceMode ?? false;
        bool effects = PreviewStylePolicy.MaterialEffectsAllowed(lowPerformance, WindowsCompatibilityService.Current.IsEnabled, SystemParameters.HighContrast);
        _previewResources.Apply(_preview, p, enabled: true, lowPerformance: lowPerformance, publishFallbacks: false);
        _preview.CornerRadius = new CornerRadius(PreviewStylePolicy.CardRadius(p));
        _traits.Text = PreviewStyleText.Traits(p);
        _traits.Visibility = _traits.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _opacityLabel.Text = $"{AutomationProperties.GetName(_opacity)}  {100 - p.SurfaceOpacityPercent}%";
        _opacity.IsEnabled = p.Glass && !SystemParameters.HighContrast;
        _radius.IsEnabled = _radiusLabel.IsEnabled = p.RoundedCards;
        _radiusLabel.Content = p.CardCornerRadius == 0
            ? Loc.F("Str_Preview_CornerFromStyle", "卡片圆角 · 跟随预设（{0}）", PreviewStylePolicy.PresetRadius(p.Brand))
            : Loc.F("Str_Preview_CornerValue", "卡片圆角 · {0}", p.CardCornerRadius);
        _elevation.IsEnabled = effects;
        _islandSample.Visibility = p.DynamicIsland ? Visibility.Visible : Visibility.Collapsed;
        _effectStatus.Text = SystemParameters.HighContrast ? XCL2.App.Services.Loc.T("Str_Legacy_ecfa494e0b5cc508", "当前环境使用清晰背景；已保留你的材质选择。") : p.Glass ? XCL2.App.Services.Loc.T("Str_Legacy_b70d20315709f8e5", "卡片保留通透感，输入框、按钮和文字保持清晰。") : XCL2.App.Services.Loc.T("Str_Legacy_3019835a7bcc1939", "当前使用清晰的不透明背景。");
        foreach (var (brand, item) in _cards)
        {
            bool selected = brand == p.Brand;
            var palette = PreviewStylePolicy.Palette(brand, ThemeService.CurrentIsDarkMode);
            static SolidColorBrush Brush(uint color) => new(Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color));
            item.Swatch.Background = SystemParameters.HighContrast ? SystemColors.WindowBrush : Brush(palette.Card);
            item.Swatch.BorderBrush = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : Brush(palette.Border);
            item.Accent.Background = SystemParameters.HighContrast ? SystemColors.HighlightBrush : Brush(palette.Accent);
            item.Card.SetResourceReference(Border.BackgroundProperty, selected ? "GlowSoftBrush" : "PanelBrush");
            item.Card.SetResourceReference(Border.BorderBrushProperty, selected ? "AccentBrush" : "DividerBrush");
            item.Card.BorderThickness = new Thickness(selected ? 2 : 1);
            item.Mark.Text = selected ? XCL2.App.Services.Loc.T("Str_Legacy_2da974d37adc81ad", "已选") : "";
            AutomationProperties.SetItemStatus(item.Button, selected ? XCL2.App.Services.Loc.T("Str_Legacy_60a4ff74899dd85c", "当前选中") : XCL2.App.Services.Loc.T("Str_Legacy_68e368103d9f91bd", "未选中"));
        }
        if (reportDraftChange) DraftChanged?.Invoke();
    }
}
