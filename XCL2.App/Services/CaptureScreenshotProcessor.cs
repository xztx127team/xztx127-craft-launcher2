using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using XCL2.App.Models;

namespace XCL2.App.Services;

internal static class CaptureScreenshotProcessor
{
    // Both capture paths pass an owned, writable 32-bit surface. Apply masks before
    // filtering, and publish only the completed, sanitized encoding from the coordinator.
    internal static void Save(CaptureSettings s, Bitmap source, string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!s.NeedsScreenshotProcessing)
        {
            var format = s.ImageFormat switch
            {
                CaptureImageFormat.Jpeg => ImageFormat.Jpeg, CaptureImageFormat.Bmp => ImageFormat.Bmp,
                CaptureImageFormat.Tiff => ImageFormat.Tiff, _ => ImageFormat.Png
            };
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            source.Save(file, format);
            return;
        }
        var captured = DateTime.Now;
        var bounds = new Rectangle(Point.Empty, source.Size);
        var crop = CenterCrop(s.ScreenshotTrimBlackEdges ? TrimBlackEdges(source, token) : bounds, s.ScreenshotAspectRatio);
        if (s.HasScreenshotRedactions)
        {
            using var graphics = Graphics.FromImage(source);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            foreach (var area in ScreenshotAnnotation.Parse(s.ScreenshotMaskAreas, true, "遮挡区域"))
            {
                var box = PixelBounds(area, bounds.Size);
                graphics.FillRectangle(Brushes.Black, box);
            }
        }
        token.ThrowIfCancellationRequested();
        double scale = s.ScreenshotMaxEdge > 0 ? Math.Min(1d, (double)s.ScreenshotMaxEdge / Math.Max(crop.Width, crop.Height)) : 1;
        int width = Math.Max(1, (int)Math.Round(crop.Width * scale));
        int height = Math.Max(1, (int)Math.Round(crop.Height * scale));
        bool needsSurface = crop != bounds || width != source.Width || height != source.Height ||
            s.ScreenshotColor != ScreenshotTone.Original || s.ScreenshotTurn != ScreenshotRotation.None || s.ScreenshotMirror;
        using var transformed = needsSurface ? new Bitmap(width, height, PixelFormat.Format32bppArgb) : null;
        var output = transformed ?? source;
        if (transformed != null)
        {
            using var graphics = Graphics.FromImage(transformed);
            using var attributes = new ImageAttributes();
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            if (ColorTransform(s.ScreenshotColor) is { } matrix) attributes.SetColorMatrix(matrix);
            graphics.DrawImage(source, new Rectangle(0, 0, width, height),
                crop.X, crop.Y, crop.Width, crop.Height, GraphicsUnit.Pixel, attributes);
        }
        if (s.ScreenshotTurn != ScreenshotRotation.None)
            output.RotateFlip(s.ScreenshotTurn switch
            {
                ScreenshotRotation.Right => RotateFlipType.Rotate90FlipNone,
                ScreenshotRotation.HalfTurn => RotateFlipType.Rotate180FlipNone,
                _ => RotateFlipType.Rotate270FlipNone
            });
        if (s.ScreenshotMirror) output.RotateFlip(RotateFlipType.RotateNoneFlipX);
        DrawAnnotations(output, bounds.Size, crop, s, captured);
        token.ThrowIfCancellationRequested();
        using var destination = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        Encode(output, destination, s);
        token.ThrowIfCancellationRequested();
    }

    private static Rectangle PixelBounds(ScreenshotAnnotation area, Size size)
    {
        int x = Math.Clamp((int)Math.Floor(area.X * size.Width), 0, size.Width - 1);
        int y = Math.Clamp((int)Math.Floor(area.Y * size.Height), 0, size.Height - 1);
        int right = Math.Clamp((int)Math.Ceiling((area.X + area.Width) * size.Width), x + 1, size.Width);
        int bottom = Math.Clamp((int)Math.Ceiling((area.Y + area.Height) * size.Height), y + 1, size.Height);
        return Rectangle.FromLTRB(x, y, right, bottom);
    }

    private static Rectangle CenterCrop(Rectangle area, ScreenshotAspect aspect)
    {
        double ratio = aspect switch
        {
            ScreenshotAspect.Square => 1, ScreenshotAspect.Wide => 16d / 9, ScreenshotAspect.Portrait => 9d / 16,
            ScreenshotAspect.Photo => 4d / 3, _ => 0
        };
        if (ratio == 0) return area;
        int width = Math.Clamp((int)Math.Round(area.Height * ratio), 1, area.Width);
        int height = Math.Clamp((int)Math.Round(area.Width / ratio), 1, area.Height);
        return new Rectangle(area.Left + (area.Width - width) / 2, area.Top + (area.Height - height) / 2, width, height);
    }

    private static unsafe Rectangle TrimBlackEdges(Bitmap bitmap, CancellationToken token)
    {
        var full = new Rectangle(Point.Empty, bitmap.Size);
        var data = bitmap.LockBits(full, ImageLockMode.ReadOnly, bitmap.PixelFormat);
        try
        {
            int left = 0, top = 0, right = bitmap.Width - 1, bottom = bitmap.Height - 1;
            bool DarkLine(int startX, int startY, int count, int stepX, int stepY)
            {
                token.ThrowIfCancellationRequested();
                byte* p = (byte*)data.Scan0 + startY * data.Stride + 4 * startX;
                int step = stepY * data.Stride + 4 * stepX;
                for (int i = 0; i < count; i++, p += step)
                {
                    if (p[3] > 12 && (p[0] > 12 || p[1] > 12 || p[2] > 12)) return false;
                }
                return true;
            }
            while (top <= bottom && DarkLine(0, top, full.Width, 1, 0)) top++;
            if (top > bottom) return full;
            while (bottom > top && DarkLine(0, bottom, full.Width, 1, 0)) bottom--;
            while (left < right && DarkLine(left, top, bottom - top + 1, 0, 1)) left++;
            while (right > left && DarkLine(right, top, bottom - top + 1, 0, 1)) right--;
            return Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
        }
        finally { bitmap.UnlockBits(data); }
    }

    private static ColorMatrix? ColorTransform(ScreenshotTone tone)
    {
        // GDI+ uses row-vector transforms; the first three rows contribute source red, green and blue.
        return tone switch
        {
            ScreenshotTone.Grayscale => new ColorMatrix([
                [.299f,.299f,.299f,0,0], [.587f,.587f,.587f,0,0], [.114f,.114f,.114f,0,0], [0,0,0,1,0], [0,0,0,0,1]]),
            ScreenshotTone.Negative => new ColorMatrix([
                [-1,0,0,0,0], [0,-1,0,0,0], [0,0,-1,0,0], [0,0,0,1,0], [1,1,1,0,1]]),
            ScreenshotTone.Sepia => new ColorMatrix([
                [.393f,.349f,.272f,0,0], [.769f,.686f,.534f,0,0], [.189f,.168f,.131f,0,0], [0,0,0,1,0], [0,0,0,0,1]]),
            _ => null
        };
    }

    private static void DrawAnnotations(Bitmap image, Size original, Rectangle crop, CaptureSettings s, DateTime captured)
    {
        using var g = Graphics.FromImage(image);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        int w = image.Width, h = image.Height;
        int shortEdge = Math.Min(w, h);
        float stroke = Math.Clamp(shortEdge / 320f, 1, 12);
        PointF Project(double x, double y)
        {
            x = (x * original.Width - crop.X) / crop.Width;
            y = (y * original.Height - crop.Y) / crop.Height;
            (x, y) = s.ScreenshotTurn switch
            {
                ScreenshotRotation.Right => (1 - y, x), ScreenshotRotation.HalfTurn => (1 - x, 1 - y),
                ScreenshotRotation.Left => (y, 1 - x), _ => (x, y)
            };
            if (s.ScreenshotMirror) x = 1 - x;
            return new PointF((float)(x * w), (float)(y * h));
        }

        if (s.HasScreenshotRedactions && s.ScreenshotColor == ScreenshotTone.Negative)
        {
            // The source was already redacted before resampling. Keep the opaque block black under inversion.
            foreach (var area in ScreenshotAnnotation.Parse(s.ScreenshotMaskAreas, true, "遮挡区域"))
            {
                var a = Project(area.X, area.Y);
                var b = Project(area.X + area.Width, area.Y + area.Height);
                g.FillRectangle(Brushes.Black, Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
                    Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
            }
        }
        if (s.ScreenshotThirdsGrid)
        {
            using var shadow = new Pen(Color.FromArgb(155, Color.Black), stroke + 2);
            using var line = new Pen(Color.FromArgb(210, Color.White), stroke);
            foreach (var pen in new[] { shadow, line })
                for (int i = 1; i <= 2; i++)
                {
                    g.DrawLine(pen, i * w / 3f, 0, i * w / 3f, h);
                    g.DrawLine(pen, 0, i * h / 3f, w, i * h / 3f);
                }
        }
        using var outline = new Pen(Color.FromArgb(255, 202, 41), stroke);
        using var darkOutline = new Pen(Color.FromArgb(195, 57, 43, 0), stroke + 2);
        foreach (var area in ScreenshotAnnotation.Parse(s.ScreenshotHighlightAreas, true, "高亮区域"))
        {
            var a = Project(area.X, area.Y);
            var b = Project(area.X + area.Width, area.Y + area.Height);
            float x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
            float boxWidth = Math.Abs(a.X - b.X), boxHeight = Math.Abs(a.Y - b.Y);
            g.DrawRectangle(darkOutline, x, y, boxWidth, boxHeight);
            g.DrawRectangle(outline, x, y, boxWidth, boxHeight);
        }
        if (!string.IsNullOrWhiteSpace(s.ScreenshotPoints))
        {
            float diameter = Math.Min(shortEdge, Math.Clamp(shortEdge / 19f, 22, 80));
            using var fill = new SolidBrush(Color.FromArgb(230, 22, 81, 173));
            using var pen = new Pen(Color.White, Math.Max(1, diameter / 16f));
            using var font = new Font("Segoe UI", Math.Max(1f, diameter * .49f), FontStyle.Bold, GraphicsUnit.Pixel);
            using var centered = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            int number = 0;
            foreach (var mark in ScreenshotAnnotation.Parse(s.ScreenshotPoints, false, "编号标记"))
            {
                number++;
                var p = Project(mark.X, mark.Y);
                if (p.X < 0 || p.Y < 0 || p.X > w || p.Y > h) continue;
                var circle = new RectangleF(Math.Clamp(p.X - diameter / 2, 0, w - diameter),
                    Math.Clamp(p.Y - diameter / 2, 0, h - diameter), diameter, diameter);
                g.FillEllipse(fill, circle);
                g.DrawEllipse(pen, circle);
                g.DrawString(number.ToString(CultureInfo.InvariantCulture), font, Brushes.White, circle, centered);
            }
        }
        if (s.ScreenshotTimestamp || !string.IsNullOrWhiteSpace(s.ScreenshotWatermark))
        {
            using var font = new Font("Microsoft YaHei UI", Math.Clamp(shortEdge / 34f, 8, 64), FontStyle.Regular, GraphicsUnit.Pixel);
            if (s.ScreenshotTimestamp) DrawLabel(g, image.Size, captured.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), font, false);
            if (!string.IsNullOrWhiteSpace(s.ScreenshotWatermark)) DrawLabel(g, image.Size, s.ScreenshotWatermark, font, true);
        }
        if (s.ScreenshotBorderPixels > 0)
        {
            int edge = Math.Min(s.ScreenshotBorderPixels, Math.Max(1, shortEdge / 4));
            g.FillRectangle(Brushes.White, 0, 0, w, edge);
            g.FillRectangle(Brushes.White, 0, h - edge, w, edge);
            g.FillRectangle(Brushes.White, 0, 0, edge, h);
            g.FillRectangle(Brushes.White, w - edge, 0, edge, h);
        }
    }

    private static void DrawLabel(Graphics g, Size image, string text, Font font, bool topRight)
    {
        float margin = Math.Min(Math.Min(image.Width, image.Height) / 12f, font.Size / 2);
        float available = Math.Max(1, image.Width - 2 * margin);
        float pad = Math.Min(available / 6, font.Size * .4f);
        float width = Math.Min(available, g.MeasureString(text, font).Width + 2 * pad);
        float height = Math.Min(image.Height - margin, font.GetHeight(g) + 2 * pad);
        var box = new RectangleF(topRight ? image.Width - margin - width : margin,
            topRight ? margin : image.Height - margin - height, width, height);
        using var background = new SolidBrush(Color.FromArgb(175, Color.Black));
        g.FillRectangle(background, box);
        var inner = RectangleF.Inflate(box, -pad, 0);
        if (inner.Width <= 0) return;
        using var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter,
            LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(text, font, Brushes.White, inner, format);
    }

    private static void Encode(Bitmap output, Stream destination, CaptureSettings settings)
    {
        if (settings.ImageFormat == CaptureImageFormat.Jpeg)
        {
            var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality,
                (long)(settings.ScreenshotJpegQuality == 0 ? 90 : settings.ScreenshotJpegQuality));
            output.Save(destination, codec, parameters);
        }
        else
        {
            var format = settings.ImageFormat switch
            {
                CaptureImageFormat.Bmp => ImageFormat.Bmp, CaptureImageFormat.Tiff => ImageFormat.Tiff, _ => ImageFormat.Png
            };
            output.Save(destination, format);
        }
    }
}
