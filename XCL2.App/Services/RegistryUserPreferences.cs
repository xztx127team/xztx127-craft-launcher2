using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>A current-user recovery snapshot. Provider credentials, permissions and conversation data are never serialized.</summary>
internal static class RegistryUserPreferences
{
    private sealed record ToolLimit([property: JsonRequired] int Actions, [property: JsonRequired] int Version);

    internal static string Capture(AppConfig config, string currentUser)
    {
        var values = new JsonObject { ["WindowsUser"] = currentUser };
        Transfer(config, values, currentUser, restoring: false);
        return values.ToJsonString();
    }

    internal static void Restore(AppConfig config, string json, string currentUser)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject values ||
                values["WindowsUser"] is not JsonValue owner ||
                !owner.TryGetValue<string>(out var user) || string.IsNullOrEmpty(currentUser) ||
                !string.Equals(user, currentUser, StringComparison.Ordinal)) return;
            Transfer(config, values, currentUser, restoring: true);
        }
        catch (JsonException) { /* A damaged registry value must not block startup. */ }
        catch (ArgumentException) { /* Duplicate/malformed object keys. */ }
    }

    private static void Transfer(AppConfig c, JsonObject values, string currentUser, bool restoring)
    {
        // Each key has an explicit type and destination. Missing or invalid fields retain their defaults.
        void Field<T>(string key, T current, Action<T> apply, Func<T, bool>? valid = null)
        {
            if (!restoring)
            {
                if (valid == null || valid(current)) values[key] = JsonSerializer.SerializeToNode(current);
                return;
            }
            if (!values.TryGetPropertyValue(key, out var node) || node == null && default(T) is not null) return;
            try
            {
                var value = node == null ? default! : node.Deserialize<T>()!;
                if (valid == null || valid(value)) apply(value);
            }
            catch (JsonException) { /* Ignore this field and continue with unrelated preferences. */ }
            catch (ArgumentException) { /* Invalid collection key. */ }
        }

        Field(nameof(c.LauncherPinDefaultMigrated), c.LauncherPinDefaultMigrated, v => c.LauncherPinDefaultMigrated = v);
        Field(nameof(c.AlwaysOnTop), c.AlwaysOnTop, v => c.AlwaysOnTop = v);
        Field(nameof(c.LauncherForceTopmost), c.LauncherForceTopmost, v => c.LauncherForceTopmost = v);
        Field(nameof(c.ForceGameWindowsOnTop), c.ForceGameWindowsOnTop, v => c.ForceGameWindowsOnTop = v);
        Field(nameof(c.PerformanceOverlayAlwaysOnTop), c.PerformanceOverlayAlwaysOnTop, v => c.PerformanceOverlayAlwaysOnTop = v);
        Field(nameof(c.PerformanceOverlayForceTopmost), c.PerformanceOverlayForceTopmost, v => c.PerformanceOverlayForceTopmost = v);
        Field(nameof(c.PerformanceOverlayLockPosition), c.PerformanceOverlayLockPosition, v => c.PerformanceOverlayLockPosition = v);
        Field(nameof(c.PerformanceOverlayLeft), c.PerformanceOverlayLeft, v => c.PerformanceOverlayLeft = v, ValidPosition);
        Field(nameof(c.PerformanceOverlayTop), c.PerformanceOverlayTop, v => c.PerformanceOverlayTop = v, ValidPosition);
        Field(nameof(c.RememberWindowPlacement), c.RememberWindowPlacement, v => c.RememberWindowPlacement = v);
        Field(nameof(c.LauncherWindowPlacement), c.LauncherWindowPlacement, v => c.LauncherWindowPlacement = v,
            v => v == null || v.Width > 0 && double.IsFinite(v.Width) && v.Height > 0 && double.IsFinite(v.Height)
                && double.IsFinite(v.HorizontalPosition) && double.IsFinite(v.VerticalPosition));

        Field(nameof(c.ScheduledInstanceBackupEnabled), c.ScheduledInstanceBackupEnabled, v => c.ScheduledInstanceBackupEnabled = v);
        Field(nameof(c.ScheduledInstanceBackupIntervalHours), c.ScheduledInstanceBackupIntervalHours,
            v => c.ScheduledInstanceBackupIntervalHours = v, v => v is >= 1 and <= 720);
        Field(nameof(c.ScheduledInstanceBackupRetentionCount), c.ScheduledInstanceBackupRetentionCount,
            v => c.ScheduledInstanceBackupRetentionCount = v, v => v is >= 1 and <= 100);
        Field(nameof(c.ScheduledInstanceBackupVersionId), c.ScheduledInstanceBackupVersionId,
            v => c.ScheduledInstanceBackupVersionId = v, v => v == null || ValidInstanceId(v));
        Field(nameof(c.BackupInstanceOnStartup), c.BackupInstanceOnStartup, v => c.BackupInstanceOnStartup = v);
        Field(nameof(c.BackupInstanceOnClose), c.BackupInstanceOnClose, v => c.BackupInstanceOnClose = v);
        Field(nameof(c.LifecycleBackupTargetMode), c.LifecycleBackupTargetMode, v => c.LifecycleBackupTargetMode = v, Enum.IsDefined);
        Field(nameof(c.LifecycleBackupVersionIds), c.LifecycleBackupVersionIds, v => c.LifecycleBackupVersionIds = v,
            v => v != null && v.All(ValidInstanceId));
        Field(nameof(c.SaveBackupProfiles), c.SaveBackupProfiles, v => c.SaveBackupProfiles = new(v, StringComparer.OrdinalIgnoreCase),
            v => v != null && v.All(p => ValidBackupProfile(p.Key, p.Value)));

        var ai = c.AiAssistant ?? new AiAssistantConfig();
        var ball = c.AiFloatingBeta ?? new AiFloatingBetaSettings();
        if (restoring) { c.AiAssistant = ai; c.AiFloatingBeta = ball; }
        // The value and its migration marker must travel together. Legacy four and explicitly selected four differ.
        Field("ToolActionLimit", new ToolLimit(ai.MaxToolActionsPerTurn, ai.ToolActionLimitVersion),
            v => { ai.MaxToolActionsPerTurn = v.Actions; ai.ToolActionLimitVersion = v.Version; },
            v => v != null && v.Actions >= 0 && v.Version >= 0);
        Field(nameof(ai.MaxSubAgentsPerTurn), ai.MaxSubAgentsPerTurn, v => ai.MaxSubAgentsPerTurn = v, v => v is >= 0 and <= 4);
        Field(nameof(ai.SendWithCtrlEnter), ai.SendWithCtrlEnter, v => ai.SendWithCtrlEnter = v);
        Field(nameof(ai.ShowFloatingButton), ai.ShowFloatingButton, v => ai.ShowFloatingButton = c.AiAssistantFloatingButton = v);
        Field(nameof(ai.FloatingBetaOptIn), ai.FloatingBetaOptIn, v => ai.FloatingBetaOptIn = v);
        Field(nameof(ai.FloatingBetaAcknowledged), ai.FloatingBetaAcknowledged, v => ai.FloatingBetaAcknowledged = v);
        Field("BallScope", ball.Scope, v => ball.Scope = v, Enum.IsDefined);
        Field("BallStyle", ball.Style, v => ball.Style = v, Enum.IsDefined);
        Field("BallColor", ball.Color, v => ball.Color = v, v => v is { Length: 7 or 9 } && v[0] == '#' && v.Skip(1).All(Uri.IsHexDigit));
        Field("BallSize", ball.ScalePercent, v => ball.ScalePercent = v, v => v is >= 80 and <= 160);
        Field(nameof(ball.LockDesktopPosition), ball.LockDesktopPosition, v => ball.LockDesktopPosition = v);
        Field(nameof(ball.BallTopmost), ball.BallTopmost, v => ball.BallTopmost = v);
        Field(nameof(ball.ChatTopmost), ball.ChatTopmost, v => ball.ChatTopmost = v);
        Field("BallLeft", ball.DesktopLeft, v => ball.DesktopLeft = v, ValidPosition);
        Field("BallTop", ball.DesktopTop, v => ball.DesktopTop = v, ValidPosition);
        // The editor copies chosen images into this directory with a SHA-256 filename. Restoring must never open a remote source.
        Field("BallImage", Path.GetFileName(ball.ImagePath) ?? "", v => ball.ImagePath = v.Length == 0 ? "" : Path.Combine(App.DataDir, "ai-floating-assets", v),
            v => v != null && (v.Length == 0 || v == Path.GetFileName(v) && !v.Contains('/') && !v.Contains('\\') && Path.GetFileNameWithoutExtension(v) is { Length: 64 } name && name.All(Uri.IsHexDigit)
                && new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" }.Contains(Path.GetExtension(v), StringComparer.OrdinalIgnoreCase)));

        Field(nameof(c.TouchModeEnabled), c.TouchModeEnabled, v => c.TouchModeEnabled = v);
        Field(nameof(c.AskInputModeBeforeLaunch), c.AskInputModeBeforeLaunch, v => c.AskInputModeBeforeLaunch = v);
        Field(nameof(c.InputModeAskDefaultMigrated), c.InputModeAskDefaultMigrated, v => c.InputModeAskDefaultMigrated = v);
        Field(nameof(c.InputModeAskCountdownSeconds), c.InputModeAskCountdownSeconds, v => c.InputModeAskCountdownSeconds = v, v => v >= 0);
        Field(nameof(c.TouchOverlayButtonScale), c.TouchOverlayButtonScale, v => c.TouchOverlayButtonScale = v, v => v is >= .5 and <= 2);
        Field(nameof(c.TouchOverlayOpacityPercent), c.TouchOverlayOpacityPercent, v => c.TouchOverlayOpacityPercent = v, v => v is >= 20 and <= 100);
        Field(nameof(c.TouchOverlayLookSensitivity), c.TouchOverlayLookSensitivity, v => c.TouchOverlayLookSensitivity = v, v => v is >= .4 and <= 4);
        Field(nameof(c.AcceptedTouchTermsVersion), c.HasAcceptedTouchTerms(currentUser) ? c.AcceptedTouchTermsVersion : 0,
            v => { c.AcceptedTouchTermsVersion = v; c.AcceptedTouchTermsUser = v == 0 ? "" : currentUser; },
            v => v == 0 || v == AppConfig.TouchTermsVersion);
    }

    private static bool ValidPosition(double? v) => v == null || double.IsFinite(v.Value);
    private static bool ValidInstanceId(string? id) => !string.IsNullOrWhiteSpace(id) && id != "." && id != ".." &&
        id.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !id.Contains('/') && !id.Contains('\\');

    private static bool ValidBackupProfile(string key, SaveBackupProfile? profile)
    {
        if (profile == null || string.IsNullOrWhiteSpace(profile.WorldPath) || !Path.IsPathFullyQualified(profile.WorldPath)
            || profile.IntervalHours is < 1 or > 720 || profile.RetentionCount is < 1 or > 100
            || !string.IsNullOrEmpty(profile.DestinationDirectory) && !Path.IsPathFullyQualified(profile.DestinationDirectory)) return false;
        try { return key.Equals(SaveBackupService.Key(profile.WorldPath), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException) { return false; }
    }
}
