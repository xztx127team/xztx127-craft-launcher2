using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XCL2.App.Services;

/// <summary>
/// ONLY static, bundled English UI templates are eligible for transmission. The 16
/// experimental-but-bundled locales and all existing locales never call this service.
/// After consent and a successful selection probe, translation starts automatically.
/// Translated results are cached locally and the original English template remains available
/// when the network is unavailable or a placeholder check fails.
/// </summary>
internal static partial class OnlineBetaUiTranslation
{
    private const string Endpoint = "https://translate.googleapis.com/translate_a/single";
    private const int MaxSourceLength = 1700;
    internal const string ProbeSample = "Open the launcher settings and choose a language.";
    private static readonly HttpClient Http = LauncherHttpClientFactory.Create(Timeout.InfiniteTimeSpan,
        allowAutoRedirect: false, decompression: DecompressionMethods.GZip | DecompressionMethods.Deflate, useCookies: false);

    internal sealed class Entry
    {
        public string SourceHash { get; set; } = "";
        public string Translation { get; set; } = "";
    }

    private static readonly Regex FormatItems = new(@"(?<!\{)\{(?:[0-9]+(?:,[+-]?[0-9]+)?(?::[^{}]*)?|[A-Za-z_][A-Za-z0-9_]*)\}(?!\})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static string Fingerprint(string source)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(source));
        return Convert.ToHexString(bytes.AsSpan(0, 12));
    }

    internal static bool Validate(string source, string translation)
    {
        if (string.IsNullOrWhiteSpace(translation) || translation.Length > 65536
            || translation.Length > source.Length * 12 + 512)
            return false;
        // UI placeholders are executable string.Format syntax. The translator
        // must retain all argument identifiers and formatting exactly.
        var before = FormatItems.Matches(source).Select(m => m.Value).Order(StringComparer.Ordinal).ToArray();
        var after = FormatItems.Matches(translation).Select(m => m.Value).Order(StringComparer.Ordinal).ToArray();
        if (!before.SequenceEqual(after, StringComparer.Ordinal)) return false;
        if (source.Contains("{{", StringComparison.Ordinal) != translation.Contains("{{", StringComparison.Ordinal)
            || source.Contains("}}", StringComparison.Ordinal) != translation.Contains("}}", StringComparison.Ordinal))
            return false;
        var sourceLiterals = FormatItems.Replace(source, "").Replace("{{", "").Replace("}}", "");
        var translatedLiterals = FormatItems.Replace(translation, "").Replace("{{", "").Replace("}}", "");
        if (sourceLiterals.Count(c => c == '{') != translatedLiterals.Count(c => c == '{')
            || sourceLiterals.Count(c => c == '}') != translatedLiterals.Count(c => c == '}')) return false;
        // Even when a broken format token bypasses the regex, reject it before
        // it is surfaced in a localized string.Format call.
        if (before.Length > 0 && before.All(s => s.Length > 1 && char.IsAsciiDigit(s[1])))
        {
            // Parse syntax without formatting fake integer arguments: date/time and
            // other typed format specifiers may be valid only for the actual value.
            try { _ = CompositeFormat.Parse(translation); }
            catch (FormatException) { return false; }
        }
        return true;
    }

    internal static bool TryCached(string key, string source, IReadOnlyDictionary<string, Entry> cached, out string translated)
    {
        translated = "";
        if (!cached.TryGetValue(key, out var entry) || entry.SourceHash != Fingerprint(source)
            || !Validate(source, entry.Translation)) return false;
        translated = entry.Translation;
        return true;
    }

    internal static async Task<string?> TranslateAsync(string source, string target, CancellationToken ct)
    {
        // Split long UI help paragraphs on human-readable boundaries, never
        // truncate a bundled text string merely because the GET URL has a limit.
        if (source.Length == 0 || source.Length > 65536) return null;
        var revision = OnlineTranslationProviderSettings.Revision;
        var providers = OnlineTranslationProviderSettings.Read();
        var output = new StringBuilder();
        for (int start = 0; start < source.Length;)
        {
            ct.ThrowIfCancellationRequested();
            int length = Math.Min(MaxSourceLength, source.Length - start);
            if (start + length < source.Length)
            {
                int splitAt = source.LastIndexOfAny(['\n', '.', ';', ' ', '。'],
                    start + length - 1, length);
                if (splitAt >= start + length / 2)
                    length = splitAt - start + 1;
                // Never split a surrogate pair or a format item (including spaces in its format).
                foreach (Match item in FormatItems.Matches(source))
                    if (item.Index < start + length && item.Index + item.Length > start + length)
                        length = item.Index - start;
                if (length > 0 && char.IsHighSurrogate(source[start + length - 1])) length--;
                if (length == 0) return null;
            }
            string fragment = source.Substring(start, length);
            if (revision != OnlineTranslationProviderSettings.Revision) return null;
            var translated = await TranslateFragmentAsync(fragment, target, providers, revision, ct);
            if (translated is null || revision != OnlineTranslationProviderSettings.Revision) return null;
            output.Append(translated);
            start += length;
        }
        var result = output.ToString();
        return Validate(source, result) ? result : null;
    }

