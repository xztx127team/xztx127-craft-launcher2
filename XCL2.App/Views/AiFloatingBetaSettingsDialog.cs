using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using XCL2.App.Services;
using XCL2.App.Models;

namespace XCL2.App.Views;

internal readonly record struct AiFloatingActivation(bool Visible, bool OptIn, bool Acknowledged);

internal sealed class AiFloatingBetaSettingsDialog : Window
{
    private readonly AiFloatingBetaSettings _draft;
    private readonly ComboBox _style = new();
    private readonly ComboBox _scope = new();
    private readonly ComboBox _size = new();
    private readonly CheckBox _lockPosition = new() { Content = Loc.T("Str_AiSettings_LockPosition", "锁定桌面悬浮球位置"), Margin = new Thickness(0, 0, 0, 8) };
    private readonly CheckBox _visible = new() { Content = Loc.T("Str_Legacy_22b337b77572307d", "显示右下角常驻 AI 悬浮按钮"), Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBox _color = new();
    private readonly CheckBox _ballTopmost = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_4bbfedefb5238bed", "桌面悬浮球置顶"), Margin = new Thickness(0, 8, 0, 4) };
    private readonly CheckBox _chatTopmost = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_653d1abdca30e8c3", "桌面聊天窗口置顶"), Margin = new Thickness(0, 4, 0, 8) };
    private readonly TextBox _image = new() { IsReadOnly = true };
    private readonly Button _preview = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Action<AiFloatingBetaSettings, AiFloatingActivation> _save;
    private readonly CheckBox _tryBeta = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_0e7763d1db1ce708", "试用独立悬浮聊天窗口"), Margin = new Thickness(0, 6, 0, 4) };
    private readonly CheckBox _acceptBeta = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_3b50f236ab493fa9", "我了解这是预览功能，愿意参与试用"), Margin = new Thickness(0, 0, 0, 8) };

    internal AiFloatingBetaSettingsDialog(Window owner, AiFloatingBetaSettings current, AiFloatingActivation activation,
        Action<AiFloatingBetaSettings, AiFloatingActivation> save)
    {
        _draft = current.Copy();
        _visible.IsChecked = activation.Visible;
        _tryBeta.IsChecked = activation.OptIn;
        _acceptBeta.IsChecked = activation.Acknowledged;
        _save = save;
        Owner = owner;
        Title = Loc.T("Str_AiSettings_Floating", "AI 悬浮球设置");
        var work = SystemParameters.WorkArea;
        Width = Math.Min(500, work.Width);
        Height = Math.Min(710, work.Height);
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "PanelBrush");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        var layout = new DockPanel();
        Content = layout;
        var footer = new StackPanel { Margin = new Thickness(16, 4, 16, 12) };
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        var body = new StackPanel { Margin = new Thickness(20, 12, 20, 8) };
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, PanningMode = PanningMode.VerticalOnly };
        ScrollWheelBehavior.SetEnableFastWheel(scroll, true);
        layout.Children.Add(scroll);
        body.Children.Add(_visible);
        body.Children.Add(new TextBlock { Text = Loc.T("Str_AiSettings_DetachedChat", "独立聊天窗口（预览）"), FontWeight = FontWeights.SemiBold });
        body.Children.Add(_tryBeta);
        body.Children.Add(_acceptBeta);
        body.Children.Add(new TextBlock { Text = Loc.T("Str_Legacy_f0159cabe967adb6", "可以只保存外观，继续使用普通悬浮球。"), TextWrapping = TextWrapping.Wrap });
        foreach (var pair in new[] { (AiFloatingBallStyle.Circle, Loc.T("Str_AiSettings_Circle", "圆形")),
            (AiFloatingBallStyle.RoundedSquare, Loc.T("Str_AiSettings_RoundedSquare", "圆角方形")),
            (AiFloatingBallStyle.Outline, Loc.T("Str_AiSettings_Outline", "描边圆形")) })
            _style.Items.Add(new ComboBoxItem { Content = pair.Item2, Tag = pair.Item1 });
        _style.SelectedItem = _style.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, _draft.Style)) ?? _style.Items[0];
        foreach (var pair in new[] { (AiFloatingBallScope.Launcher, Loc.T("Str_AiSettings_InLauncher", "启动器内")),
            (AiFloatingBallScope.Desktop, Loc.T("Str_AiSettings_OnDesktop", "桌面上")) })
            _scope.Items.Add(new ComboBoxItem { Content = pair.Item2, Tag = pair.Item1 });
        _scope.SelectedItem = _scope.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, _draft.Scope)) ?? _scope.Items[0];
        foreach (var percent in new[] { 80, 100, 120, 140, 160, _draft.ScalePercent }.Distinct().Order())
            _size.Items.Add(new ComboBoxItem { Content = percent.ToString("0") + "%", Tag = percent, IsSelected = percent == _draft.ScalePercent });
        _color.Text = _draft.Color;
        _image.Text = _draft.ImagePath;
        _style.ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_178dc3b1b8a04860", "圆形、圆角方形和描边样式会实时显示在下方预览中；保存后应用到悬浮球。");
        _scope.ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_e95217b0dc303500", "启动器内部显示会随主窗口一起隐藏；桌面模式是独立悬浮窗，可拖动并记住位置。");
        _color.ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_045691120946150a", "输入 #RRGGBB；也可用 #AARRGGBB 设置透明度（AA 至少为 40）。修改后可在下方预览。");
        _ballTopmost.ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_c0ecc65516a9d92d", "仅控制桌面悬浮球是否保持在其他普通窗口上方。");
        _chatTopmost.ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_b620a1181ad88510", "单独控制桌面聊天窗口的置顶状态，与悬浮球置顶互不影响。");
        _image.ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_f27218448dab5997", "自定义图片会替换球内的 AI 文字。保存时复制到启动器数据目录，移动原图后仍可显示。");
        AddField(body, XCL2.App.Services.Loc.T("Str_Legacy_914e83e9e83b3598", "悬浮球样式"), _style);
        AddField(body, XCL2.App.Services.Loc.T("Str_Legacy_c4b21b202fbbf18a", "显示范围"), _scope);
        AddField(body, Loc.T("Str_AiSettings_BallSize", "悬浮球大小"), _size);
        _lockPosition.IsChecked = _draft.LockDesktopPosition;
        body.Children.Add(_lockPosition);
        _ballTopmost.IsChecked = _draft.BallTopmost;
        _chatTopmost.IsChecked = _draft.ChatTopmost;
        body.Children.Add(_ballTopmost); body.Children.Add(_chatTopmost);
        var colors = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
        foreach (var (hex, name) in new[]
        {
            ("#3B82F6", Loc.T("Str_Legacy_b4f5d7e73e616e1b", "蓝色")), ("#6366F1", Loc.T("Str_Legacy_3e39aa6ed2bed859", "紫色")),
            ("#8B5CF6", Loc.T("Str_Legacy_3e39aa6ed2bed859", "紫色")), ("#DB2777", Loc.T("Str_Legacy_a4ca0f6ef4ea951f", "粉色")),
            ("#EF4444", Loc.T("Str_Legacy_54ebe19888a17e9b", "红色")), ("#F97316", Loc.T("Str_Theme_Orange", "亮橙色")),
            ("#D97706", Loc.T("Str_Theme_WarmYellow", "暖黄色")), ("#16A34A", Loc.T("Str_Legacy_ef6230feca0301e4", "绿色")),
            ("#0D9488", Loc.T("Str_Legacy_494e00b98bc51b54", "青色")), ("#0891B2", Loc.T("Str_Legacy_b4f5d7e73e616e1b", "蓝色")),
            ("#475569", Loc.T("Str_Legacy_a121eebf31a629ad", "深灰")), ("#18181B", Loc.T("Str_Legacy_4124a87eb58ea0d6", "黑色"))
        })
        {
            AiFloatingBallAppearance.TryColor(hex, out var shade);
            var swatch = new Button { Width = 30, Height = 30, Margin = new Thickness(0, 0, 6, 6),
                Background = new System.Windows.Media.SolidColorBrush(shade), ToolTip = XCL2.App.Services.Loc.F("Str_Legacy_0ec8a2938f2ea74c", "{0} · {1}，点击预览此颜色", (name), (hex)),
                Content = "●", Foreground = new System.Windows.Media.SolidColorBrush(shade) };
            System.Windows.Automation.AutomationProperties.SetName(swatch, $"{name} {hex}");
            swatch.Click += (_, _) => _color.Text = hex;
            colors.Children.Add(swatch);
        }
        var colorPicker = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_75222d7a099969d9", "颜色图…"), ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_99b1946fe0844ce4", "打开颜色选择器，可在颜色图中选色或输入自定义 RGB 数值。"), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 0, 6) };
        colorPicker.Click += (_, _) =>
        {
            using var picker = new System.Windows.Forms.ColorDialog { FullOpen = true, AnyColor = true };
            if (AiFloatingBallAppearance.TryColor(_color.Text, out var shade)) picker.Color = System.Drawing.Color.FromArgb(shade.R, shade.G, shade.B);
            if (picker.ShowDialog(new NativeOwner(this)) == System.Windows.Forms.DialogResult.OK)
                _color.Text = $"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";
        };
        colors.Children.Add(colorPicker);
        AddField(body, XCL2.App.Services.Loc.T("Str_Legacy_2c5082a8427e688a", "颜色预设与颜色图"), colors);
        AddField(body, XCL2.App.Services.Loc.T("Str_Legacy_5f911dc0169b45f9", "颜色（#RRGGBB 或 #AARRGGBB）"), _color);
        var imageRow = new Grid();
        imageRow.ColumnDefinitions.Add(new ColumnDefinition());
        imageRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        imageRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        imageRow.Children.Add(_image);
        var choose = new Button { Content = XCL2.App.Services.Loc.T("Str_TitleBar_ChooseImage", "选择图片"), ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_8f2ae15a801cacbf", "选择本地图片作为悬浮球图案，文件不能超过 10 MB。"), Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(9, 5, 9, 5) };
        Grid.SetColumn(choose, 1); imageRow.Children.Add(choose);
        var clear = new Button { Content = XCL2.App.Services.Loc.T("Str_Ui_Clear", "清除"), ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_02c5f37a8427f9d7", "恢复球内的 AI 文字，保留当前颜色和形状。"), Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(9, 5, 9, 5) };
        Grid.SetColumn(clear, 2); imageRow.Children.Add(clear);
        AddField(body, XCL2.App.Services.Loc.T("Str_Legacy_c66a84048956090b", "球内图片（可选，最多 10 MB）"), imageRow);
        choose.Click += (_, _) => ChooseImage();
        clear.Click += (_, _) => { _image.Text = ""; UpdatePreview(); };
        _preview.HorizontalAlignment = HorizontalAlignment.Center;
        _preview.Margin = new Thickness(0, 8, 0, 10);
        _preview.Focusable = false;
        _preview.IsHitTestVisible = false;
        body.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_b48e398abb0181ae", "外观预览"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) });
        body.Children.Add(_preview);
        footer.Children.Add(_status);
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 6, 0, 0) };
        var cancel = new Button { Content = XCL2.App.Services.Loc.T("Str_Common_Cancel", "取消"), IsCancel = true, Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(0, 0, 8, 0) };
        var apply = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_f30644c9086c8338", "保存并应用"), IsDefault = true, Padding = new Thickness(16, 7, 16, 7) };
        buttons.Children.Add(cancel); buttons.Children.Add(apply); footer.Children.Add(buttons);
        cancel.Click += (_, _) => Close();
        apply.Click += (_, _) => Save();
        _tryBeta.Checked += (_, _) => UpdatePreview();
        _tryBeta.Unchecked += (_, _) => UpdatePreview();
        _acceptBeta.Checked += (_, _) => UpdatePreview();
        _acceptBeta.Unchecked += (_, _) => UpdatePreview();
        _size.SelectionChanged += (_, _) => UpdatePreview();
        _scope.SelectionChanged += (_, _) => UpdatePreview();
        _style.SelectionChanged += (_, _) => UpdatePreview();
        _color.TextChanged += (_, _) => UpdatePreview();
        UpdatePreview();
    }

    private sealed class NativeOwner : System.Windows.Forms.IWin32Window
    {
        public IntPtr Handle { get; }
        internal NativeOwner(Window owner) => Handle = new System.Windows.Interop.WindowInteropHelper(owner).Handle;
    }

    private static void AddField(Panel body, string label, UIElement control)
    {
        System.Windows.Automation.AutomationProperties.SetName(control, label);
        body.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = label, Margin = new Thickness(0, 8, 0, 5), FontWeight = FontWeights.SemiBold });
        body.Children.Add(control);
    }

    private void ChooseImage()
    {
        var picker = new OpenFileDialog { Title = XCL2.App.Services.Loc.T("Str_Legacy_8ac6933fc5c43446", "选择悬浮球图片"), CheckFileExists = true,
            Filter = XCL2.App.Services.Loc.T("Str_Legacy_44bf04156e0e092f", "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|所有文件|*.*") };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            if (AiFloatingBallAppearance.ReadImage(picker.FileName) == null) throw new InvalidDataException(XCL2.App.Services.Loc.T("Str_Legacy_0403a61dcc405a94", "无法读取所选图片。"));
            _image.Text = picker.FileName;
            _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_b16b3e40bc0d30a0", "✓ 已选择图片，保存后会保留一份副本。");
            UpdatePreview();
        }
        catch (Exception ex) { _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_1edcd18dd8fa1100", "图片不可用：{0}", (ex.Message)); }
    }

    private void UpdatePreview()
    {
        _draft.Style = (_style.SelectedItem as ComboBoxItem)?.Tag is AiFloatingBallStyle style ? style : AiFloatingBallStyle.Circle;
        _draft.Color = _color.Text.Trim();
        _draft.ImagePath = _image.Text;
        _draft.ScalePercent = (_size.SelectedItem as ComboBoxItem)?.Tag is int percent ? percent : 100;
        _draft.Scope = (_scope.SelectedItem as ComboBoxItem)?.Tag is AiFloatingBallScope scope ? scope : AiFloatingBallScope.Launcher;
        _scope.IsEnabled = _tryBeta.IsChecked == true && _acceptBeta.IsChecked == true;
        bool desktop = _scope.IsEnabled && _draft.Scope == AiFloatingBallScope.Desktop;
        _ballTopmost.IsEnabled = _chatTopmost.IsEnabled = _lockPosition.IsEnabled = desktop;
        AiFloatingBallAppearance.Apply(_preview, _draft, _draft.ButtonSize(desktop));
    }

    private void Save()
    {
        if (!AiFloatingBallAppearance.TryColor(_color.Text, out _))
        {
            _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_9c3b2f6a9e6488b0", "请填写有效的十六进制颜色，透明度需不低于 25%。");
            _color.Focus();
            return;
        }
        try
        {
            UpdatePreview();
            _draft.BallTopmost = _ballTopmost.IsChecked == true;
            _draft.ChatTopmost = _chatTopmost.IsChecked == true;
            _draft.LockDesktopPosition = _lockPosition.IsChecked == true;
            if (!string.IsNullOrWhiteSpace(_draft.ImagePath))
            {
                if (AiFloatingBallAppearance.ReadImage(_draft.ImagePath) == null) throw new InvalidDataException(XCL2.App.Services.Loc.T("Str_Legacy_a5ad4a98b1e7ba9a", "所选图片已不存在，请重新选择或清除。"));
                var bytes = File.ReadAllBytes(_draft.ImagePath);
                var directory = Path.Combine(App.DataDir, "ai-floating-assets");
                Directory.CreateDirectory(directory);
                var asset = Path.Combine(directory, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() + Path.GetExtension(_draft.ImagePath).ToLowerInvariant());
                if (!File.Exists(asset)) File.WriteAllBytes(asset, bytes);
                _draft.ImagePath = asset;
            }
            _save(_draft, new AiFloatingActivation(_visible.IsChecked == true, _tryBeta.IsChecked == true, _acceptBeta.IsChecked == true));
            DialogResult = true;
        }
        catch (Exception ex) { _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_23f1b0daf05c7066", "保存失败：{0}", (ex.Message)); }
    }
}
