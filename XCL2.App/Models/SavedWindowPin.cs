namespace XCL2.App.Models;

public sealed record SavedWindowPin(string Executable, string WindowClass, string Title)
{
    public bool KeepUnpinned { get; init; }
    public bool IsLauncherMain { get; init; }
    public string? MinecraftDirectory { get; init; }
    public string? MinecraftVersion { get; init; }

    internal static string StableClass(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        // WPF appends a fresh GUID to HwndWrapper[application;;GUID] for each HWND.
        if (value.StartsWith("HwndWrapper[", StringComparison.Ordinal) && value.EndsWith(']'))
        {
            var separator = value.LastIndexOf(";;", StringComparison.Ordinal);
            if (separator > "HwndWrapper[".Length)
            {
                var suffix = value.AsSpan(separator + 2, value.Length - separator - 3);
                if (Guid.TryParseExact(suffix, "D", out _) || Guid.TryParseExact(suffix, "B", out _))
                    return value[..(separator + 2)] + "]";
            }
        }
        return value;
    }

    internal int MatchRank(SavedWindowPin candidate)
    {
        if (!string.Equals(Executable, candidate.Executable, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(StableClass(WindowClass), StableClass(candidate.WindowClass), StringComparison.Ordinal)) return 0;
        if (IsLauncherMain || candidate.IsLauncherMain)
            return IsLauncherMain && candidate.IsLauncherMain ? 4 : 0;
        var verifiedGame = MinecraftDirectory != null && candidate.MinecraftDirectory != null;
        if (verifiedGame && (!string.Equals(MinecraftDirectory, candidate.MinecraftDirectory, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(MinecraftVersion, candidate.MinecraftVersion, StringComparison.Ordinal))) return 0;
        if (Title == candidate.Title) return WindowClass == candidate.WindowClass ? 3 : 2;
        return verifiedGame ? 1 : 0;
    }

    public override string ToString() => $"{(KeepUnpinned ? "永久取消置顶" : "永久置顶")}  ·  {Title}  ·  {System.IO.Path.GetFileName(Executable)}";
}

public partial class AppConfig
{
    public List<SavedWindowPin> SavedWindowPins { get; set; } = new();
}
