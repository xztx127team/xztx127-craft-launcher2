using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using XCL2.App.Models;
using XCL2.App.Services;

/// <summary>
/// Pure offline checks. Does not open the translator endpoint or modify user settings.
/// The 16 offline additions must NEVER be classified as online beta locales.
/// </summary>
internal static class OnlineBetaLocaleSmoke
{
    internal static void Run()
    {
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("BETA LOCALE FAILED: " + message);
        }
        var all = LocalizationService.SupportedLanguages;
        Check(all.Length == 204, "204 locale choices");
        Check(all.Select(x => x.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count() == all.Length,
            "all codes are distinct");
        var online = all.Where(x => x.IsOnlineBeta).ToArray();
        Check(online.Length == 100, "100 online beta locales");
        Check(all.Take(104).All(x => !x.IsOnlineBeta),
            "the first 104 choices use offline translations");
        Check(all.Skip(104).All(x => x.IsOnlineBeta),
            "the final 100 choices are online beta languages");
        Check(all.Take(54).All(x => !x.Downloadable)
            && all.Skip(54).Take(50).All(x => x.Downloadable)
            && online.All(x => !x.Downloadable), "only the last 50 offline choices use downloadable packs");
        Check(online.All(x => x.OnlineTranslationCode.Length > 0), "each beta has a provider translation code");
        var original16 = new[] { "bs-BA", "lb-LU", "fy-NL", "ha-NG", "yo-NG", "ig-NG", "zu-ZA", "xh-ZA",
            "so-SO", "mi-NZ", "haw-US", "jv-ID", "su-ID", "ceb-PH", "ku-Latn-TR", "tg-Cyrl-TJ" };
        Check(original16.All(x => !LocalizationService.IsOnlineBeta(x)), "16 original locales remain offline");
        Check(new AppConfig().BetaOnlineTranslationConsentCode == "", "beta networking is off by default");
        Check(!LocalizationService.CanRequestOnlineBeta("br-FR", new AppConfig().BetaOnlineTranslationConsentCode),
            "selecting a beta locale without consent never permits networking");
        Check(!LocalizationService.CanRequestOnlineBeta("en-US", "en-US"),
            "bundled offline locale cannot enable beta networking");
        Check(!LocalizationService.CanRequestOnlineBeta("br-FR", "ht-HT"),
            "stale consent for a different beta locale cannot enable networking");
        Check(LocalizationService.CanRequestOnlineBeta("br-FR", "br-FR"),
            "Yes agreement automatically authorizes the selected beta translator");
        Check(LocalizationService.CanRequestOnlineBeta("BR-fr", "br-FR"),
            "persisted agreement is case-insensitive for the same beta locale");
        Check(!LocalizationService.CanRequestOnlineBeta("br-FR", ""),
            "No agreement means the beta translation feature is inactive");
        Check(OnlineBetaUiTranslation.Validate("Downloaded {0} of {1} files", "{0} / {1}"),
            "reordered format placeholders are allowed");
        Check(!OnlineBetaUiTranslation.Validate("Downloaded {0} of {1} files", "{0} / {2}"),
            "altered format placeholders are rejected");
        using var success = JsonDocument.Parse("[[[\"你好 {0}\",\"Hello {0}\",null,null,1]]] ");
        Check(OnlineBetaUiTranslation.ParseResponse("Hello {0}", success.RootElement) == "你好 {0}",
            "valid translation response");
        Check(OnlineBetaUiTranslation.Validate("File {path} and {0}", "Datei {path} und {0}"),
            "named placeholders are preserved");
        Check(!OnlineBetaUiTranslation.Validate("File {path} and {0}", "Datei {datei} und {0}"),
            "translated named placeholder is rejected");
        using var unchanged = JsonDocument.Parse("[[[\"Install the selected game version\",\"Install the selected game version\",null,null,1]]]");
        Check(OnlineBetaUiTranslation.ParseResponse("Install the selected game version", unchanged.RootElement) == null,
            "unsupported target cannot pretend that English is translated");
        using var invalid = JsonDocument.Parse("[[[\"你好 {1}\",\"Hello {0}\",null,null,1]]] ");
        Check(OnlineBetaUiTranslation.ParseResponse("Hello {0}", invalid.RootElement) == null,
            "invalid translated placeholder never reaches UI");
    }
}
