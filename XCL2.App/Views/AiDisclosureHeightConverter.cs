using System.Globalization;
using System.Windows.Data;

namespace XCL2.App.Views;

public sealed class AiDisclosureHeightConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is double height && double.IsFinite(height) ? Math.Clamp(height * .38, 80, 260) : 260d;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
