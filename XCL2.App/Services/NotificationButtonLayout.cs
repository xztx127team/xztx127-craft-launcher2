using XCL2.App.Models;

namespace XCL2.App.Services;

internal sealed record NotificationButtonLayout(bool Custom, double X, double Y, double Width, double Height)
{
    private static double Bound(double value, double min, double max, double fallback)
        => double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    internal NotificationButtonLayout Normalize() => new(Custom, Bound(X, 0, 1, 1), Bound(Y, 0, 1, 1),
        Bound(Width, 72, 360, 118), Bound(Height, 30, 140, 38));

    internal static NotificationButtonLayout FromConfig(AppConfig config) => new NotificationButtonLayout(
        config.NotificationButtonCustomPosition, config.NotificationButtonX, config.NotificationButtonY,
        config.NotificationButtonWidth, config.NotificationButtonHeight).Normalize();

    internal void Apply(AppConfig config)
    {
        var value = Normalize();
        config.NotificationButtonCustomPosition = value.Custom;
        config.NotificationButtonX = value.X; config.NotificationButtonY = value.Y;
        config.NotificationButtonWidth = value.Width; config.NotificationButtonHeight = value.Height;
    }
}
