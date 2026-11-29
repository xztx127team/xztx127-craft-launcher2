namespace XCL2.App.Models;

public enum RecordingTrailMode { Off, WhileDragging, Always }
public enum RecordingFrameFit { Fit, Crop, Stretch }

public sealed partial class CaptureSettings
{
    // Null preserves the shared pointer preference from older configuration files.
    public bool? RecordingCursor { get; set; }
    public bool? ScreenshotCursor { get; set; }
    public bool ShowRecordingControls { get; set; } = true;
    public bool RecordingClickMarks { get; set; }
    public RecordingTrailMode RecordingTrail { get; set; }
    public int ClickMarkerRadius { get; set; } = 18;
    public int ClickMarkerMilliseconds { get; set; } = 450;
    public int RecordingDurationSeconds { get; set; }
    public int RecordingSizeLimitMiB { get; set; }
    public int RecordingDiskReserveMiB { get; set; }
    public bool RecordingStopOnFocusLoss { get; set; }
    public int SystemAudioVolume { get; set; } = 100;
    public int MicrophoneVolume { get; set; } = 100;
    public bool RecordingFixedFrameRate { get; set; }
    public bool RecordingFastStart { get; set; }
    public RecordingFrameFit RecordingFit { get; set; }

    private void ValidateRecording()
    {
        if (!Enum.IsDefined(RecordingTrail) || !Enum.IsDefined(RecordingFit))
            throw new ArgumentException("请选择有效的鼠标轨迹和视频缩放方式。");
        if (ClickMarkerRadius is < 5 or > 80 || ClickMarkerMilliseconds is < 100 or > 3000)
            throw new ArgumentException("点击标记半径应为 5–80 像素，停留时间应为 100–3000 毫秒。");
        if (RecordingDurationSeconds is < 0 or > 86400)
            throw new ArgumentException("录屏时长上限应为 0–86400 秒。");
        if (RecordingSizeLimitMiB is < 0 or > 1048576 || RecordingDiskReserveMiB is < 0 or > 1048576)
            throw new ArgumentException("文件大小和预留磁盘空间应为 0–1048576 MiB。");
        if (SystemAudioVolume is < 0 or > 100 || MicrophoneVolume is < 0 or > 100)
            throw new ArgumentException("系统声音和麦克风音量应为 0–100%。");
    }
}
