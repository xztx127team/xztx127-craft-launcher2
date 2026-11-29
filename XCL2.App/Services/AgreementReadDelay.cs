namespace XCL2.App.Services;

internal sealed class AgreementReadDelay(int seconds, TimeProvider clock)
{
    internal const int TouchSeconds = 3;
    internal const int ExperimentalSeconds = 5;
    private long? _visibleSince;

    internal void UpdateVisibility(bool visible)
    {
        if (visible) _visibleSince ??= clock.GetTimestamp();
        else _visibleSince = null;
    }

    internal int RemainingSeconds => _visibleSince is long start
        ? Math.Max(0, seconds - (int)Math.Floor(clock.GetElapsedTime(start).TotalSeconds))
        : seconds;
    internal bool CanAccept => _visibleSince.HasValue && RemainingSeconds == 0;
}
