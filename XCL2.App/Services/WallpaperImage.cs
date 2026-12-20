using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace XCL2.App.Services;

// Only frozen, file-independent pixel surfaces cross from the decoder to the window.
internal sealed record WallpaperImage(BitmapSource[] Frames, int[] Delays, bool FirstFrameOnly)
{
    internal static WallpaperImage Read(string path, int width, int height, bool stillGif, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var gif = string.Equals(Path.GetExtension(path), ".gif", StringComparison.OrdinalIgnoreCase);
        if (gif && stream.Length > 30 * 1024 * 1024)
            throw new InvalidDataException("GIF exceeds the 30 MB limit.");

        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
        if (!gif)
        {
            var header = decoder.Frames[0];
            var scale = DisplayScale(header, width, height);
            var targetWidth = Math.Max(1, (int)Math.Round(header.PixelWidth * scale));
            token.ThrowIfCancellationRequested();
            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            if (scale < 1)
            {
                if (header.PixelWidth >= header.PixelHeight) image.DecodePixelWidth = targetWidth;
                else image.DecodePixelHeight = Math.Max(1, (int)Math.Round(header.PixelHeight * scale));
            }
            image.EndInit();
            image.Freeze();
            return new([image], [], false);
        }

        if (decoder.Frames.Count is 0 or > 200) throw new InvalidDataException("Invalid GIF frame count.");
        int count = stillGif ? 1 : decoder.Frames.Count;
        long pixels = 0;
        for (int i = 0; i < count; i++)
        {
            var frame = decoder.Frames[i];
            pixels += (long)frame.PixelWidth * frame.PixelHeight;
        }
        // The compressed file size does not bound the size of the decoded animation.
        var budgetScale = Math.Min(1d, Math.Sqrt((96L * 1024 * 1024 / 4d) / Math.Max(1, pixels)));
        var frames = new BitmapSource[count];
        var delays = new int[count];
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            var frame = decoder.Frames[i];
            double scale = Math.Min(DisplayScale(frame, width, height), budgetScale);
            BitmapSource source = scale < 1 ? new TransformedBitmap(frame, new ScaleTransform(
                Math.Max(1d / frame.PixelWidth, scale), Math.Max(1d / frame.PixelHeight, scale))) : frame;
            var copy = new WriteableBitmap(source);
            copy.Freeze();
            frames[i] = copy;
            var delay = (frame.Metadata as BitmapMetadata)?.GetQuery("/grctlext/Delay");
            delays[i] = delay is ushort ticks && ticks > 0 ? Math.Max(20, ticks * 10) : 100;
        }
        return new(frames, delays, stillGif && decoder.Frames.Count > 1);
    }

    private static double DisplayScale(BitmapSource source, int width, int height) =>
        Math.Min(1, Math.Min(4096d / Math.Max(source.PixelWidth, source.PixelHeight),
            Math.Max((double)width / source.PixelWidth, (double)height / source.PixelHeight)));
}
