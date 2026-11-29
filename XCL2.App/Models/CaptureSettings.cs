using System.IO;
using System.Text.Json;

namespace XCL2.App.Models;

public enum CaptureScope { Display, Region, Window }
public enum CaptureVideoCodec { H264, H265 }
public enum CaptureAudioFormat { Aac, Flac, Opus }
public enum CaptureImageFormat { Png, Jpeg, Bmp, Tiff }

public sealed partial class CaptureSettings
{
    public CaptureScope Scope { get; set; }
    public string DisplayDevice { get; set; } = "";
    public int RegionX { get; set; }
    public int RegionY { get; set; }
    public int RegionWidth { get; set; } = 1280;
    public int RegionHeight { get; set; } = 720;
    public int DelaySeconds { get; set; } = 3;
    public bool WaitForWindowFocus { get; set; }
    public int WindowWaitSeconds { get; set; } = 120;
    public int ScreenshotCount { get; set; } = 1;
    public int ScreenshotIntervalSeconds { get; set; } = 2;
    public CaptureImageFormat ImageFormat { get; set; }
    public bool IncludeCursor { get; set; } = true;
    public bool AutoRecordGame { get; set; }
    public bool EnableGlobalShortcuts { get; set; } = true;
    public string SaveDirectory { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "XCL2 Captures");
    public bool AskSaveLocation { get; set; }
    public string FileNamePrefix { get; set; } = "XCL2";
    public bool GroupByCaptureType { get; set; }
    public bool GroupByDate { get; set; }
    public bool SeparateBurstFolder { get; set; }
    public bool CopyLastScreenshot { get; set; }
    public bool CopyRecordingFile { get; set; }
    public bool ShowCompletionDialog { get; set; } = true;
    public bool RecordSystemAudio { get; set; } = true;
    public bool RecordMicrophone { get; set; }
    public bool MicrophoneConsent { get; set; }
    public CaptureVideoCodec VideoCodec { get; set; }
    public CaptureAudioFormat AudioFormat { get; set; }
    public int AudioKbps { get; set; } = 160;
    public bool MonoAudio { get; set; }
    public int FramesPerSecond { get; set; } = 30;
    public int VideoKbps { get; set; } = 8000;
    public int OutputWidth { get; set; }
    public int OutputHeight { get; set; }
    public bool QualityMode { get; set; }
    public int Quality { get; set; } = 70;
    public bool HardwareEncoding { get; set; } = true;
    // Watchdog threshold, not a promise to cap the Windows/GPU allocator.
    public int MemoryLimitMb { get; set; } = 2048;
    public bool NotifyStarted { get; set; } = true;
    public bool NotifyStopped { get; set; } = true;
    public bool NotifyScreenshot { get; set; } = true;
    public int NotificationDelaySeconds { get; set; }
    public int NotificationDurationSeconds { get; set; } = 3;
    public string StartedText { get; set; } = "录屏已开始";
    public string StoppedText { get; set; } = "录屏已结束";
    public string ScreenshotText { get; set; } = "截屏已保存";

    public CaptureSettings Copy() => JsonSerializer.Deserialize<CaptureSettings>(JsonSerializer.Serialize(this))!;

    public void Validate()
    {
        static void Range(int value, int min, int max, string name)
        { if (value < min || value > max) throw new ArgumentException($"{name}必须在 {min}–{max} 之间。"); }
        if (!Enum.IsDefined(Scope) || !Enum.IsDefined(VideoCodec) || !Enum.IsDefined(AudioFormat) || !Enum.IsDefined(ImageFormat))
            throw new ArgumentException("截屏录屏配置中的格式或范围无效。");
        ValidateRecording();
        ValidateScreenshot();
        if (string.IsNullOrWhiteSpace(FileNamePrefix) || FileNamePrefix.Length > 48 ||
            FileNamePrefix.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            FileNamePrefix.EndsWith('.') || FileNamePrefix.EndsWith(' '))
            throw new ArgumentException("文件名前缀需为 1–48 个有效文件名字符，结尾不能是空格或句点。");
        Range(DelaySeconds, 0, 3600, "开始延时（秒）");
        Range(WindowWaitSeconds, 5, 3600, "等待窗口超时（秒）");
        Range(ScreenshotCount, 1, 1000, "连续截屏张数");
        Range(ScreenshotIntervalSeconds, 1, 3600, "截图间隔（秒）");
        Range(FramesPerSecond, 1, 120, "帧率"); Range(VideoKbps, 100, 200000, "视频码率");
        Range(Quality, 1, 100, "画质"); Range(MemoryLimitMb, 256, 32768, "内存停止阈值（MiB）");
        Range(NotificationDelaySeconds, 0, 300, "提示延迟（秒）");
        Range(NotificationDurationSeconds, 1, 30, "提示显示时长（秒）");
        if (AudioKbps is not (96 or 128 or 160 or 192)) throw new ArgumentException("音频码率请选择 96、128、160 或 192 kbps。");
        if (OutputWidth != 0 || OutputHeight != 0)
        {
            Range(OutputWidth, 16, 7680, "输出宽度"); Range(OutputHeight, 16, 4320, "输出高度");
            if (OutputWidth % 2 != 0 || OutputHeight % 2 != 0) throw new ArgumentException("输出宽高必须为偶数；同时为 0 表示原始分辨率。");
        }
        if (Scope == CaptureScope.Region)
        {
            Range(RegionX, 0, 32768, "区域 X"); Range(RegionY, 0, 32768, "区域 Y");
            Range(RegionWidth, 16, 16384, "区域宽度"); Range(RegionHeight, 16, 16384, "区域高度");
        }
        if (RecordMicrophone && !MicrophoneConsent) throw new ArgumentException("请先阅读并确认麦克风隐私提示。");
        if (string.IsNullOrWhiteSpace(SaveDirectory) || !Path.IsPathFullyQualified(SaveDirectory))
            throw new ArgumentException("请选择完整的保存文件夹路径。");
        if (new[] { StartedText, StoppedText, ScreenshotText }.Any(t => string.IsNullOrWhiteSpace(t) || t.Length > 120))
            throw new ArgumentException("提示文字不能为空，且最多 120 个字符。");
    }
}

public partial class AppConfig
{
    public CaptureSettings Capture { get; set; } = new();
    public bool CaptureToolDefaultMigrated { get; set; }
    public bool ToolboxPreferencesCustomized { get; set; }
}
