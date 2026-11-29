using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views.Tools;

public sealed partial class CaptureToolPanel
{
    private readonly Button _pauseRecording = new() { Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(0, 0, 8, 8) };

    private void AddRecordingControls(StackPanel root)
    {
        ((Panel)_record.Parent).Children.Add(_pauseRecording);
        _pauseRecording.Click += (_, _) => _owner.CaptureCoordinator.Service.ToggleRecordingPause();
        Group(root, Loc.T("Str_Capture_Controls", "录制控制"), true);
        Check(Loc.T("Str_Capture_FloatingControls", "录制时显示悬浮控制条，可暂停或结束录制"), _settings.ShowRecordingControls, v => _settings.ShowRecordingControls = v);
        Group(root, Loc.T("Str_Capture_PointerGroup", "指针与操作轨迹"), false);
        Check(Loc.T("Str_Capture_PointerInVideo", "在录屏中显示鼠标指针"), _settings.RecordingCursor ?? _settings.IncludeCursor, v => _settings.RecordingCursor = v);
        Check(Loc.T("Str_Capture_ClickMarks", "在录屏中标记点击位置（左键为蓝圈，右键为橙圈）"), _settings.RecordingClickMarks, v => _settings.RecordingClickMarks = v);
        Choice(Loc.T("Str_Capture_PointerTrail", "录屏鼠标轨迹"), _settings.RecordingTrail, new[] { Loc.T("Str_Preview_Close", "关闭"), Loc.T("Str_Capture_TrailDrag", "按住左键或右键拖动时显示"), Loc.T("Str_Capture_TrailMove", "鼠标移动时始终显示") }, v => _settings.RecordingTrail = v);
        Number(Loc.T("Str_Capture_ClickRadius", "点击标记半径（像素，5–80）"), _settings.ClickMarkerRadius, v => _settings.ClickMarkerRadius = v);
        Number(Loc.T("Str_Capture_ClickLifetime", "点击标记停留时间（毫秒，100–3000）"), _settings.ClickMarkerMilliseconds, v => _settings.ClickMarkerMilliseconds = v);

        Group(root, Loc.T("Str_Capture_AutoStop", "录屏自动停止"), false);
        Number(Loc.T("Str_Capture_DurationLimit", "最长录制时长（秒，0 为关闭；暂停时间不计入）"), _settings.RecordingDurationSeconds, v => _settings.RecordingDurationSeconds = v);
        Number(Loc.T("Str_Capture_FileLimit", "录制临时文件达到此大小后停止（MiB，0 为关闭）"), _settings.RecordingSizeLimitMiB, v => _settings.RecordingSizeLimitMiB = v);
        Number(Loc.T("Str_Capture_DiskReserve", "可用磁盘空间低于此值时停止（MiB，0 为关闭）"), _settings.RecordingDiskReserveMiB, v => _settings.RecordingDiskReserveMiB = v);
        Check(Loc.T("Str_Capture_FocusGuard", "录制窗口离开前台时停止保存（含自动游戏录屏）"), _settings.RecordingStopOnFocusLoss, v => _settings.RecordingStopOnFocusLoss = v);

        Group(root, Loc.T("Str_Capture_MixVideo", "录屏混音与视频输出"), false);
        Number(Loc.T("Str_Capture_SystemLevel", "录入的系统播放音量（%，0–100）"), _settings.SystemAudioVolume, v => _settings.SystemAudioVolume = v);
        Number(Loc.T("Str_Capture_MicLevel", "录入的麦克风音量（%，0–100）"), _settings.MicrophoneVolume, v => _settings.MicrophoneVolume = v);
        Check(Loc.T("Str_Capture_FixedFps", "固定帧率（静止时补帧，便于剪辑）"), _settings.RecordingFixedFrameRate, v => _settings.RecordingFixedFrameRate = v);
        Check(Loc.T("Str_Capture_FastStart", "MP4 网页快启（结束时将索引写入文件开头）"), _settings.RecordingFastStart, v => _settings.RecordingFastStart = v);
        Choice(Loc.T("Str_Capture_FitMode", "自定义视频分辨率的缩放方式"), _settings.RecordingFit, new[] { Loc.T("Str_Capture_FitWhole", "完整保留画面"), Loc.T("Str_Capture_FillCrop", "等比裁切填满"), Loc.T("Str_Capture_Stretch", "拉伸填满") }, v => _settings.RecordingFit = v);
    }

    private static void AddVideoPresets(StackPanel group, TextBox width, TextBox height, TextBox fps, TextBox rate, CheckBox qualityMode)
    {
        var presets = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
        group.Children.Insert(0, presets);
        Add(Loc.T("Str_Capture_Compact", "省空间 · 720p"), 1280, 720, 24, 2500);
        Add(Loc.T("Str_Capture_General", "通用 · 1080p"), 1920, 1080, 30, 8000);
        Add(Loc.T("Str_Capture_Smooth", "流畅 · 1080p60"), 1920, 1080, 60, 14000);
        var estimate = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
        estimate.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        group.Children.Insert(1, estimate);
        rate.TextChanged += (_, _) => UpdateEstimate();
        qualityMode.Checked += (_, _) => UpdateEstimate();
        qualityMode.Unchecked += (_, _) => UpdateEstimate();
        UpdateEstimate();

        void Add(string label, int w, int h, int frames, int kbps)
        {
            var button = new Button { Content = label, Margin = new Thickness(0, 0, 6, 4), Padding = new Thickness(8, 4, 8, 4),
                ToolTip = $"{w} × {h} · {frames} FPS · {kbps} kbps" };
            button.Click += (_, _) =>
            {
                width.Text = w.ToString(CultureInfo.InvariantCulture);
                height.Text = h.ToString(CultureInfo.InvariantCulture);
                fps.Text = frames.ToString(CultureInfo.InvariantCulture);
                rate.Text = kbps.ToString(CultureInfo.InvariantCulture);
                qualityMode.IsChecked = false;
            };
            presets.Children.Add(button);
        }
        void UpdateEstimate()
        {
            estimate.Text = qualityMode.IsChecked == true ? Loc.T("Str_Capture_QualityEstimate", "画质模式下，文件大小随分辨率、帧率和画质变化。")
                : int.TryParse(rate.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int kbps) && kbps is >= 100 and <= 200000
                    ? Loc.F("Str_Capture_RateEstimate", "按当前目标码率，视频每分钟约 {0:F1} MiB，音频另计。", kbps * 60000d / 8 / 1048576) : "";
        }
    }

    private void RefreshRecordingControls()
    {
        var service = _owner.CaptureCoordinator.Service;
        _pauseRecording.Content = service.IsRecordingPaused ? Loc.T("Str_Capture_ResumeRecording", "继续录屏") : Loc.T("Str_Capture_PauseRecording", "暂停录屏");
        _pauseRecording.IsEnabled = service.CanPauseRecording;
        _pauseRecording.Visibility = service.CanPauseRecording ? Visibility.Visible : Visibility.Collapsed;
    }
}
