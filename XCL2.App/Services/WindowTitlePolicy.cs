using System.Text;
using System.Text.RegularExpressions;

namespace XCL2.App.Services;

public static class WindowTitlePolicy
{
    public const int MaximumLength = 256;
    private static readonly Regex Tokens = new(@"\{(version|account)\}", RegexOptions.CultureInvariant);

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var result = new StringBuilder(Math.Min(value.Length, MaximumLength));
        foreach (var rune in value.EnumerateRunes())
        {
            // Rune iteration also avoids retaining half a surrogate pair at the length boundary.
            if (Rune.IsControl(rune) || rune.Value is 0x2028 or 0x2029) continue;
            if (result.Length + rune.Utf16SequenceLength > MaximumLength) break;
            result.Append(rune.ToString());
        }
        return result.ToString().Trim();
    }

    public static string FormatGameTitle(string? template, string? version, string? account)
        => Normalize(Tokens.Replace(Normalize(template), match => match.Groups[1].Value == "version"
            ? Normalize(version) : Normalize(account)));

    internal static bool IsGameWindowClass(string? name)
        => !string.IsNullOrEmpty(name) && (name.StartsWith("GLFW", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("SDL", StringComparison.OrdinalIgnoreCase) || name.StartsWith("LWJGL", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("SunAwtFrame", StringComparison.Ordinal));
}