    internal static async Task<bool> ProbeAsync(string target, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ProbeTimeout);
            // A language probe starts a new user-requested attempt. The shared
            // quota ledger and any Retry-After deadline still apply.
            var myMemoryKey = OnlineTranslationProviderSettings.Revision + ":" + XCL2.App.Models.OnlineTranslationProviderKind.MyMemory;
            if (ProviderStates.TryGetValue(myMemoryKey, out var previousAttempt))
            {
                await previousAttempt.Gate.WaitAsync(timeout.Token).ConfigureAwait(false);
                try { previousAttempt.Stopped = false; }
                finally { previousAttempt.Gate.Release(); }
            }
            // Probe enabled endpoints together. A hanging first endpoint must not
            // consume the whole 30 s budget before the other providers can reply.
            var revision = OnlineTranslationProviderSettings.Revision;
            var probes = OnlineTranslationProviderSettings.Read().Where(p => p.Enabled)
                .Select(p => TranslateFragmentAsync(ProbeSample, target, new[] { p }, revision, timeout.Token, true)).ToList();
            while (probes.Count != 0)
            {
                var completed = await Task.WhenAny(probes).ConfigureAwait(false);
                probes.Remove(completed);
                var translated = await completed.ConfigureAwait(false);
                if (translated == null || string.Equals(ProbeSample, translated, StringComparison.OrdinalIgnoreCase)) continue;
                timeout.Cancel();
                ct.ThrowIfCancellationRequested();
                return true;
            }
            return false;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException)
        { return false; }
    }

    private static readonly Regex ProtectedItems = new(@"\{\{|\}\}|(?<!\{)\{(?:[0-9]+(?:,[+-]?[0-9]+)?(?::[^{}]*)?|[A-Za-z_][A-Za-z0-9_]*)\}(?!\})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static async Task<string?> TranslateFragmentAsync(string source, string target,
        IReadOnlyList<XCL2.App.Models.OnlineTranslationProvider> providers, int revision, CancellationToken ct, bool probe = false)
    {
        if (string.IsNullOrWhiteSpace(source)) return source;
        var items = new List<string>();
        var protectedSource = ProtectedItems.Replace(source, match =>
        {
            var marker = "XCL2PH" + items.Count.ToString(CultureInfo.InvariantCulture) + "X";
            items.Add(match.Value);
            return marker;
        });
        var order = providers.Where(p => p.Enabled && OnlineTranslationProviderSettings.Validate(p) == null).ToArray();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(ProbeTimeout);
        foreach (var provider in order)
        {
            ct.ThrowIfCancellationRequested();
            if (budget.IsCancellationRequested || revision != OnlineTranslationProviderSettings.Revision) return null;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
            deadline.CancelAfter(probe ? ProbeTimeout : TimeSpan.FromSeconds(8));
            try
            {
                var raw = await TranslateWithProviderAsync(provider, protectedSource, target, revision, deadline.Token).ConfigureAwait(false);
                if (raw == null || (protectedSource.Length > 18 && protectedSource.Contains(' ')
                    && string.Equals(raw.Trim(), protectedSource.Trim(), StringComparison.OrdinalIgnoreCase))) continue;
                var result = RestoreFragment(source, raw, items);
                if (result == null) continue;
                ct.ThrowIfCancellationRequested();
                return revision == OnlineTranslationProviderSettings.Revision ? result : null;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            catch (Exception error) when (error is HttpRequestException or IOException or JsonException) { }
        }
        ct.ThrowIfCancellationRequested();
        return null;
    }

    private static string? RestoreFragment(string source, string result, List<string> items)
    {
        for (int i = 0; i < items.Count; i++)
        {
            var marker = "XCL2PH" + i.ToString(CultureInfo.InvariantCulture) + "X";
            if (result.IndexOf(marker, StringComparison.Ordinal) < 0) return null;
            result = result.Replace(marker, items[i], StringComparison.Ordinal);
        }
        // Keep paragraph and word separators when a long string is translated in fragments.
        var leading = new string(source.TakeWhile(char.IsWhiteSpace).ToArray());
        var trailing = new string(source.Reverse().TakeWhile(char.IsWhiteSpace).Reverse().ToArray());
        result = leading + result.Trim() + trailing;
        return Validate(source, result) ? result : null;
    }

    internal static string? ParseResponse(string source, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() < 1
            || root[0].ValueKind != JsonValueKind.Array) return null;
        var output = new StringBuilder();
        foreach (var segment in root[0].EnumerateArray())
        {
            if (segment.ValueKind != JsonValueKind.Array || segment.GetArrayLength() == 0
                || segment[0].ValueKind != JsonValueKind.String) return null;
            output.Append(segment[0].GetString());
        }
        var result = output.ToString();
        // An unknown/unsupported target occasionally echoes the English source
        // verbatim. Do not count full English sentences as translated content.
        if (string.Equals(source, result, StringComparison.Ordinal)
            && source.Length > 18 && source.Contains(' ')
            && source.Any(char.IsAsciiLetter)) return null;
        return Validate(source, result) ? result : null;
    }

    internal static async Task TranslateCatalogueAsync(string code, string target,
        IReadOnlyDictionary<string, string> english, Dictionary<string, Entry> cache,
        Func<IReadOnlyDictionary<string, string>, CancellationToken, Task> deliver, CancellationToken ct)
    {
        var updates = new Dictionary<string, string>(StringComparer.Ordinal);
        var attempted = new HashSet<string>(StringComparer.Ordinal);
        var reusable = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, source) in english)
            if (TryCached(key, source, cache, out var translated)) reusable[source] = translated;
        int failures = 0;
        bool dirty = false;
        var lastFlush = System.Diagnostics.Stopwatch.StartNew();
        async Task SaveCompletedAsync()
        {
            if (!dirty) return;
            // Cancellation preserves already translated interfaces, but never delays the UI.
            try { await SaveAsync(code, cache, CancellationToken.None).ConfigureAwait(false); dirty = false; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { ErrorPresenter.LogFallback("Write online beta translation cache", ex); }
        }
        try
        {
            foreach (var page in ReadInterfaceGroups(english))
            {
                foreach (var key in page)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!attempted.Add(key) || !english.TryGetValue(key, out var source)
                        || TryCached(key, source, cache, out _)) continue;
                    if (string.IsNullOrWhiteSpace(source) || !source.Any(char.IsLetter)) continue;
                    string? translation = null;
                    if (!reusable.TryGetValue(source, out translation))
                    {
                        try { translation = await TranslateAsync(source, target, ct).ConfigureAwait(false); }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or IOException)
                        { translation = null; }
                        // Keep one request at a time and yield between requests.
                        await Task.Delay(250, ct).ConfigureAwait(false);
                    }
                    if (translation is null)
                    {
                        if (++failures >= 3) return; // Offline/throttled: stop this run; retain English and cache.
                        continue;
                    }
                    failures = 0;
                    reusable[source] = translation;
                    cache[key] = new Entry { SourceHash = Fingerprint(source), Translation = translation };
                    updates[key] = translation;
                    dirty = true;
                    if (updates.Count >= 16 || lastFlush.Elapsed >= TimeSpan.FromSeconds(3))
                    {
                        await deliver(new Dictionary<string, string>(updates), ct).ConfigureAwait(false);
                        updates.Clear();
                        lastFlush.Restart();
                        await SaveCompletedAsync().ConfigureAwait(false);
                    }
                }
                // Every completed interface is committed to the SAME file for this locale.
                await SaveCompletedAsync().ConfigureAwait(false);
                if (updates.Count > 0)
                {
                    await deliver(new Dictionary<string, string>(updates), ct).ConfigureAwait(false);
                    updates.Clear();
                    lastFlush.Restart();
                }
            }
        }
        finally
        {
            await SaveCompletedAsync().ConfigureAwait(false);
            if (updates.Count > 0 && !ct.IsCancellationRequested)
                await deliver(updates, ct).ConfigureAwait(false);
        }
    }

    private static IEnumerable<string[]> ReadInterfaceGroups(IReadOnlyDictionary<string, string> english)
    {
        Dictionary<string, string[]>? groups = null;
        try
        {
            using var stream = typeof(OnlineBetaUiTranslation).Assembly.GetManifestResourceStream("XCL2.App.OnlineBetaUiPages.json");
            if (stream is not null) groups = JsonSerializer.Deserialize<Dictionary<string, string[]>>(stream);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        { ErrorPresenter.LogFallback("Read online translation interface groups", ex); }
        yield return english.Keys.Where(key => key.StartsWith("Str_Common_", StringComparison.Ordinal)
            || key.StartsWith("Str_Nav_", StringComparison.Ordinal) || key.StartsWith("Str_Lang_", StringComparison.Ordinal)).ToArray();
        if (groups is not null)
            foreach (var page in groups.OrderBy(pair => pair.Key switch
                     { "MainWindow" => 0, "HomePage" => 1, "LanguageSelectDialog" => 2, "SettingsPage" => 3, _ => 4 }))
                yield return page.Value;
        // Service messages and future resources remain eligible even without a page-map entry.
        foreach (var group in english.Keys.GroupBy(key => key.Split('_', 3).ElementAtOrDefault(1) ?? "Other"))
            yield return group.ToArray();
    }
}
