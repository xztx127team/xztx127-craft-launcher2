using System.Windows;
using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views.Tools;

public sealed partial class CaptureToolPanel
{
    private void AddScreenshotControls(StackPanel root, ComboBox format, Func<Size> referenceSize)
    {
        var s = _settings;
        Check(Loc.T("Str_Capture_PointerInShot", "在截图中显示鼠标指针"), s.ScreenshotCursor ?? s.IncludeCursor, v => s.ScreenshotCursor = v);
        Group(root, Loc.T("Str_Capture_PhotoExport", "截图构图与导出"), false);
        Check(Loc.T("Str_Capture_TrimEdges", "自动裁去四周连续的黑边"), s.ScreenshotTrimBlackEdges, v => s.ScreenshotTrimBlackEdges = v);
        Choice(Loc.T("Str_Capture_CropRatio", "居中裁剪比例"), s.ScreenshotAspectRatio,
            new[] { Loc.T("Str_Capture_OriginalRatio", "保留原比例"), Loc.T("Str_Capture_Square", "1:1 方形"), Loc.T("Str_Capture_Landscape", "16:9 横版"), Loc.T("Str_Capture_Portrait", "9:16 竖版"), Loc.T("Str_Capture_Photo", "4:3 照片") }, v => s.ScreenshotAspectRatio = v);
        Choice(Loc.T("Str_Capture_Rotation", "旋转截图"), s.ScreenshotTurn,
            new[] { Loc.T("Str_Capture_NoRotation", "不旋转"), Loc.T("Str_Capture_Clockwise", "顺时针 90°"), Loc.T("Str_Capture_HalfTurn", "旋转 180°"), Loc.T("Str_Capture_CounterClockwise", "逆时针 90°") }, v => s.ScreenshotTurn = v);
        Check(Loc.T("Str_Capture_Mirror", "左右镜像（旋转后生效）"), s.ScreenshotMirror, v => s.ScreenshotMirror = v);
        var longest = Number(Loc.T("Str_Capture_LimitEdge", "等比缩小至指定最长边（像素，0 表示保留尺寸）"), s.ScreenshotMaxEdge, v => s.ScreenshotMaxEdge = v);
        Choice(Loc.T("Str_Capture_Tone", "色彩效果"), s.ScreenshotColor, new[] { Loc.T("Str_Capture_OriginalColor", "原色"), Loc.T("Str_Capture_Gray", "灰度"), Loc.T("Str_Capture_Negative", "反相"), Loc.T("Str_Capture_Sepia", "怀旧棕褐") }, v => s.ScreenshotColor = v);
        var jpeg = Number(Loc.T("Str_Capture_JpegQuality", "JPEG 导出质量（1–100，0 使用默认值）"), s.ScreenshotJpegQuality, v => s.ScreenshotJpegQuality = v);

        var presets = new WrapPanel();
        void Preset(string label, CaptureImageFormat type, string limit, string quality)
        {
            var button = new Button { Content = label, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 6, 4) };
            button.Click += (_, _) =>
            {
                format.SelectedIndex = (int)type;
                longest.Text = limit;
                jpeg.Text = quality;
            };
            presets.Children.Add(button);
        }
        Preset(Loc.T("Str_Capture_PngOriginal", "PNG · 不限长边"), CaptureImageFormat.Png, "0", "0");
        Preset(Loc.T("Str_Capture_ShareJpeg", "分享 JPEG · 1600 像素"), CaptureImageFormat.Jpeg, "1600", "82");
        _group.Children.Insert(0, presets);

        Group(root, Loc.T("Str_Capture_AnnotationGroup", "截图标注与遮挡"), false);
        Note(_group, Loc.T("Str_Capture_AnnotationHelp", "坐标按原始截图的百分比填写，左上角为 0,0，右下角为 100,100。矩形使用「左,上,宽,高」，例如 70,0,30,10 表示右上角。多项用分号隔开，留空即关闭。"), true);
        var mask = Text(Loc.T("Str_Capture_MaskList", "黑块遮挡区域"), s.ScreenshotMaskAreas, v => s.ScreenshotMaskAreas = v);
        var highlight = Text(Loc.T("Str_Capture_HighlightList", "黄色描边高亮区域"), s.ScreenshotHighlightAreas, v => s.ScreenshotHighlightAreas = v);
        var points = Text(Loc.T("Str_Capture_PointsList", "编号标记位置（横,纵，例如 25,50;75,50，按输入顺序编号）"), s.ScreenshotPoints, v => s.ScreenshotPoints = v);
        var visual = new Button { Content = Loc.T("Str_Capture_CanvasEdit", "在画布上编辑标注…"), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 5, 10, 5) };
        _group.Children.Insert(0, visual);
        visual.Click += async (_, _) =>
        {
            try
            {
                var editor = new ScreenshotAnnotationDialog(mask.Text, highlight.Text, points.Text, referenceSize());
                if (await OverlayDialogService.ShowModalAsync(editor) != true) return;
                mask.Text = editor.Masks; highlight.Text = editor.Highlights; points.Text = editor.Points;
            }
            catch (Exception ex) { MessageBoxDialog.ShowWarning(ex.Message, Loc.T("Str_Capture_CanvasError", "无法编辑截图标注")); }
        };
        Check(Loc.T("Str_Capture_Thirds", "在成图上绘制三分构图辅助线"), s.ScreenshotThirdsGrid, v => s.ScreenshotThirdsGrid = v);
        Number(Loc.T("Str_Capture_Border", "白色内边框宽度（像素，0–128）"), s.ScreenshotBorderPixels, v => s.ScreenshotBorderPixels = v);
        Check(Loc.T("Str_Capture_Timestamp", "左下角加拍摄日期与时间"), s.ScreenshotTimestamp, v => s.ScreenshotTimestamp = v);
        Text(Loc.T("Str_Capture_Watermark", "右上角文字水印（留空关闭）"), s.ScreenshotWatermark, v => s.ScreenshotWatermark = v);
    }
}
