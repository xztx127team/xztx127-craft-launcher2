using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using XCL2.App.Models;
using XCL2.App.Views;

namespace XCL2.App.Services;

internal static partial class AiMediaTools
{
    internal static void Register(AiToolRegistry r)
    {
        r.Add("capture_screenshot", "media", "截屏（截图），保存 PNG 并将预览发送给当前模型。target 为 launcher（默认，启动器窗口）、primary（主屏幕）或 selected（用户在录屏页选定的窗口）。", "target?:string",
            AiToolScope.Media, (c, a, ct) => CaptureAsync(c, a, false, ct));
        r.Add("record_screen", "media", "录屏（屏幕录像），录制 1–60 秒无声 MP4 到工作区，返回文件路径。target 为 launcher（默认）、primary 或 selected。Ctrl+Shift+F9 可提前结束。", "seconds:int target?:string",
            AiToolScope.Media, (c, a, ct) => CaptureAsync(c, a, true, ct));
        r.Add("view_image", "media", "查看图片，打开工作区图片并将实际像素预览发送给当前模型。frame 从 0 开始，默认第一帧。", "path:string frame?:int",
            AiToolScope.WorkspaceRead, (c, a, ct) => Task.Run(() =>
            {
                var picture = Load(c, a);
                return Preview(picture, c.Relative(c.ReadPath(Str(a, "path"))), ct);
            }, ct));
        r.Add("image_info", "media", "读取图像格式、原始像素尺寸、DPI、像素格式、帧数和文件大小。", "path:string",
            AiToolScope.WorkspaceRead, (c, a, ct) => Task.Run(() => Inspect(c, a), ct));
        r.Add("image_pixel", "media", "读取指定坐标的原始像素值，坐标原点为左上角。返回 R、G、B、A。", "path:string x:int y:int",
            AiToolScope.WorkspaceRead, (c, a, ct) => WithImage(c, a, ct, Pixel));
        r.Add("image_palette", "media", "将可见像素量化为 RGB 色块，按频次返回代表色及像素数。count 默认 8，范围 1–32。", "path:string count?:int",
            AiToolScope.WorkspaceRead, (c, a, ct) => WithImage(c, a, ct, Palette));
        r.Add("image_histogram", "media", "统计可见像素的亮度分布，返回 16 个区间的计数和透明像素数。", "path:string",
            AiToolScope.WorkspaceRead, (c, a, ct) => WithImage(c, a, ct, Histogram));
        r.Add("image_compare", "media", "逐像素比较两张同尺寸工作区图片，统计 RGBA 有变化的像素数、占比和边界。", "path:string other:string",
            AiToolScope.WorkspaceRead, (c, a, ct) => Task.Run(() => Compare(c, a, false, ct), ct));
        r.Add("image_difference", "media", "比较两张同尺寸图片并生成差异蒙版 PNG。红色表示 RGBA 有变化，透明表示相同。", "path:string other:string",
            AiToolScope.Workspace, (c, a, ct) => Task.Run(() => Compare(c, a, true, ct), ct));
        r.Add("image_crop", "media", "按左上角坐标和像素宽高裁切图片并保存新 PNG。", "path:string x:int y:int width:int height:int",
            AiToolScope.Workspace, (c, a, ct) => Edit(c, a, ct, (p, args, token) => Crop(p, Box(p, args), token)));
        r.Add("image_resize", "media", "缩放至指定像素宽高并保存 PNG。pixel_art=true 使用最近邻，适合游戏纹理。", "path:string width:int height:int pixel_art?:bool",
            AiToolScope.Workspace, (c, a, ct) => Edit(c, a, ct, (p, args, token) => Resize(p, Int(args, "width"), Int(args, "height"), Flag(args, "pixel_art"), token)));
        r.Add("image_rotate", "media", "将图片顺时针旋转 90、180 或 270 度并保存新 PNG。", "path:string degrees:int",
            AiToolScope.Workspace, (c, a, ct) => Edit(c, a, ct, Rotate));
        r.Add("image_mirror", "media", "镜像翻转图片并保存新 PNG。axis 为 horizontal（左右）或 vertical（上下）。", "path:string axis:string",
            AiToolScope.Workspace, (c, a, ct) => Edit(c, a, ct, Mirror));
        r.Add("image_grayscale", "media", "按亮度转换为灰度图，保留透明通道并保存 PNG。", "path:string",
            AiToolScope.Workspace, (c, a, ct) => Edit(c, a, ct, Grayscale));
        r.Add("image_convert", "media", "将图片的指定帧转换为 png、jpeg 或 bmp。JPEG/BMP 将透明背景填白。frame 从 0 开始。", "path:string format:string frame?:int",
            AiToolScope.Workspace, (c, a, ct) => Task.Run(() => Save(c, Load(c, a), Str(a, "format"), ct), ct));
        r.Add("image_redact", "media", "用实心黑色块遮挡指定矩形区域，重新编码为独立 PNG。坐标为像素。", "path:string x:int y:int width:int height:int",
            AiToolScope.Workspace, (c, a, ct) => Edit(c, a, ct, (p, args, token) => Mark(p, Box(p, args), true, token)));
        r.Add("image_highlight", "media", "在指定像素矩形内侧绘制黄色边框并保存新 PNG。", "path:string x:int y:int width:int height:int",
            AiToolScope.Workspace, (c, a, ct) => Edit(c, a, ct, (p, args, token) => Mark(p, Box(p, args), false, token)));
        r.Add("image_contact_sheet", "media", "按路径顺序拼接 1–16 张图片的缩略图，返回新 PNG。columns 默认 4，tile_size 默认 256 像素。", "paths:array columns?:int tile_size?:int",
            AiToolScope.Workspace, (c, a, ct) => Task.Run(() => Sheet(c, a, ct), ct));
        r.Add("image_trim_transparency", "media", "裁掉四周完全透明的边缘并保存新 PNG；全透明图输出一个透明像素。", "path:string",
            AiToolScope.Workspace, (c, a, ct) => Edit(c, a, ct, Trim));
        r.Add("image_flatten", "media", "将透明图层合成在指定纯色背景上。color 是 #RRGGBB。输出不透明 PNG。", "path:string color:string",
            AiToolScope.Workspace, (c, a, ct) => Edit(c, a, ct, (p, args, token) => Flatten(p, Str(args, "color"), token)));
        r.Add("image_extract_alpha", "media", "把图片透明度通道提取为不透明的灰度蒙版。黑色为完全透明，白色为完全不透明。", "path:string",
            AiToolScope.Workspace, (c, a, ct) => Edit(c, a, ct, Alpha));
        r.Add("image_sprite_frame", "media", "从均匀网格精灵图中提取单帧 PNG。frame 从 0 开始按行排列，cell_width、cell_height 单位为像素。", "path:string cell_width:int cell_height:int frame_index:int",
            AiToolScope.Workspace, (c, a, ct) => Edit(c, a, ct, Sprite));
        r.Add("image_tile", "media", "将纹理横向和纵向重复平铺，生成用于检查纹理接缝的 PNG。repeat_x、repeat_y 各为 1–32。", "path:string repeat_x:int repeat_y:int",
            AiToolScope.Workspace, (c, a, ct) => Edit(c, a, ct, Tile));
        r.Add("image_find_color", "media", "定位可见像素中的指定颜色，返回命中数量、包围框和首个坐标。color 为 #RRGGBB，tolerance 为 RGB 各通道最大偏差 0–255，默认精确匹配。", "path:string color:string tolerance?:int",
            AiToolScope.WorkspaceRead, (c, a, ct) => WithImage(c, a, ct, FindColor));
    }

