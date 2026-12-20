namespace XCL2.App.Services;

internal sealed class AgreementReadDelay(int seconds, TimeProvider clock)
{
    internal const int RequiredSeconds = 3;
    internal const int TouchSeconds = RequiredSeconds;
    internal const int ExperimentalSeconds = RequiredSeconds;
    private long? _visibleSince;
    private TimeSpan _elapsed;

    internal void UpdateVisibility(bool visible)
    {
        if (visible) _visibleSince ??= clock.GetTimestamp();
        else if (_visibleSince is long start)
        {
            _elapsed += clock.GetElapsedTime(start);
            _visibleSince = null;
        }
    }

    internal int RemainingSeconds => (int)Math.Ceiling(Math.Max(0, seconds -
        (_elapsed + (_visibleSince is long start ? clock.GetElapsedTime(start) : TimeSpan.Zero)).TotalSeconds));
    internal bool ReachedEnd { get; private set; }
    internal void ObserveDocument(double extent, double viewport, double offset)
    {
        if (_visibleSince.HasValue && viewport > 0 && extent > 0 && offset >= 0 &&
            double.IsFinite(extent) && double.IsFinite(viewport) && double.IsFinite(offset) &&
            extent - viewport - offset <= 2)
            ReachedEnd = true;
    }
    internal bool CanAcceptDocument => ReachedEnd && CanAccept;
    internal bool CanAccept => _visibleSince.HasValue && RemainingSeconds == 0;
}
