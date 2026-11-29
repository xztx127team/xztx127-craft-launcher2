using System.Globalization;
using System.Text;

namespace XCL2.App.Services;

/// <summary>Searches language names without changing persisted language identifiers or native spelling.</summary>
public static class LanguageSearch
{
    public static bool Matches(string code, string nativeName, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        var cultureNames = "";
        try
        {
            var culture = CultureInfo.GetCultureInfo(code);
            cultureNames = culture.EnglishName + " " + culture.DisplayName;
        }
        catch (CultureNotFoundException) { }
        var aliases = code switch
        {
            "bn-BD" => "Bengali Bangla",
            "pa-IN" => "Punjabi Panjabi Gurmukhi",
            "or-IN" => "Odia Oriya",
            "as-IN" => "Assamese Asamiya",
            "si-LK" => "Sinhala Sinhalese",
            "my-MM" => "Burmese Myanmar",
            "km-KH" => "Khmer Cambodian",
            "az-Latn-AZ" => "Azerbaijani Azeri",
            "ga-IE" => "Irish Gaeilge",
            _ => ""
        };
        var searchable = Fold(code + " " + nativeName + " " + cultureNames + " " + aliases);
        var tokens = Fold(query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return tokens.Length != 0 && tokens.All(token => searchable.Contains(token, StringComparison.OrdinalIgnoreCase));
    }

    private static string Fold(string value)
    {
        var result = new StringBuilder(value.Length);
        var latinBase = false;
        foreach (var character in value.Normalize(NormalizationForm.FormD))
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category == UnicodeCategory.Format || character is '\'' or '’' or 'ʻ' or 'ʼ') continue;
            if (category == UnicodeCategory.NonSpacingMark)
            {
                // Accent-free keyboard input is common for Latin names. Other scripts use
                // combining marks to distinguish vowels and consonants within the name.
                if (latinBase) continue;
            }
            else latinBase = character is >= 'A' and <= 'Z' or >= 'a' and <= 'z'
                or >= '\u00c0' and <= '\u024f' or >= '\u1e00' and <= '\u1eff';
            result.Append(character == '_' ? '-' : character);
        }
        return result.ToString().Normalize(NormalizationForm.FormC);
    }
}
