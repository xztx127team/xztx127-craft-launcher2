using System;

namespace XCL2.App.Services;

/// <summary>
/// Tracks the last moment at which the answer text displayed to the user actually
/// advanced. Repeated snapshots, tools and thought-only updates do not reset it.
/// This class uses the elapsed time from the parent request (no background timers).
/// </summary>
public sealed class AiRunSilenceTracker
{
    private string _lastVisibleText = "";
    public long LastVisibleOutputMilliseconds { get; private set; }

    public bool Observe(string? rawText, long elapsedMilliseconds)
    {
        var visible = AiVisibleReplyText.ForSilenceDetection(rawText);
        if (visible == _lastVisibleText) return false;

        // Shrinking the prefix is usually stream reconciliation after removing a
        // JSON/control frame, NOT the model sending fresh user-visible content.
        bool actuallyNew = visible.Length > 0 && (visible.Length > _lastVisibleText.Length
            && visible.StartsWith(_lastVisibleText, StringComparison.Ordinal)
            || !_lastVisibleText.StartsWith(visible, StringComparison.Ordinal));
        _lastVisibleText = visible;
        if (actuallyNew) LastVisibleOutputMilliseconds = Math.Max(0, elapsedMilliseconds);
        return actuallyNew;
    }
}
