using System.Text.Json;

namespace XCL2.App.Services;

internal static partial class AiMediaTools
{
    private static AiToolResult Pixel(Raster p, JsonElement a, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int x = Int(a, "x", 0, p.Width - 1), y = Int(a, "y", 0, p.Height - 1);
        int pixel = p.Pixels[y * p.Width + x];
        return Json(new { x, y, r = Red(pixel), g = Green(pixel), b = Blue(pixel), a = Opacity(pixel) });
    }

    private static AiToolResult FindColor(Raster p, JsonElement a, CancellationToken ct)
    {
        int color = ParseColor(Str(a, "color")), tolerance = Int(a, "tolerance", 0, 255, 0);
        int left = p.Width, top = p.Height, right = -1, bottom = -1, first = -1, count = 0;
        for (int y = 0; y < p.Height; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int x = 0, i = y * p.Width; x < p.Width; x++, i++)
            {
                int pixel = p.Pixels[i];
                if (Opacity(pixel) == 0 || Math.Abs(Red(pixel) - Red(color)) > tolerance ||
                    Math.Abs(Green(pixel) - Green(color)) > tolerance || Math.Abs(Blue(pixel) - Blue(color)) > tolerance) continue;
                if (first < 0) first = i;
                count++;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = y;
            }
        }
        return Json(new { count, first = first >= 0 ? new { x = first % p.Width, y = first / p.Width } : null,
            bounds = count > 0 ? new { x = left, y = top, width = right - left + 1, height = bottom - top + 1 } : null });
    }

    private static AiToolResult Palette(Raster p, JsonElement a, CancellationToken ct)
    {
        int count = Int(a, "count", 1, 32, 8);
        // Each of the 4096 bins covers a 16 × 16 × 16 RGB cube. The returned color is
        // the mean of the observed colors in the bin, preserving solid resource-pack swatches.
        var bins = new (int Count, long R, long G, long B)[4096];
        int visible = 0;
        for (int i = 0; i < p.Pixels.Length; i++)
        {
            if ((i & 16383) == 0) ct.ThrowIfCancellationRequested();
            int pixel = p.Pixels[i];
            if (Opacity(pixel) == 0) continue;
            int r = Red(pixel), g = Green(pixel), b = Blue(pixel);
            ref var bin = ref bins[((r >> 4) << 8) | ((g >> 4) << 4) | (b >> 4)];
            bin.Count++;
            bin.R += r;
            bin.G += g;
            bin.B += b;
            visible++;
        }
        var colors = bins.Where(bin => bin.Count > 0).OrderByDescending(bin => bin.Count).Take(count)
            .Select(bin => new { color = $"#{bin.R / bin.Count:X2}{bin.G / bin.Count:X2}{bin.B / bin.Count:X2}", count = bin.Count });
        return Json(new { visible_pixels = visible, colors });
    }

    private static AiToolResult Histogram(Raster p, JsonElement _, CancellationToken ct)
    {
        int[] bins = new int[16];
        int transparent = 0;
        for (int i = 0; i < p.Pixels.Length; i++)
        {
            if ((i & 16383) == 0) ct.ThrowIfCancellationRequested();
            int pixel = p.Pixels[i];
            if (Opacity(pixel) == 0) transparent++;
            else bins[Luma(pixel) >> 4]++;
        }
        return Json(new { bin_width = 16, range = "0..255", bins, transparent_pixels = transparent });
    }

    private static AiToolResult Compare(AiToolContext c, JsonElement a, bool saveMask, CancellationToken ct)
    {
        var p = Load(c, a);
        ct.ThrowIfCancellationRequested();
        var other = ReadRaster(c.ReadPath(Str(a, "other")));
        if (other.Width != p.Width || other.Height != p.Height) throw new ArgumentException("比较需要两张同尺寸图片。");
        int count = 0, left = p.Width, top = p.Height, right = -1, bottom = -1;
        for (int y = 0; y < p.Height; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int x = 0, i = y * p.Width; x < p.Width; x++, i++)
            {
                bool changed = p.Pixels[i] != other.Pixels[i];
                if (saveMask) p.Pixels[i] = changed ? Pack(255, 0, 0) : 0;
                if (!changed) continue;
                count++;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = y;
            }
        }
        if (saveMask) return Save(c, p, "png", ct);
        return Json(new { width = p.Width, height = p.Height, changed_pixels = count, total_pixels = p.Pixels.Length,
            changed_fraction = (double)count / p.Pixels.Length, bounds = count == 0 ? null :
                new { x = left, y = top, width = right - left + 1, height = bottom - top + 1 } });
    }

    private static Raster Trim(Raster p, JsonElement _, CancellationToken ct)
    {
        int left = p.Width, top = p.Height, right = -1, bottom = -1;
        for (int y = 0; y < p.Height; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int x = 0, i = y * p.Width; x < p.Width; x++, i++)
            {
                if (Opacity(p.Pixels[i]) == 0) continue;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = y;
            }
        }
        return right < 0 ? new Raster(1, 1) : Crop(p, new Region(left, top, right - left + 1, bottom - top + 1), ct);
    }

    private static AiToolResult Sheet(AiToolContext c, JsonElement a, CancellationToken ct)
    {
        var paths = a.GetProperty("paths");
        if (paths.ValueKind != JsonValueKind.Array || paths.GetArrayLength() is < 1 or > 16)
            throw new ArgumentException("paths 需要包含 1–16 个工作区图片相对路径。");
        int count = paths.GetArrayLength();
        int cols = Math.Min(count, Int(a, "columns", 1, 16, 4)), size = Int(a, "tile_size", 16, 512, 256);
        var sheet = new Raster(cols * size, (count + cols - 1) / cols * size);
        int index = 0;
        foreach (var item in paths.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                throw new ArgumentException("paths 中每项均需为工作区图片相对路径。");
            var tile = Fit(ReadRaster(c.ReadPath(item.GetString()!)), size, ct);
            int left = index % cols * size + (size - tile.Width) / 2;
            int top = index / cols * size + (size - tile.Height) / 2;
            for (int y = 0; y < tile.Height; y++)
                Array.Copy(tile.Pixels, y * tile.Width, sheet.Pixels, (top + y) * sheet.Width + left, tile.Width);
            index++;
        }
        return Save(c, sheet, "png", ct);
    }
}
