using System.IO;
using System.Windows.Media.Imaging;

namespace XCL2.App.Services;

internal static class CaptureImagePreview
{
    internal static BitmapImage Read(string path, int maxWidth, int maxHeight)
    {
        using var metadata = File.OpenRead(path);
        if (metadata.Length > 128L * 1024 * 1024)
            throw new IOException(Loc.T("Str_Capture_PreviewLimit", "此图片超过 128 MiB，无法生成预览。"));
        var frame = BitmapFrame.Create(metadata, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
        // Keep metadata and pixel decoding independent so each WIC decoder owns its stream position.
        using var pixels = File.OpenRead(path);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = pixels;
        if ((long)frame.PixelWidth * maxHeight >= (long)frame.PixelHeight * maxWidth)
            image.DecodePixelWidth = Math.Min(maxWidth, frame.PixelWidth);
        else image.DecodePixelHeight = Math.Min(maxHeight, frame.PixelHeight);
        image.EndInit();
        image.Freeze();
        return image;
    }
}
