using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WpfDecoder = System.Windows.Media.Imaging.BitmapDecoder;
using WpfEncoder = System.Windows.Media.Imaging.BitmapEncoder;

namespace XCL2.App.Services;

internal static partial class AiMediaTools
{
    private const int MaxEdge = 32768;
    private const int MaxPixels = 16_777_216;
    private const long MaxInputBytes = 64L * 1024 * 1024;

    // Bgra32 is straight-alpha BGRA in memory and packed ARGB when read as an Int32 on Windows.
    private sealed class Raster
    {
        internal int Width { get; }
        internal int Height { get; }
        internal int[] Pixels { get; }
        internal Raster(int width, int height)
        {
            CheckSize(width, height);
            Width = width;
            Height = height;
            Pixels = new int[width * height];
        }
        internal BitmapSource ToSource() => BitmapSource.Create(Width, Height, 96, 96,
            PixelFormats.Bgra32, null, Pixels, Width * 4);
    }

    private static void CheckSize(int width, int height)
    {
        if (width < 1 || width > MaxEdge || height < 1 || height > MaxEdge || (long)width * height > MaxPixels)
            throw new ArgumentException("图片最长边上限为 32768 像素，像素总数上限为 16777216。");
    }
    private static WpfDecoder Decoder(FileStream input)
    {
        if (input.Length is 0 or > MaxInputBytes) throw new InvalidDataException("图片需大于 0 且不超过 64 MiB。");
        return WpfDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
            BitmapCacheOption.None);
    }
    private static Raster Load(AiToolContext c, JsonElement args) => ReadRaster(c.ReadPath(Str(args, "path")),
        Int(args, "frame", 0, int.MaxValue, 0));
    private static Raster ReadRaster(string path, int frame = 0)
    {
        using var input = File.OpenRead(path);
        var decoder = Decoder(input);
        if (frame >= decoder.Frames.Count) throw new ArgumentException($"帧索引超出范围。图片共有 {decoder.Frames.Count} 帧。");
        return FromSource(decoder.Frames[frame]);
    }
    private static Raster FromSource(BitmapSource source)
    {
        var result = new Raster(source.PixelWidth, source.PixelHeight);
        if (source.Format != PixelFormats.Bgra32)
            source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        source.CopyPixels(result.Pixels, result.Width * 4, 0);
        return result;
    }
    private static AiToolResult Inspect(AiToolContext c, JsonElement a)
    {
        using var input = File.OpenRead(c.ReadPath(Str(a, "path")));
        var decoder = Decoder(input);
        var frame = decoder.Frames[0];
        return Json(new
        {
            width = frame.PixelWidth, height = frame.PixelHeight, frames = decoder.Frames.Count,
            dpi_x = frame.DpiX, dpi_y = frame.DpiY, bytes = input.Length,
            format = decoder.CodecInfo.FriendlyName, pixel_format = frame.Format.ToString()
        });
    }

    private static int Red(int p) => (p >> 16) & 255;
    private static int Green(int p) => (p >> 8) & 255;
    private static int Blue(int p) => p & 255;
    private static int Opacity(int p) => (int)((uint)p >> 24);
    private static int Pack(int r, int g, int b, int a = 255) => a << 24 | r << 16 | g << 8 | b;
    private static int Luma(int p) => (54 * Red(p) + 183 * Green(p) + 19 * Blue(p) + 128) >> 8;

    private static AiToolResult Save(AiToolContext c, Raster p, string format, CancellationToken ct)
    {
        string ext = format.ToLowerInvariant() switch
        {
            "png" => ".png", "jpeg" or "jpg" => ".jpg", "bmp" => ".bmp",
            _ => throw new ArgumentException("支持 png、jpeg、bmp 三种输出格式。")
        };
        string destination = c.ArtifactPath(ext);
        string stage = c.ArtifactPath(".tmp");
        bool created = false;
        try
        {
            using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                Encode(p, ext, output, ct);
            }
            ct.ThrowIfCancellationRequested();
            destination = c.NewPath(c.Relative(destination));
            File.Move(stage, destination);
            return Json(new { path = c.Relative(destination), width = p.Width, height = p.Height, format = ext[1..] });
        }
        finally { if (created && File.Exists(stage)) File.Delete(stage); }
    }
    private static void Encode(Raster p, string ext, Stream output, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        WpfEncoder encoder = ext switch
        {
            ".png" => new PngBitmapEncoder(),
            ".jpg" => new JpegBitmapEncoder { QualityLevel = 86 },
            ".bmp" => new BmpBitmapEncoder(),
            _ => throw new ArgumentException("未知输出格式。")
        };
        BitmapSource source = ext == ".png" ? p.ToSource() :
            new FormatConvertedBitmap(Flatten(p, "#FFFFFF", ct).ToSource(), PixelFormats.Bgr24, null, 0);
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
        encoder.Save(output);
    }

    private static AiToolResult Preview(Raster original, string relative, CancellationToken ct)
    {
        var p = Fit(original, 1536, ct);
        using var stream = new MemoryStream();
        string mime = "image/png";
        Encode(p, ".png", stream, ct);
        if (stream.Length > 2L * 1024 * 1024)
        {
            stream.SetLength(0);
            mime = "image/jpeg";
            Encode(p, ".jpg", stream, ct);
        }
        ct.ThrowIfCancellationRequested();
        var description = JsonSerializer.Serialize(new { path = relative, width = original.Width, height = original.Height,
            preview_width = p.Width, preview_height = p.Height });
        return AiToolResult.Image(description, mime, stream.ToArray());
    }

    private static Raster Fit(Raster p, int edge, CancellationToken ct)
    {
        double scale = Math.Min(1d, (double)edge / Math.Max(p.Width, p.Height));
        return scale == 1 ? p : Resize(p, Math.Max(1, (int)Math.Round(p.Width * scale)),
            Math.Max(1, (int)Math.Round(p.Height * scale)), false, ct);
    }
    private static Raster Resize(Raster p, int width, int height, bool nearest, CancellationToken ct)
    {
        CheckSize(width, height);
        if (p.Width == width && p.Height == height) return p;
        if (!nearest)
        {
            ct.ThrowIfCancellationRequested();
            var scale = new ScaleTransform(width / (double)p.Width, height / (double)p.Height);
            return FromSource(new TransformedBitmap(p.ToSource(), scale));
        }
        var result = new Raster(width, height);
        for (int y = 0; y < height; y++)
        {
            ct.ThrowIfCancellationRequested();
            int src = (int)((long)y * p.Height / height) * p.Width;
            for (int x = 0; x < width; x++)
                result.Pixels[y * width + x] = p.Pixels[src + (int)((long)x * p.Width / width)];
        }
        return result;
    }

    private readonly record struct Region(int X, int Y, int Width, int Height);
    private static Region Box(Raster p, JsonElement args)
    {
        int x = Int(args, "x", 0, p.Width - 1), y = Int(args, "y", 0, p.Height - 1);
        return new Region(x, y, Int(args, "width", 1, p.Width - x), Int(args, "height", 1, p.Height - y));
    }
    private static Raster Crop(Raster p, Region box, CancellationToken ct)
    {
        var output = new Raster(box.Width, box.Height);
        for (int y = 0; y < output.Height; y++)
        {
            ct.ThrowIfCancellationRequested();
            Array.Copy(p.Pixels, (box.Y + y) * p.Width + box.X, output.Pixels, y * output.Width, output.Width);
        }
        return output;
    }
    private static Raster Sprite(Raster p, JsonElement a, CancellationToken ct)
    {
        int w = Int(a, "cell_width", 1, p.Width), h = Int(a, "cell_height", 1, p.Height);
        if (p.Width % w != 0 || p.Height % h != 0) throw new ArgumentException("单格宽高必须整除图片宽高。");
        int cols = p.Width / w, rows = p.Height / h;
        int index = Int(a, "frame_index", 0, cols * rows - 1);
        return Crop(p, new Region(index % cols * w, index / cols * h, w, h), ct);
    }
    private static Raster Tile(Raster p, JsonElement a, CancellationToken ct)
    {
        int nx = Int(a, "repeat_x", 1, 32), ny = Int(a, "repeat_y", 1, 32);
        var result = new Raster(p.Width * nx, p.Height * ny);
        for (int y = 0; y < result.Height; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int i = 0; i < nx; i++)
                Array.Copy(p.Pixels, y % p.Height * p.Width, result.Pixels, y * result.Width + i * p.Width, p.Width);
        }
        return result;
    }
    private static Raster Rotate(Raster p, JsonElement a, CancellationToken ct)
    {
        int degrees = Int(a, "degrees", 90, 270);
        if (degrees is not (90 or 180 or 270)) throw new ArgumentException("degrees 仅支持 90、180 或 270。");
        var output = degrees == 180 ? new Raster(p.Width, p.Height) : new Raster(p.Height, p.Width);
        for (int y = 0; y < p.Height; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int x = 0; x < p.Width; x++)
            {
                int dest = degrees switch
                {
                    90 => x * output.Width + (p.Height - 1 - y),
                    180 => (p.Height - 1 - y) * p.Width + (p.Width - 1 - x),
                    _ => (p.Width - 1 - x) * output.Width + y
                };
                output.Pixels[dest] = p.Pixels[y * p.Width + x];
            }
        }
        return output;
    }
    private static Raster Mirror(Raster p, JsonElement a, CancellationToken ct)
    {
        string axis = Str(a, "axis");
        if (axis is not ("horizontal" or "vertical")) throw new ArgumentException("axis 仅支持 horizontal 或 vertical。");
        var output = new Raster(p.Width, p.Height);
        for (int y = 0; y < p.Height; y++)
        {
            ct.ThrowIfCancellationRequested();
            int row = y * p.Width;
            Array.Copy(p.Pixels, row, output.Pixels, axis == "vertical" ? (p.Height - 1 - y) * p.Width : row, p.Width);
            if (axis == "horizontal") Array.Reverse(output.Pixels, row, p.Width);
        }
        return output;
    }

    private static Raster Mark(Raster p, Region box, bool fill, CancellationToken ct)
    {
        int stroke = Math.Clamp(Math.Min(box.Width, box.Height) / 40, 1, 6);
        for (int y = 0; y < box.Height; y++)
        {
            ct.ThrowIfCancellationRequested();
            int start = (box.Y + y) * p.Width + box.X;
            if (fill || y < stroke || y >= box.Height - stroke)
                Array.Fill(p.Pixels, fill ? Pack(0, 0, 0) : Pack(255, 210, 0), start, box.Width);
            else
            {
                Array.Fill(p.Pixels, Pack(255, 210, 0), start, stroke);
                Array.Fill(p.Pixels, Pack(255, 210, 0), start + box.Width - stroke, stroke);
            }
        }
        return p;
    }
    private static Raster Map(Raster p, Func<int, int> f, CancellationToken ct)
    {
        for (int i = 0; i < p.Pixels.Length; i++)
        {
            if ((i & 16383) == 0) ct.ThrowIfCancellationRequested();
            p.Pixels[i] = f(p.Pixels[i]);
        }
        return p;
    }
    private static Raster Grayscale(Raster p, JsonElement _, CancellationToken ct) => Map(p, pixel =>
    {
        int g = Luma(pixel);
        return Pack(g, g, g, Opacity(pixel));
    }, ct);
    private static Raster Alpha(Raster p, JsonElement _, CancellationToken ct) => Map(p, pixel =>
    {
        int alpha = Opacity(pixel);
        return Pack(alpha, alpha, alpha);
    }, ct);
    private static int ParseColor(string color)
    {
        if (color.Length != 7 || color[0] != '#' || !int.TryParse(color.AsSpan(1), NumberStyles.AllowHexSpecifier,
            CultureInfo.InvariantCulture, out int rgb)) throw new ArgumentException("color 必须是 #RRGGBB。");
        return rgb;
    }
    private static Raster Flatten(Raster p, string color, CancellationToken ct)
    {
        int background = ParseColor(color);
        return Map(p, pixel =>
        {
            int alpha = Opacity(pixel);
            int Blend(int src, int behind) => (src * alpha + behind * (255 - alpha) + 127) / 255;
            return Pack(Blend(Red(pixel), Red(background)), Blend(Green(pixel), Green(background)), Blend(Blue(pixel), Blue(background)));
        }, ct);
    }

}
