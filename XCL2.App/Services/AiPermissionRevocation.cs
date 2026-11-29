using System.Reflection;
using System.Text.Json;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>Creates a restricted copy of live settings without committing an unrelated editor draft.</summary>
internal static class AiPermissionRevocation
{
    internal static AiAssistantConfig CreateSnapshot(AiAssistantConfig current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var next = JsonSerializer.Deserialize<AiAssistantConfig>(JsonSerializer.Serialize(current))
            ?? throw new InvalidOperationException("Unable to copy AI settings.");
        next.WorkMode = AiWorkMode.Plan;
        next.AllowShellCommands = false;
        next.AllowAllShellCommands = false;
        next.SystemControlAccess = false;
        next.UnrestrictedAccess = false;
        next.AbsoluteAccess = false;
        next.FullDiskAccess = false;
        next.AllowCrashLogReading = false;
        next.CommandPermissions ??= new();
        // Newly introduced Boolean tool capabilities also fail closed on revocation.
        foreach (var property in typeof(AiCommandPermissions).GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(p => p.PropertyType == typeof(bool) && p.CanWrite))
            property.SetValue(next.CommandPermissions, false);
        next.CommandPermissions.ExactCommands = (next.CommandPermissions.ExactCommands ?? new())
            .ToDictionary(p => p.Key, _ => false, StringComparer.Ordinal);
        return next;
    }
}
