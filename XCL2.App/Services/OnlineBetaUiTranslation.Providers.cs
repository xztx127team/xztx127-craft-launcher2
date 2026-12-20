using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using XCL2.App.Models;

namespace XCL2.App.Services;

internal static partial class OnlineBetaUiTranslation
{
    internal static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);
    private sealed class ProviderState
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal DateTime LanguagesExpireUtc, RetryAfterUtc, NextRequestUtc;
        internal int Revision;
        internal HashSet<string>? Targets;
        internal bool RequiresAuthorization, Stopped;
    }
    private static readonly ConcurrentDictionary<string, ProviderState> ProviderStates = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<OnlineTranslationProviderKind, string> ProviderStatuses = new();
    private static readonly SemaphoreSlim ProviderConnections = new(2, 2);

    internal static void ResetProviderState() { ProviderStates.Clear(); ProviderStatuses.Clear(); }
    internal static string ProviderStatus(OnlineTranslationProviderKind kind) =>
        ProviderStatuses.GetValueOrDefault(kind, kind switch
        {
            OnlineTranslationProviderKind.MyMemory => "匿名服务上限为每日 5000 字符；本机自动补译最多占用其中 3000 字符 / 24 小时，额度不足即暂停。共享 IP 可能提前耗尽。",
            OnlineTranslationProviderKind.Apertium => "仅使用服务实际公布的英文语言对；支持 Valencià 实验语言，不保证覆盖其他目标。",
            _ => "无需密钥；在已同意的实验语言翻译中自动使用。"
        });

    private static async Task<string?> TranslateWithProviderAsync(OnlineTranslationProvider provider, string source,
        string target, int revision, CancellationToken ct)
    {
        if (!OnlineTranslationProviderSettings.TryEndpoint(provider, out var endpoint)) return null;
        var state = ProviderStates.GetOrAdd(revision + ":" + provider.Kind, _ => new ProviderState { Revision = revision });
        await state.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (revision != OnlineTranslationProviderSettings.Revision || state.RequiresAuthorization || state.Stopped || DateTime.UtcNow < state.RetryAfterUtc) return null;
            var translatedTarget = target;
            // APy's variant identifiers must never silently become a different language
            // at another provider (for example cat_valencia -> ca).
            if (target.Contains('_') && provider.Kind is OnlineTranslationProviderKind.GooglePublic or OnlineTranslationProviderKind.MyMemory)
            { ProviderStatuses[provider.Kind] = "此服务未声明支持所选语言变体，已跳过。"; return null; }
            if (provider.Kind is OnlineTranslationProviderKind.LibreTranslate or OnlineTranslationProviderKind.Apertium)
            {
                var supported = await ReadProviderLanguagesAsync(provider, endpoint!, state, ct).ConfigureAwait(false);
                if (supported == null) return null;
                translatedTarget = provider.Kind == OnlineTranslationProviderKind.Apertium
                    ? MatchApertiumTarget(target, supported) : MatchTarget(target, supported);
                if (translatedTarget == null)
                { ProviderStatuses[provider.Kind] = "当前实例不支持此目标语言，已按顺序尝试其他服务。"; return null; }
            }
            if (revision != OnlineTranslationProviderSettings.Revision) return null;
            if (provider.Kind == OnlineTranslationProviderKind.MyMemory)
                return await TranslateMyMemoryAsync(provider, endpoint!, state, source, target, revision, ct).ConfigureAwait(false);
            using var request = CreateProviderRequest(provider, endpoint!, source, translatedTarget);
            using var response = await ReadProviderResponseAsync(provider, state, request, false, ct).ConfigureAwait(false);
            if (response == null) return null;
            var root = response.RootElement;
            string? result = null;
            switch (provider.Kind)
            {
                case OnlineTranslationProviderKind.GooglePublic:
                    result = ParseResponse(source, root); break;
                case OnlineTranslationProviderKind.LibreTranslate:
                    if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("translatedText", out var text) &&
                        text.ValueKind == JsonValueKind.String) result = text.GetString();
                    break;
                case OnlineTranslationProviderKind.Apertium:
                    if (MyMemoryAnonymousQuota.ResponseStatus(root) == 200 && root.TryGetProperty("responseData", out var data) &&
                        data.ValueKind == JsonValueKind.Object && data.TryGetProperty("translatedText", out var translated) &&
                        translated.ValueKind == JsonValueKind.String) result = translated.GetString();
                    // APy can return HTTP 200 with lexical/generation failure markers.
                    // Keep the original English instead of caching those as translations.
                    if (result != null && Regex.IsMatch(result, @"(?<!\S)[#@*][\p{L}]", RegexOptions.CultureInvariant)) result = null;
                    break;
            }
            if (result != null && revision == OnlineTranslationProviderSettings.Revision)
                ProviderStatuses[provider.Kind] = "最近一次匿名请求成功。";
            return revision == OnlineTranslationProviderSettings.Revision ? result : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (provider.Kind == OnlineTranslationProviderKind.MyMemory) StopMyMemory(provider, state);
            throw;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or InvalidOperationException)
        {
            // Never log request bodies or third-party error text. A failed service
            // leaves the existing validated UI translation cache intact.
            state.RetryAfterUtc = DateTime.UtcNow.AddSeconds(15);
            ProviderStatuses[provider.Kind] = "网络请求或响应格式异常，已暂时冷却并保留已有译文。";
            if (provider.Kind == OnlineTranslationProviderKind.MyMemory) StopMyMemory(provider, state);
            return null;
        }
        finally { state.Gate.Release(); }
    }

    // All integrations are anonymous. No provider credentials, authentication headers,
    // environment-variable credentials, redirects or download mirrors are supported.
    private static HttpRequestMessage CreateProviderRequest(OnlineTranslationProvider provider, Uri endpoint, string source, string target)
    {
        return provider.Kind switch
        {
            OnlineTranslationProviderKind.GooglePublic => new HttpRequestMessage(HttpMethod.Get,
                Endpoint + "?client=gtx&sl=en&tl=" + Uri.EscapeDataString(target) + "&dt=t&q=" + Uri.EscapeDataString(source)),
            OnlineTranslationProviderKind.LibreTranslate => new HttpRequestMessage(HttpMethod.Post, endpoint.AbsoluteUri.TrimEnd('/') + "/translate")
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                { q = source, source = "en", target, format = "text" }), Encoding.UTF8, "application/json")
            },
            OnlineTranslationProviderKind.MyMemory => new HttpRequestMessage(HttpMethod.Get, endpoint.AbsoluteUri.TrimEnd('/') +
                "?langpair=" + Uri.EscapeDataString("en|" + target) + "&q=" + Uri.EscapeDataString(source)),
            OnlineTranslationProviderKind.Apertium => new HttpRequestMessage(HttpMethod.Get, endpoint.AbsoluteUri.TrimEnd('/') +
                "/translate?langpair=" + Uri.EscapeDataString("eng|" + target) + "&format=txt&markUnknown=no&q=" + Uri.EscapeDataString(source)),
            _ => throw new InvalidOperationException("未知翻译服务。")
        };
    }

    private static async Task<HashSet<string>?> ReadProviderLanguagesAsync(OnlineTranslationProvider provider, Uri endpoint,
        ProviderState state, CancellationToken ct)
    {
        if (state.Targets != null && state.LanguagesExpireUtc > DateTime.UtcNow) return state.Targets;
        // LibreTranslate advertises installed source/target pairs through this anonymous
        // endpoint. An instance requesting authorization is skipped for this configuration.
        var apertium = provider.Kind == OnlineTranslationProviderKind.Apertium;
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint.AbsoluteUri.TrimEnd('/') + (apertium ? "/listPairs" : "/languages"));
        using var document = await ReadProviderResponseAsync(provider, state, request, true, ct).ConfigureAwait(false);
        if (document == null) return null;
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rowsRoot = document.RootElement;
        if (apertium)
        {
            if (MyMemoryAnonymousQuota.ResponseStatus(rowsRoot) != 200 || !rowsRoot.TryGetProperty("responseData", out rowsRoot) ||
                rowsRoot.ValueKind != JsonValueKind.Array) return null;
            foreach (var pair in rowsRoot.EnumerateArray())
                if (pair.ValueKind == JsonValueKind.Object && pair.TryGetProperty("sourceLanguage", out var source) &&
                    source.ValueKind == JsonValueKind.String && source.GetString() == "eng" &&
                    pair.TryGetProperty("targetLanguage", out var target) && target.ValueKind == JsonValueKind.String)
                    targets.Add(target.GetString()!);
        }
        else
        {
            if (rowsRoot.ValueKind != JsonValueKind.Array) return null;
            foreach (var item in rowsRoot.EnumerateArray())
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String &&
                code.GetString() == "en" && item.TryGetProperty("targets", out var rows) && rows.ValueKind == JsonValueKind.Array)
                foreach (var row in rows.EnumerateArray()) if (row.ValueKind == JsonValueKind.String) targets.Add(row.GetString()!);
        }
        state.Targets = targets; state.LanguagesExpireUtc = DateTime.UtcNow.AddHours(24);
        return targets;
    }

    private static string? MatchApertiumTarget(string target, HashSet<string> supported)
    {
        if (supported.TryGetValue(target, out var exact)) return exact;
        var code = target.ToLowerInvariant() switch
        { "es" => "spa", "eo" => "epo", "ca" => "cat", "gl" => "glg", "hr" => "hbs_HR", "bs" => "hbs_BS", "sr" => "hbs_SR", _ => target };
        return supported.TryGetValue(code, out var result) ? result : null;
    }

    private static void StopMyMemory(OnlineTranslationProvider provider, ProviderState state)
    {
        state.Stopped = true;
        ProviderStatuses[provider.Kind] = "MyMemory 本轮已暂停，不会自动重试；额度不足或网络异常时保留已有译文。自动补译最多使用 3000 字符 / 24 小时。";
    }

    private static async Task<string?> TranslateMyMemoryAsync(OnlineTranslationProvider provider, Uri endpoint, ProviderState state,
        string source, string target, int revision, CancellationToken ct)
    {
        // Official /get accepts one segment (500 UTF-8 bytes), never a page or a
        // multi-paragraph batch. Only opted-in static UI templates reach here.
        // https://mymemory.translated.net/doc/spec.php
        // https://mymemory.translated.net/terms-and-conditions
        var output = new StringBuilder();
        foreach (var segment in SplitMyMemorySource(source))
        {
            ct.ThrowIfCancellationRequested();
            if (revision != OnlineTranslationProviderSettings.Revision) return null;
            if (!segment.Translate) { output.Append(segment.Text); continue; }
            await PaceProviderAsync(state, ct).ConfigureAwait(false);
            if (!await MyMemoryAnonymousQuota.TryReserveAsync(segment.Text, automatic: true, ct).ConfigureAwait(false))
            { StopMyMemory(provider, state); return null; }
            ct.ThrowIfCancellationRequested();
            if (revision != OnlineTranslationProviderSettings.Revision) return null;
            using var request = CreateProviderRequest(provider, endpoint, segment.Text, target);
            using var document = await ReadProviderResponseAsync(provider, state, request, false, ct).ConfigureAwait(false);
            if (document == null) { StopMyMemory(provider, state); return null; }
            var root = document.RootElement;
            if (MyMemoryAnonymousQuota.IsQuotaResponse(root))
            {
                await MyMemoryAnonymousQuota.PauseAfterQuotaResponseAsync().ConfigureAwait(false);
                StopMyMemory(provider, state); return null;
            }
            if (MyMemoryAnonymousQuota.ResponseStatus(root) != 200 || !root.TryGetProperty("responseData", out var data) ||
                data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("translatedText", out var text) ||
                text.ValueKind != JsonValueKind.String)
            { StopMyMemory(provider, state); return null; }
            var translated = WebUtility.HtmlDecode(text.GetString());
            if (string.IsNullOrWhiteSpace(translated) || !Validate(segment.Text, translated))
            { StopMyMemory(provider, state); return null; }
            output.Append(translated.Trim());
        }
        if (revision != OnlineTranslationProviderSettings.Revision) return null;
        ProviderStatuses[provider.Kind] = "最近一次匿名请求成功；逐段补译受本机 3000 字符 / 24 小时自动预算及服务共享配额限制。";
        return output.ToString();
    }

    private static IReadOnlyList<SummaryTranslationService.Segment> SplitMyMemorySource(string source)
    {
        var segments = new List<SummaryTranslationService.Segment>();
        var markers = Regex.Matches(source, @"XCL2PH[0-9]+X", RegexOptions.CultureInvariant);
        for (var cursor = 0; cursor < source.Length;)
        {
            var start = cursor;
            while (cursor < source.Length && char.IsWhiteSpace(source[cursor])) cursor++;
            if (cursor > start) segments.Add(new(source[start..cursor], false));
            if (cursor == source.Length) break;
            var lineEnd = cursor;
            while (lineEnd < source.Length && source[lineEnd] != '\n' && source[lineEnd] != '\r') lineEnd++;
            var end = cursor;
            var bytes = 0;
            while (end < lineEnd)
            {
                var rune = Rune.GetRuneAt(source, end);
                if (bytes + rune.Utf8SequenceLength > 500) break;
                bytes += rune.Utf8SequenceLength;
                end += rune.Utf16SequenceLength;
            }
            if (end < lineEnd)
            {
                var wordEnd = end;
                while (wordEnd > cursor && !char.IsWhiteSpace(source[wordEnd - 1])) wordEnd--;
                if (wordEnd > cursor) end = wordEnd;
                foreach (Match marker in markers)
                    if (marker.Index < end && marker.Index + marker.Length > end) end = marker.Index;
            }
            while (end > cursor && char.IsWhiteSpace(source[end - 1])) end--;
            if (end <= cursor) throw new InvalidOperationException("无法安全分割翻译模板。");
            segments.Add(new(source[cursor..end], true));
            cursor = end;
        }
        return segments;
    }

    private static async Task PaceProviderAsync(ProviderState state, CancellationToken ct)
    {
        var delay = state.NextRequestUtc - DateTime.UtcNow;
        if (delay > TimeSpan.Zero) await Task.Delay(delay, ct).ConfigureAwait(false);
        state.NextRequestUtc = DateTime.UtcNow.AddSeconds(1);
    }

    private static string? MatchTarget(string target, HashSet<string> supported)
    {
        if (supported.TryGetValue(target, out var exact)) return exact;
        var alias = target.ToLowerInvariant() switch
        {
            "zh" or "zh-cn" => "zh-Hans", "zh-tw" => "zh-Hant", "iw" => "he", "jw" => "jv", _ => target
        };
        return supported.TryGetValue(alias, out var result) ? result : null;
    }

    private static void SkipAuthorization(OnlineTranslationProvider provider, ProviderState state)
    {
        state.RequiresAuthorization = true;
        ProviderStatuses[provider.Kind] = "此端点拒绝匿名访问，已跳过；不会请求或发送任何凭据。可使用其他无需授权的服务。";
    }

    private static bool IsAuthorizationError(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.String)
            return false;
        var message = error.GetString() ?? "";
        return new[] { "api key", "api_key", "apikey", "authentication", "authorization", "unauthorized", "forbidden", "密钥", "授权" }
            .Any(word => message.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<JsonDocument?> ReadProviderResponseAsync(OnlineTranslationProvider provider, ProviderState state,
        HttpRequestMessage request, bool languageMetadata, CancellationToken ct)
    {
        await ProviderConnections.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (provider.Kind == OnlineTranslationProviderKind.Apertium)
                await PaceProviderAsync(state, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (state.Revision != OnlineTranslationProviderSettings.Revision) return null;
            request.Headers.UserAgent.ParseAdd("XCL2-Launcher/2.3");
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if ((provider.Kind is OnlineTranslationProviderKind.LibreTranslate or OnlineTranslationProviderKind.Apertium) && (status is 401 or 403))
            { SkipAuthorization(provider, state); return null; }
            if (provider.Kind == OnlineTranslationProviderKind.MyMemory && status == 429)
            { await MyMemoryAnonymousQuota.PauseAfterQuotaResponseAsync().ConfigureAwait(false); StopMyMemory(provider, state); return null; }
            if (!response.IsSuccessStatusCode && status != 400)
            { SetFailureCooldown(provider, state, response); return null; }
            if (response.StatusCode == HttpStatusCode.PartialContent) return null;
            var limit = languageMetadata ? 1024 * 1024 : 128 * 1024;
            if (response.Content.Headers.ContentLength > limit) return null;
            await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var bytes = new MemoryStream();
            var buffer = new byte[4096]; int read;
            while ((read = await body.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
            {
                if (bytes.Length + read > limit) return null;
                bytes.Write(buffer, 0, read);
            }
            var document = JsonDocument.Parse(bytes.ToArray(), new JsonDocumentOptions { MaxDepth = 16 });
            if ((provider.Kind is OnlineTranslationProviderKind.LibreTranslate or OnlineTranslationProviderKind.Apertium) && IsAuthorizationError(document.RootElement))
            { document.Dispose(); SkipAuthorization(provider, state); return null; }
            if (!response.IsSuccessStatusCode || document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("error", out _))
            { document.Dispose(); SetFailureCooldown(provider, state, response); return null; }
            return document;
        }
        finally { ProviderConnections.Release(); }
    }

    private static void SetFailureCooldown(OnlineTranslationProvider provider, ProviderState state, HttpResponseMessage response)
    {
        if (provider.Kind == OnlineTranslationProviderKind.MyMemory)
        { StopMyMemory(provider, state); return; }
        var status = (int)response.StatusCode;
        var delay = status == 429
            ? response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromMinutes(1)
            : TimeSpan.FromSeconds(30);
        delay = TimeSpan.FromSeconds(Math.Clamp(delay.TotalSeconds, 1, 3600));
        state.RetryAfterUtc = DateTime.UtcNow + delay;
        ProviderStatuses[provider.Kind] = $"服务暂不可用（HTTP {status}），约 {Math.Ceiling(delay.TotalSeconds)} 秒后再试；已有译文仍可离线使用。";
    }
}
