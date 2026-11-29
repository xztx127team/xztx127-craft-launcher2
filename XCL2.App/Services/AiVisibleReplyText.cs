using System;

namespace XCL2.App.Services;

/// <summary>
/// Suppress provisional launcher control frames from the text displayed to users.
/// In particular, an incomplete marker must not look like new answer output.
/// This presentation-only filter never parses, repairs or executes a command.
/// </summary>
public static class AiVisibleReplyText
{
    private const string MarkerStart = "<<XCL2";

    public static string ForSilenceDetection(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";

        // Full (possibly mistyped or incomplete) launcher control headers, e.g.
        // <<XCL2_ACESS / <<XCL2_ACCESS / <<XCL2_LOOKUPS.
        var markerIndex = text.IndexOf(MarkerStart, StringComparison.OrdinalIgnoreCase);
        if (markerIndex >= 0) return text[..markerIndex].TrimEnd();

        // During streaming the provider may have produced only the initial bytes
        // '<', '<<', '<<X' ... '<<XCL'. Do not show these fragments as prose.
        for (int prefixLength = MarkerStart.Length - 1; prefixLength > 0; prefixLength--)
        {
            if (text.EndsWith(MarkerStart[..prefixLength], StringComparison.OrdinalIgnoreCase))
                return text[..^prefixLength].TrimEnd();
        }
        return text;
    }
}
