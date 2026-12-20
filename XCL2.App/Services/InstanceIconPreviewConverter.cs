using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Data;

namespace XCL2.App.Services;

/// <summary>Visible instance rows own their decoded thumbnails, including for older icon files.</summary>
public sealed class InstanceIconPreviewConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string path || path.Length == 0) return null;
        try { return CaptureImagePreview.Read(path, 64, 64); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or FormatException or InvalidOperationException or COMException)
        { return null; }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
