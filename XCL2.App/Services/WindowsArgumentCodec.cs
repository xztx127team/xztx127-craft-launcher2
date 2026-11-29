using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace XCL2.App.Services;

/// <summary>
/// Windows argument-text codec shared by launch validation and process construction.
/// Implements backslash-before-quote rules without altering Unicode values or Windows paths.
/// Unclosed quotes and control characters are rejected before a process is started.
/// </summary>
internal static class WindowsArgumentCodec
{
    internal static List<string> Split(string input)
    {
        if (input.IndexOfAny(new[] { '\0', '\r', '\n' }) >= 0)
            throw new FormatException("参数包含空字符或换行。");
        var result = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var started = false;
        for (var i = 0; i < input.Length;)
        {
            if (!inQuotes && char.IsWhiteSpace(input[i]))
            {
                if (started) { result.Add(current.ToString()); current.Clear(); started = false; }
                i++;
                continue;
            }
            started = true;
            var slashes = 0;
            while (i < input.Length && input[i] == '\\') { slashes++; i++; }
            if (i < input.Length && input[i] == '"')
            {
                current.Append('\\', slashes / 2);
                if (slashes % 2 != 0) { current.Append('"'); i++; }
                else if (inQuotes && i + 1 < input.Length && input[i + 1] == '"')
                { current.Append('"'); i += 2; }
                else { inQuotes = !inQuotes; i++; }
            }
            else
            {
                current.Append('\\', slashes);
                if (i < input.Length && (inQuotes || !char.IsWhiteSpace(input[i]))) current.Append(input[i++]);
            }
        }
        if (inQuotes) throw new FormatException("双引号未闭合；路径末尾位于引号内的反斜杠需要写成双反斜杠。");
        if (started) result.Add(current.ToString());
        return result;
    }

    internal static string Quote(string? value)
    {
        value ??= "";
        if (value.Length != 0 && !value.Any(c => char.IsWhiteSpace(c) || c == '"')) return value;
        var result = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in value)
        {
            if (c == '\\') { slashes++; continue; }
            result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
            result.Append(c);
            slashes = 0;
        }
        result.Append('\\', slashes * 2).Append('"');
        return result.ToString();
    }
}
