using System.Globalization;
using System.Text.Json.Serialization;

namespace XCL2.App.Models;

public enum ScreenshotAspect { Original, Square, Wide, Portrait, Photo }
public enum ScreenshotRotation { None, Right, HalfTurn, Left }
public enum ScreenshotTone { Original, Grayscale, Negative, Sepia }

public sealed partial class CaptureSettings
{
    public bool ScreenshotTrimBlackEdges { get; set; }
    public ScreenshotAspect ScreenshotAspectRatio { get; set; }
    public ScreenshotRotation ScreenshotTurn { get; set; }
    public bool ScreenshotMirror { get; set; }
    public int ScreenshotMaxEdge { get; set; }
    public ScreenshotTone ScreenshotColor { get; set; }
    public string ScreenshotMaskAreas { get; set; } = "";
    public string ScreenshotHighlightAreas { get; set; } = "";
    public string ScreenshotPoints { get; set; } = "";
    public bool ScreenshotThirdsGrid { get; set; }
    public int ScreenshotBorderPixels { get; set; }
    public bool ScreenshotTimestamp { get; set; }
    public string ScreenshotWatermark { get; set; } = "";
    public int ScreenshotJpegQuality { get; set; }

    [JsonIgnore]
    public bool HasScreenshotRedactions => !string.IsNullOrWhiteSpace(ScreenshotMaskAreas);

    [JsonIgnore]
    public bool NeedsScreenshotProcessing => ScreenshotTrimBlackEdges || ScreenshotAspectRatio != ScreenshotAspect.Original
        || ScreenshotTurn != ScreenshotRotation.None || ScreenshotMirror || ScreenshotMaxEdge > 0
        || ScreenshotColor != ScreenshotTone.Original || HasScreenshotRedactions
        || !string.IsNullOrWhiteSpace(ScreenshotHighlightAreas) || !string.IsNullOrWhiteSpace(ScreenshotPoints)
        || ScreenshotThirdsGrid || ScreenshotBorderPixels > 0 || ScreenshotTimestamp
        || !string.IsNullOrWhiteSpace(ScreenshotWatermark) || (ImageFormat == CaptureImageFormat.Jpeg && ScreenshotJpegQuality > 0);

    private void ValidateScreenshot()
    {
        if (!Enum.IsDefined(ScreenshotAspectRatio) || !Enum.IsDefined(ScreenshotTurn) || !Enum.IsDefined(ScreenshotColor))
            throw new ArgumentException("请选择有效的截图比例、旋转方向和色彩效果。");
        if (ScreenshotMaxEdge is < 0 or > 32768)
            throw new ArgumentException("截图最长边应为 0–32768 像素。");
        if (ScreenshotBorderPixels is < 0 or > 128)
            throw new ArgumentException("截图边框应为 0–128 像素。");
        if (ScreenshotJpegQuality is < 0 or > 100)
            throw new ArgumentException("JPEG 质量应为 0–100。");
        if (ScreenshotWatermark?.Length > 120)
            throw new ArgumentException("截图水印最多可使用 120 个字符。");
        ScreenshotAnnotation.Parse(ScreenshotMaskAreas, true, "遮挡区域");
        ScreenshotAnnotation.Parse(ScreenshotHighlightAreas, true, "高亮区域");
        ScreenshotAnnotation.Parse(ScreenshotPoints, false, "编号标记");
    }
}

// Coordinates refer to the captured image before trimming, cropping, rotation or resizing.
internal readonly record struct ScreenshotAnnotation(double X, double Y, double Width, double Height)
{
    internal static IReadOnlyList<ScreenshotAnnotation> Parse(string? text, bool rectangles, string label)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<ScreenshotAnnotation>();
        var items = text.Replace('；', ';').Replace('，', ',').Split(';', StringSplitOptions.TrimEntries);
        if (items.Length > 64) throw new ArgumentException($"{label}最多支持 64 项。");
        var result = new List<ScreenshotAnnotation>(items.Length);
        foreach (var item in items)
        {
            var fields = item.Split(',', StringSplitOptions.TrimEntries);
            var values = new decimal[4];
            if (fields.Length != (rectangles ? 4 : 2)) throw Invalid();
            for (int i = 0; i < fields.Length; i++)
            {
                if (!decimal.TryParse(fields[i], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out values[i])
                    || values[i] < 0 || values[i] > 100) throw Invalid();
            }
            if (rectangles && (values[2] == 0 || values[3] == 0 || values[0] + values[2] > 100 || values[1] + values[3] > 100))
                throw Invalid();
            result.Add(new((double)values[0] / 100, (double)values[1] / 100, (double)values[2] / 100, (double)values[3] / 100));
        }
        return result;

        ArgumentException Invalid() => new($"{label}格式错误。请按{(rectangles ? "“左,上,宽,高”" : "“横,纵”")}填写 0–100 范围内的百分数，各项用分号隔开，区域必须在图片内。");
    }
}