    private static string Str(JsonElement args, string name, string? fallback = null)
        => args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()! : fallback ?? throw new ArgumentException($"缺少字符串 {name}。");
    private static int Int(JsonElement args, string name, int min = 1, int max = MaxEdge, int? fallback = null)
    {
        if (!args.TryGetProperty(name, out var value) && fallback.HasValue) return fallback.Value;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var i) && i >= min && i <= max) return i;
        throw new ArgumentException($"{name} 需在 {min}–{max} 之间。");
    }
    private static bool Flag(JsonElement args, string name) => args.TryGetProperty(name, out var value) && value.GetBoolean();
    private static AiToolResult Json(object value) => AiToolResult.Json(value);
    private static Task<AiToolResult> WithImage(AiToolContext c, JsonElement args, CancellationToken ct,
        Func<Raster, JsonElement, CancellationToken, AiToolResult> operation)
        => Task.Run(() => operation(Load(c, args), args, ct), ct);
    private static Task<AiToolResult> Edit(AiToolContext c, JsonElement args, CancellationToken ct,
        Func<Raster, JsonElement, CancellationToken, Raster> transform)
        => Task.Run(() => Save(c, transform(Load(c, args), args, ct), "png", ct), ct);

    internal sealed record CaptureTarget(MainWindow Owner, string Kind, CaptureWindow? Window, string DeviceName, string Label);

    // Called on the dispatcher inside the approval flow. Keep the specific display or window that
    // the person approved, even if the primary display or picker selection changes before capture.
    internal static CaptureTarget ResolveCaptureTarget(JsonElement args)
    {
        if (Application.Current?.Dispatcher.CheckAccess() != true ||
            Application.Current.MainWindow is not MainWindow owner || owner.CaptureCoordinator == null)
            throw new InvalidOperationException("启动器窗口尚未就绪。");
        string kind = Str(args, "target", "launcher");
        if (kind == "primary")
        {
            var display = System.Windows.Forms.Screen.PrimaryScreen ?? throw new InvalidOperationException("主屏幕不可用。");
            return new(owner, kind, null, display.DeviceName, $"主屏幕 {display.DeviceName}（{display.Bounds.Width} × {display.Bounds.Height}）");
        }
        CaptureWindow window = kind switch
        {
            "launcher" => new(new WindowInteropHelper(owner).Handle, (uint)Environment.ProcessId, owner.Title),
            "selected" => owner.CaptureCoordinator.SelectedWindow ?? throw new ArgumentException("请先在截屏录屏页面选择目标窗口。"),
            _ => throw new ArgumentException("target 支持 launcher、primary 或 selected。")
        };
        if (!CaptureNative.Matches(window) || CaptureNative.IsIconic(window.Handle))
            throw new InvalidOperationException("所选窗口已关闭或最小化，请还原或重新选择。");
        string title = string.Concat(window.Title.Where(ch => !char.IsControl(ch) &&
            char.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.Format).Take(120));
        return new(owner, kind, window, "", $"{(kind == "launcher" ? "启动器窗口" : "选定窗口")}「{title}」（PID {window.ProcessId}）");
    }

    private static async Task<AiToolResult> CaptureAsync(AiToolContext c, JsonElement args, bool video, CancellationToken ct)
    {
        var dispatcher = Application.Current?.Dispatcher ?? throw new InvalidOperationException("启动器窗口尚未就绪。");
        var approved = c.CaptureTarget ?? throw new UnauthorizedAccessException("缺少本次捕获目标确认。");
        if (approved.Kind != Str(args, "target", "launcher")) throw new UnauthorizedAccessException("所选目标不同于确认的目标。");
        int seconds = video ? Int(args, "seconds", 1, 60) : 0;
        string capturePath = await dispatcher.InvokeAsync(async () =>
        {
            ct.ThrowIfCancellationRequested();
            if (!ReferenceEquals(Application.Current.MainWindow, approved.Owner))
                throw new InvalidOperationException("启动器窗口已更换，请重新确认本次捕获。");
            var coordinator = approved.Owner.CaptureCoordinator;
            var service = coordinator.Service;
            if (service.IsBusy || coordinator.IsPresenting) throw new InvalidOperationException("请先完成当前截屏或录屏任务。");
            var window = approved.Window;
            if (window != null && !CaptureNative.Matches(window)) throw new InvalidOperationException("经确认的窗口已关闭。");
            var settings = new CaptureSettings
            {
                Scope = window == null ? CaptureScope.Display : CaptureScope.Window,
                DisplayDevice = approved.DeviceName,
                SaveDirectory = Path.GetDirectoryName(c.ArtifactPath(video ? ".mp4" : ".png"))!,
                FileNamePrefix = "XCL2-AI-" + Guid.NewGuid().ToString("N"),
                DelaySeconds = 1,
                IncludeCursor = false,
                RecordingDurationSeconds = seconds,
                RecordingSizeLimitMiB = 64,
                RecordingDiskReserveMiB = 128,
                VideoKbps = 4000,
                FramesPerSecond = 24,
                RecordSystemAudio = false,
                RecordMicrophone = false,
                ShowCompletionDialog = false,
                StartedText = "AI 正在录屏 · Ctrl+Shift+F9 可停止",
                StoppedText = "AI 录屏已结束",
                ScreenshotText = "AI 截屏已保存"
            };
            string? saved = null, error = null;
            void Completed(CaptureResult result)
            {
                if (result.Settings.FileNamePrefix != settings.FileNamePrefix) return;
                saved = result.Files.SingleOrDefault();
                error = result.Error;
            }
            void Failed(string message) => error = message;
            service.Completed += Completed;
            service.Failed += Failed;
            // Also bound wall time when the user pauses the shared recorder with its normal shortcut.
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(seconds + 35));
            try
            {
                var session = service.StartAsync(settings, video, window);
                using var stop = deadline.Token.Register(() => dispatcher.BeginInvoke(
                    new Action(() => service.StopIfCurrent(session))));
                await session;
                ct.ThrowIfCancellationRequested();
                if (error != null) throw new IOException(error);
                if (saved == null) throw new IOException("捕获已取消或超时，没有生成文件。");
                return saved;
            }
            finally
            {
                service.Completed -= Completed;
                service.Failed -= Failed;
            }
        }).Task.Unwrap();
        var relative = c.Relative(capturePath);
        if (video) return Json(new { path = relative, format = "mp4", audio = false, bytes = new FileInfo(c.ReadPath(relative)).Length });
        return await Task.Run(() => Preview(ReadRaster(c.ReadPath(relative)), relative, ct), ct);
    }
}
