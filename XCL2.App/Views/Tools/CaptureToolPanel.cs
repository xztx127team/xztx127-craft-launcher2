using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views.Tools;

public sealed partial class CaptureToolPanel : UserControl
{
    private readonly MainWindow _owner;
    private readonly CaptureSettings _settings;
    private readonly List<Action> _read = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private readonly ComboBox _windows = new() { MinWidth = 240, MaxWidth = 650, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button _shot = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_aab2e0e5e7add247", "截屏 / 连续截屏") };
    private readonly Button _record = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_5dab4ebc56f1d9a2", "开始录屏") };
    private readonly Button _stop = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_1fd445117bf4205c", "停止录屏 / 取消等待") };
    private readonly Button _regionShot = new() { Content = Loc.T("Str_Capture_QuickRegion", "框选截图"), ToolTip = Loc.T("Str_Capture_QuickRegionTip", "框选后立即截取一张，沿用当前图片格式和标注，不改变默认捕获范围。") };
    private readonly TabControl _tabs = new();
    private readonly TextBlock _shortcuts = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
    private bool _selectingRegion;
    private StackPanel _group = null!;
    private readonly TextBox _regionX, _regionY, _regionWidth, _regionHeight;

    public CaptureToolPanel(MainWindow owner)
    {
        _owner = owner; _settings = owner.ConfigService.Config.Capture.Copy();
        var layout = new Grid { Margin = new Thickness(8, 8, 12, 8) };
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        Content = layout;
        var header = new StackPanel();
        layout.Children.Add(header);
        header.Children.Add(new TextBlock { Text = Loc.T("Str_Legacy_48f9487728d3bfed", "截屏录屏"), FontSize = 20, FontWeight = FontWeights.Bold });
        header.Children.Add(_status);
        var actions = new WrapPanel(); header.Children.Add(actions);
        foreach (var button in new[] { _shot, _regionShot, _record, _stop })
        {
            button.Margin = new Thickness(0, 0, 8, 6);
            button.Padding = new Thickness(12, 6, 12, 6);
            actions.Children.Add(button);
        }
        _shot.Click += async (_, _) => await Start(false);
        _record.Click += async (_, _) => await Start(true);
        _stop.Click += (_, _) => owner.CaptureCoordinator.Service.Stop();
        Grid.SetRow(_tabs, 1);
        layout.Children.Add(_tabs);
        var root = AddSettingsTab(Loc.T("Str_Capture_TargetTab", "范围与时机"));
        var shotTab = AddSettingsTab(Loc.T("Str_Capture_ShotsTab", "截图"));
        var videoTab = AddSettingsTab(Loc.T("Str_Capture_VideoTab", "录屏"));
        var outputTab = AddSettingsTab(Loc.T("Str_Capture_SaveTab", "保存与通知"));
        _tabs.Items.Add(new TabItem { Header = Loc.T("Str_Capture_RecentTab", "最近文件"), Content = new CaptureRecentFilesPanel(owner.CaptureCoordinator) });

        Group(root, Loc.T("Str_Legacy_03e43e8e72942e98", "捕获范围与时机"), true);
        var scope = Choice(Loc.T("Str_Legacy_c808f5976d5d852e", "捕获范围"), _settings.Scope, new[] { Loc.T("Str_Legacy_bd1b851d3ba3ab38", "整个所选屏幕"), Loc.T("Str_Legacy_6b3c131e50854f27", "所选屏幕的矩形区域"), Loc.T("Str_Legacy_0fd532652f7c0174", "只捕获所选窗口") }, v => _settings.Scope = v);
        var scopeGroup = _group;
        var screens = Array.Empty<System.Windows.Forms.Screen>();
        var display = new ComboBox { MinWidth = 240, HorizontalAlignment = HorizontalAlignment.Left };
        void RefreshDisplays()
        {
            var selectedName = display.SelectedIndex >= 0 ? screens[display.SelectedIndex].DeviceName : _settings.DisplayDevice;
            var current = System.Windows.Forms.Screen.AllScreens;
            if (screens.Select(d => (d.DeviceName, d.Bounds, d.Primary)).SequenceEqual(current.Select(d => (d.DeviceName, d.Bounds, d.Primary)))) return;
            screens = current;
            display.ItemsSource = screens.Select(d => $"{d.DeviceName} · {d.Bounds.Width}×{d.Bounds.Height}{(d.Primary ? " · ★" : "")}").ToArray();
            display.SelectedIndex = string.IsNullOrEmpty(selectedName) ? Array.FindIndex(screens, d => d.Primary)
                : Array.FindIndex(screens, d => d.DeviceName == selectedName);
        }
        RefreshDisplays();
        display.DropDownOpened += (_, _) => RefreshDisplays();
        var displayFields = Subgroup(scopeGroup);
        Field(XCL2.App.Services.Loc.T("Str_Legacy_276cc3a6ebc07a58", "屏幕（区域坐标相对此屏幕左上角，单位为物理像素）"), display);
        _read.Add(() =>
        {
            if (display.SelectedIndex >= 0) _settings.DisplayDevice = screens[display.SelectedIndex].DeviceName;
            else if (_settings.Scope != CaptureScope.Window) throw new ArgumentException(Loc.T("Str_Legacy_c64ae00a603f0aca", "请选择屏幕。"));
        });
        var windowFields = Subgroup(scopeGroup);
        Field(XCL2.App.Services.Loc.T("Str_Legacy_2a6ab23cd835e33a", "目标窗口（仅本次会话使用，不保存窗口句柄）"), _windows);
        var refresh = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_4f1938430fa53719", "刷新窗口列表"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 10) };
        _group.Children.Add(refresh); refresh.Click += (_, _) => RefreshWindows(); RefreshWindows();
        _windows.SelectionChanged += (_, _) => owner.CaptureCoordinator.SelectedWindow = _windows.SelectedItem as CaptureWindow;
        var regionFields = Subgroup(scopeGroup);
        _regionX = Number(XCL2.App.Services.Loc.T("Str_Legacy_97458ebcecdfe804", "区域 X"), _settings.RegionX, v => _settings.RegionX = v);
        _regionY = Number(XCL2.App.Services.Loc.T("Str_Legacy_5d5b488fb9907467", "区域 Y"), _settings.RegionY, v => _settings.RegionY = v);
        _regionWidth = Number(XCL2.App.Services.Loc.T("Str_Legacy_ade46d019262ff86", "区域宽度"), _settings.RegionWidth, v => _settings.RegionWidth = v);
        _regionHeight = Number(XCL2.App.Services.Loc.T("Str_Legacy_c542aef8d6e51d8a", "区域高度"), _settings.RegionHeight, v => _settings.RegionHeight = v);
        var region = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_2ea96843f19a73c3", "在屏幕上框选区域"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 10) };
        _group.Children.Add(region);
        region.Click += (_, _) =>
        {
            if (PickRegion() is not { } selection) return;
            _regionX.Text = selection.X.ToString(CultureInfo.InvariantCulture);
            _regionY.Text = selection.Y.ToString(CultureInfo.InvariantCulture);
            _regionWidth.Text = selection.Width.ToString(CultureInfo.InvariantCulture);
            _regionHeight.Text = selection.Height.ToString(CultureInfo.InvariantCulture);
            scope.SelectedIndex = (int)CaptureScope.Region;
        };
        _regionShot.Click += async (_, _) =>
        {
            _selectingRegion = true;
            RefreshStatus();
            try
            {
                if (PickRegion() is not { } selection) return;
                var settings = ReadSettings();
                if (settings == null) return;
                settings.Scope = CaptureScope.Region;
                settings.DisplayDevice = screens[display.SelectedIndex].DeviceName;
                settings.RegionX = selection.X; settings.RegionY = selection.Y;
                settings.RegionWidth = selection.Width; settings.RegionHeight = selection.Height;
                settings.ScreenshotCount = 1; settings.DelaySeconds = 0; settings.WaitForWindowFocus = false;
                // Allow the desktop compositor to remove the selector before capturing the screen.
                await Task.Delay(150);
                await owner.CaptureCoordinator.StartAsync(settings, false);
            }
            catch (Exception ex) { MessageBoxDialog.ShowWarning(ex.Message, Loc.T("Str_Capture_SnipError", "框选截图失败")); }
            finally { _selectingRegion = false; RefreshStatus(); }
        };
        System.Drawing.Rectangle? PickRegion()
        {
            RefreshDisplays();
            if (display.SelectedIndex < 0)
            {
                _tabs.SelectedIndex = 0;
                scope.SelectedIndex = (int)CaptureScope.Display;
                display.Focus();
                display.IsDropDownOpen = true;
                ToastService.ShowWarning(Loc.T("Str_Capture_ChooseScreen", "请先选择可用的屏幕。"));
                return null;
            }
            var selector = new CaptureRegionWindow(screens[display.SelectedIndex].Bounds) { Owner = owner };
            return selector.ShowDialog() == true ? selector.Selection : null;
        }
        _group = scopeGroup;
        var waitForFocus = Check(Loc.T("Str_Legacy_47a764f4f74bac8d", "切换到目标窗口后开始（若倒计时期间再次离开，取消捕获）"), _settings.WaitForWindowFocus, v => _settings.WaitForWindowFocus = v);
        void UpdateTargetFields()
        {
            bool window = scope.SelectedIndex == (int)CaptureScope.Window;
            displayFields.Visibility = window ? Visibility.Collapsed : Visibility.Visible;
            windowFields.Visibility = window || waitForFocus.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            regionFields.Visibility = scope.SelectedIndex == (int)CaptureScope.Region ? Visibility.Visible : Visibility.Collapsed;
        }
        scope.SelectionChanged += (_, _) => UpdateTargetFields();
        waitForFocus.Checked += (_, _) => UpdateTargetFields();
        waitForFocus.Unchecked += (_, _) => UpdateTargetFields();
        UpdateTargetFields();
        Number(XCL2.App.Services.Loc.T("Str_Legacy_faa3992f311140b8", "开始延时 / 倒计时（秒，0–3600）"), _settings.DelaySeconds, v => _settings.DelaySeconds = v);
        Number(XCL2.App.Services.Loc.T("Str_Legacy_a1baed58b85afd08", "等待窗口出现或获得焦点的超时（秒，5–3600）"), _settings.WindowWaitSeconds, v => _settings.WindowWaitSeconds = v);
        Check(XCL2.App.Services.Loc.T("Str_Legacy_7c50287d909a3e2d", "通过本启动器开启游戏时自动录屏（只录该游戏窗口，退出时停止）"), _settings.AutoRecordGame, v => _settings.AutoRecordGame = v);
        Note(_group, XCL2.App.Services.Loc.T("Str_Legacy_de1975a437c060c7", "自动录屏需要保存设置后生效；每次仅允许一个捕获任务。已有任务时新游戏不会抢占录制。游戏窗口最长等待上方设定时长。"), true);

        Check(Loc.T("Str_Capture_ShortcutPreference", "启用全局截屏录屏快捷键（保存后生效）"), _settings.EnableGlobalShortcuts, v => _settings.EnableGlobalShortcuts = v);
        _shortcuts.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _group.Children.Add(_shortcuts);
        Group(shotTab, Loc.T("Str_Legacy_ce7e6833d1442476", "截图与连续截屏"), true);
        var imageFormat = Choice(XCL2.App.Services.Loc.T("Str_Legacy_aed6fdc4c2e4ee16", "图片格式"), _settings.ImageFormat, new[] { XCL2.App.Services.Loc.T("Str_Legacy_b30e272cb61538fa", "PNG（无损）"), "JPEG", "BMP", "TIFF" }, v => _settings.ImageFormat = v);
        Number(XCL2.App.Services.Loc.T("Str_Legacy_b7d003d6addff80d", "连续截屏张数（1–1000）"), _settings.ScreenshotCount, v => _settings.ScreenshotCount = v);
        Number(XCL2.App.Services.Loc.T("Str_Legacy_f226d9d75594275b", "两张截屏之间的等待（秒，1–3600）"), _settings.ScreenshotIntervalSeconds, v => _settings.ScreenshotIntervalSeconds = v);
        Note(_group, XCL2.App.Services.Loc.T("Str_Legacy_cd5a0eef8379ae2d", "连拍结束或取消后，会在启动器内汇总本次已保存的所有图片。间隔从上一张写入完成时计算。"), true);

        Size ReferenceSize()
        {
            if (scope.SelectedIndex == (int)CaptureScope.Region &&
                int.TryParse(_regionWidth.Text, out int w) && int.TryParse(_regionHeight.Text, out int h) && w > 0 && h > 0)
                return new Size(w, h);
            if (display.SelectedIndex >= 0 && scope.SelectedIndex != (int)CaptureScope.Window)
            {
                var bounds = screens[display.SelectedIndex].Bounds;
                return new Size(bounds.Width, bounds.Height);
            }
            return new Size(16, 9);
        }
        AddScreenshotControls(shotTab, imageFormat, ReferenceSize);
        AddRecordingControls(videoTab);

        Group(outputTab, Loc.T("Str_Legacy_1a7e03920e9b4b30", "保存位置"), true);
        var folder = Text(XCL2.App.Services.Loc.T("Str_Legacy_e1e41ff6d59fa3b0", "默认保存文件夹"), _settings.SaveDirectory, v => _settings.SaveDirectory = v);
        var browse = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_119c94f38e6909bc", "选择文件夹"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 10) };
        _group.Children.Add(browse);
        browse.Click += (_, _) => { var dlg = new Microsoft.Win32.OpenFolderDialog { Title = XCL2.App.Services.Loc.T("Str_Legacy_b91fdddef2decabf", "选择截屏录屏默认保存文件夹") }; if (dlg.ShowDialog(owner) == true) folder.Text = dlg.FolderName; };
        Check(Loc.T("Str_Capture_PickAfterSaving", "完成后选择最终保存位置（连拍只询问一次文件夹）"), _settings.AskSaveLocation, v => _settings.AskSaveLocation = v);
        Text(Loc.T("Str_Capture_FilePrefix", "文件名前缀"), _settings.FileNamePrefix, v => _settings.FileNamePrefix = v);
        Check(Loc.T("Str_Capture_GroupType", "按录屏和截屏分文件夹"), _settings.GroupByCaptureType, v => _settings.GroupByCaptureType = v);
        Check(Loc.T("Str_Capture_GroupDate", "按拍摄日期分文件夹"), _settings.GroupByDate, v => _settings.GroupByDate = v);
        Check(Loc.T("Str_Capture_GroupBurst", "每组连续截屏保存到单独的文件夹"), _settings.SeparateBurstFolder, v => _settings.SeparateBurstFolder = v);
        Check(Loc.T("Str_Capture_CopyLast", "截屏后自动复制图片到剪贴板（连拍取最后一张）"), _settings.CopyLastScreenshot, v => _settings.CopyLastScreenshot = v);
        Check(Loc.T("Str_Capture_CopyMovie", "录屏后复制视频文件，可直接粘贴到文件夹"), _settings.CopyRecordingFile, v => _settings.CopyRecordingFile = v);
        Check(Loc.T("Str_Capture_ShowResult", "捕获完成后弹窗询问是否打开文件夹"), _settings.ShowCompletionDialog, v => _settings.ShowCompletionDialog = v);
        Note(_group, Loc.T("Str_Capture_ResultHint", "取消另存时保留原文件。关闭完成弹窗后，仍会显示保存或处理错误。"), true);

        Group(videoTab, Loc.T("Str_Legacy_a9140a6b5134a350", "声音与隐私"), true);
        Check(XCL2.App.Services.Loc.T("Str_Legacy_3197bd0e98c13d62", "录制系统播放声音（全系统输出，不仅限所选窗口）"), _settings.RecordSystemAudio, v => _settings.RecordSystemAudio = v);
        var microphone = Check(XCL2.App.Services.Loc.T("Str_Legacy_38e5d53e3f3fe369", "录制环境麦克风声音"), _settings.RecordMicrophone && _settings.MicrophoneConsent, v => _settings.RecordMicrophone = v);
        microphone.Checked += (_, _) =>
        {
            bool consent = MessageBoxDialog.ShowConfirm(XCL2.App.Services.Loc.T("Str_Legacy_864d0be371faf14a", "此项设置涉及隐私，会录下环境声音、对话及麦克风可听到的内容。除了确实需要使用它，建议不要开启。开启后，自动游戏录屏也会使用麦克风。\n\n确认开启麦克风录音？"), XCL2.App.Services.Loc.T("Str_Legacy_ef141c327b707b00", "麦克风隐私提示"));
            _settings.MicrophoneConsent = consent; if (!consent) microphone.IsChecked = false;
        };
        microphone.Unchecked += (_, _) => _settings.MicrophoneConsent = false;
        Choice(Loc.T("Str_Legacy_a0e88a619660b818", "音频格式"), _settings.AudioFormat,
            new[] { Loc.T("Str_Legacy_c1cf350b55b2bd20", "AAC · MP4（内置）"), "FLAC · MKV", "Opus · MKV" }, v => _settings.AudioFormat = v);
        Note(_group, Loc.T("Str_Capture_ArchiveAudio", "AAC 直接保存为 MP4。MKV 从原始混音生成音轨，FLAC 无损保存，Opus 压缩保存。录制 MKV 需要临时空间（双声道约 11 MiB/分钟，单声道约 5.5 MiB/分钟），完成后自动清理。取消导出或转换失败时保留原始 MP4。"), true);
        Number(XCL2.App.Services.Loc.T("Str_Legacy_96035ada84dbd6b1", "音频码率（96 / 128 / 160 / 192 kbps）"), _settings.AudioKbps, v => _settings.AudioKbps = v);
        Check(XCL2.App.Services.Loc.T("Str_Legacy_77ecc7bac04bac56", "音频单声道（关闭则双声道）"), _settings.MonoAudio, v => _settings.MonoAudio = v);
        Group(videoTab, Loc.T("Str_Legacy_584d9d18ec692dec", "视频画质与资源占用"), false);
        Choice(XCL2.App.Services.Loc.T("Str_Legacy_424659c45a295f13", "视频编码"), _settings.VideoCodec, new[] { XCL2.App.Services.Loc.T("Str_Legacy_27df1933901d9ffa", "H.264 / AVC（兼容性优先）"), XCL2.App.Services.Loc.T("Str_Legacy_b33fb0f663f9ee07", "H.265 / HEVC（需要兼容的系统编码器）") }, v => _settings.VideoCodec = v);
        var fps = Number(XCL2.App.Services.Loc.T("Str_Legacy_c2341345f8abe8b0", "帧率（1–120 FPS）"), _settings.FramesPerSecond, v => _settings.FramesPerSecond = v);
        var rate = Number(Loc.T("Str_Capture_Bitrate", "目标视频码率（100–200000 kbps，关闭画质模式时生效）"), _settings.VideoKbps, v => _settings.VideoKbps = v);
        var qualityMode = Check(Loc.T("Str_Capture_QualityMode", "画质模式：根据分辨率、帧率、编码和画质估算视频码率"), _settings.QualityMode, v => _settings.QualityMode = v);
        Number(XCL2.App.Services.Loc.T("Str_Legacy_4a28c42e083667bc", "画质（1–100，数值越低压缩越强，画质模式生效）"), _settings.Quality, v => _settings.Quality = v);
        var width = Number(XCL2.App.Services.Loc.T("Str_Legacy_6c531dced9c8173a", "输出宽度（偶数，原始分辨率填 0）"), _settings.OutputWidth, v => _settings.OutputWidth = v);
        var height = Number(XCL2.App.Services.Loc.T("Str_Legacy_bc7df13b156fa4b9", "输出高度（偶数，原始分辨率填 0）"), _settings.OutputHeight, v => _settings.OutputHeight = v);
        AddVideoPresets(_group, width, height, fps, rate, qualityMode);
        Check(XCL2.App.Services.Loc.T("Str_Legacy_7a46b3c78ead9f0f", "优先使用硬件编码"), _settings.HardwareEncoding, v => _settings.HardwareEncoding = v);
        Number(XCL2.App.Services.Loc.T("Str_Legacy_035c7d90483e6c0d", "内存停止阈值（MiB，256–32768）"), _settings.MemoryLimitMb, v => _settings.MemoryLimitMb = v);
        Note(_group, XCL2.App.Services.Loc.T("Str_Legacy_ca991bbc2c70272f", "按约 200 毫秒间隔监测启动器整个进程的工作集；达到阈值即停止并保存。它是自动停止保护，不是操作系统硬内存上限，不含 GPU 显存，也不能保证瞬时不超限。视频持续写入磁盘，不在内存缓存整段录像。"), true);

        Group(outputTab, Loc.T("Str_Legacy_ed5c30316dd14f60", "屏幕右上角状态提示"), false);
        Check(XCL2.App.Services.Loc.T("Str_Legacy_bb22b5684446ecb3", "录屏成功开始时显示"), _settings.NotifyStarted, v => _settings.NotifyStarted = v);
        Text(XCL2.App.Services.Loc.T("Str_Legacy_0f404d4a6a8063ce", "开始提示文字"), _settings.StartedText, v => _settings.StartedText = v);
        Check(XCL2.App.Services.Loc.T("Str_Legacy_3ad5335b7fc4e1ba", "录屏成功结束并保存时显示"), _settings.NotifyStopped, v => _settings.NotifyStopped = v);
        Text(XCL2.App.Services.Loc.T("Str_Legacy_256279b8f8e0d530", "结束提示文字"), _settings.StoppedText, v => _settings.StoppedText = v);
        Check(XCL2.App.Services.Loc.T("Str_Legacy_da6cd02b54dad235", "截屏成功保存时显示"), _settings.NotifyScreenshot, v => _settings.NotifyScreenshot = v);
        Text(XCL2.App.Services.Loc.T("Str_Legacy_12f49a2755f06a37", "截屏提示文字"), _settings.ScreenshotText, v => _settings.ScreenshotText = v);
        Number(XCL2.App.Services.Loc.T("Str_Legacy_2b259fa81de9e4b0", "事件发生后延迟显示（秒，0–300）"), _settings.NotificationDelaySeconds, v => _settings.NotificationDelaySeconds = v);
        Number(XCL2.App.Services.Loc.T("Str_Legacy_6643cc6215fac776", "提示显示时长（秒，1–30）"), _settings.NotificationDurationSeconds, v => _settings.NotificationDurationSeconds = v);
        Note(_group, XCL2.App.Services.Loc.T("Str_Legacy_afad634cfdacfca8", "提示不抢焦点、可点击穿透；Windows 10 2004 及以上尝试从捕获中排除提示。独占全屏或受保护内容上可能无法显示悬浮提示。"), true);
        var save = new Button { Content = Loc.T("Str_Capture_SaveSettings", "保存设置"), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 6) };
        actions.Children.Add(save);
        save.Click += (_, _) => { if (Save() != null) ToastService.ShowSuccess(Loc.T("Str_Legacy_9c38fb1e13f89707", "截屏录屏设置已保存，下次任务生效。")); };
        Note(videoTab, "旧系统及兼容模式使用 GDI 录屏，保存为 AVI（MJPEG，可含 PCM 音频）。现代系统使用 Windows 图形捕获并保存 MP4。", true);
        Loaded += (_, _) =>
        {
            owner.CaptureCoordinator.Service.Changed += RefreshStatus;
            owner.CaptureCoordinator.PresentationChanged += RefreshStatus;
            owner.CaptureCoordinator.ShortcutStatusChanged += RefreshStatus;
            RefreshStatus();
        };
        Unloaded += (_, _) =>
        {
            owner.CaptureCoordinator.Service.Changed -= RefreshStatus;
            owner.CaptureCoordinator.PresentationChanged -= RefreshStatus;
            owner.CaptureCoordinator.ShortcutStatusChanged -= RefreshStatus;
        };
    }
    private StackPanel AddSettingsTab(string title)
    {
        var panel = new StackPanel { Margin = new Thickness(4, 4, 12, 12), MaxWidth = 880 };
        var scroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _tabs.Items.Add(new TabItem { Header = title, Content = scroll });
        return panel;
    }
    private StackPanel Subgroup(StackPanel parent)
    {
        _group = new StackPanel();
        parent.Children.Add(_group);
        return _group;
    }
    private void RefreshWindows()
    {
        var previous = _windows.SelectedItem as CaptureWindow ?? _owner.CaptureCoordinator.SelectedWindow;
        var windows = CaptureNative.Windows(); _windows.ItemsSource = windows;
        _windows.SelectedItem = windows.FirstOrDefault(w => previous != null && w.Handle == previous.Handle && w.ProcessId == previous.ProcessId);
    }
    private async Task Start(bool video)
    {
        var snapshot = Save();
        if (snapshot != null) await _owner.CaptureCoordinator.StartAsync(snapshot, video, _windows.SelectedItem as CaptureWindow);
    }
    private CaptureSettings? ReadSettings()
    {
        try
        {
            foreach (var read in _read) read();
            _settings.Validate();
            return _settings.Copy();
        }
        catch (Exception ex) { MessageBoxDialog.ShowWarning(ex.Message, Loc.T("Str_Legacy_529833b0f577108b", "请检查截屏录屏设置")); return null; }
    }
    private CaptureSettings? Save()
    {
        var snapshot = ReadSettings();
        if (snapshot == null) return null;
        try
        {
            _owner.ConfigService.Config.Capture = snapshot;
            _owner.ConfigService.Save();
            _owner.CaptureCoordinator.ApplyShortcutPreference(snapshot.EnableGlobalShortcuts);
            return snapshot;
        }
        catch (Exception ex) { MessageBoxDialog.ShowWarning(ex.Message, Loc.T("Str_Capture_SettingsError", "无法保存捕获设置")); return null; }
    }
    private void RefreshStatus()
    {
        var service = _owner.CaptureCoordinator.Service;
        _shortcuts.Text = _owner.CaptureCoordinator.ShortcutStatus;
        _status.Text = _selectingRegion && !service.IsBusy ? Loc.T("Str_Capture_Selecting", "正在框选截图区域…") : service.Status;
        _shot.IsEnabled = _regionShot.IsEnabled = _record.IsEnabled = !_selectingRegion && !service.IsBusy && !_owner.CaptureCoordinator.IsPresenting;
        _stop.Content = service.IsExportingArchive ? Loc.T("Str_Capture_CancelMkv", "取消 MKV 导出")
            : Loc.T("Str_Legacy_1fd445117bf4205c", "停止录屏 / 取消等待");
        _stop.IsEnabled = service.IsBusy;
        RefreshRecordingControls();
    }
    private void Group(Panel root, string title, bool expanded)
    {
        _group = new StackPanel { Margin = new Thickness(12, 8, 12, 8) };
        root.Children.Add(new Expander { Header = title, Content = _group, IsExpanded = expanded, Margin = new Thickness(0, 8, 0, 0) });
    }
    private static void Note(Panel panel, string text, bool secondary)
    {
        var note = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 10), MaxWidth = 800 };
        note.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "TextSecondaryBrush" : "TextPrimaryBrush"); panel.Children.Add(note);
    }
    private void Field(string label, FrameworkElement input)
    {
        _group.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 4) });
        _group.Children.Add(input);
    }
    private TextBox Text(string label, string value, Action<string> assign)
    {
        var input = new TextBox { Text = value, MinWidth = 240, MaxWidth = 650, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(6), ToolTip = label };
        Field(label, input); _read.Add(() => assign(input.Text.Trim())); return input;
    }
    private TextBox Number(string label, int value, Action<int> assign)
    {
        var input = Text(label, value.ToString(CultureInfo.InvariantCulture), text =>
        { if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)) throw new ArgumentException(XCL2.App.Services.Loc.F("Str_Legacy_4cafdc048b4f8613", "{0}必须是整数。", (label))); assign(number); });
        input.Width = 180; input.MinWidth = 180; input.HorizontalAlignment = HorizontalAlignment.Left; return input;
    }
    private CheckBox Check(string label, bool value, Action<bool> assign)
    {
        var input = new CheckBox { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, IsChecked = value, Margin = new Thickness(0, 10, 0, 4) };
        _group.Children.Add(input); _read.Add(() => assign(input.IsChecked == true)); return input;
    }
    private ComboBox Choice<T>(string label, T value, string[] names, Action<T> assign) where T : struct, Enum
    {
        var values = Enum.GetValues<T>();
        var input = new ComboBox { ItemsSource = names, SelectedIndex = Array.IndexOf(values, value), MinWidth = 240, HorizontalAlignment = HorizontalAlignment.Left };
        Field(label, input); _read.Add(() => { if (input.SelectedIndex < 0) throw new ArgumentException(XCL2.App.Services.Loc.F("Str_Legacy_b82ae307a1766a13", "请选择{0}", (label))); assign(values[input.SelectedIndex]); });
        return input;
    }
}
