using System.IO;
using System.Text.Json;
using XCL2.App.Models;

namespace XCL2.App.Services;

internal static class OnlineTranslationProviderSettings
{
    private static readonly object Gate = new();
    private static List<OnlineTranslationProvider>? _providers;
    private static int _revision;
    internal static int Revision => Volatile.Read(ref _revision);
    internal static event Action? SettingsChanged;
    internal static string LoadWarning { get; private set; } = "";
    private static string SettingsPath => Path.Combine(App.DataDir, "translation-providers.json");
    internal static string EnabledSummary
    {
        get
        {
            var names = Read().Where(p => p.Enabled).Select(p => p.Name).ToArray();
            return names.Length == 0 ? "未启用在线翻译提供商" : string.Join("、", names);
        }
    }

    internal static List<OnlineTranslationProvider> Read()
    {
        lock (Gate)
        {
            _providers ??= Load();
            return _providers.Select(provider => provider.Clone()).ToList();
        }
    }

    private static List<OnlineTranslationProvider> Defaults(bool enablePublic = true) =>
    [
        new() { Kind = OnlineTranslationProviderKind.GooglePublic, Enabled = enablePublic,
            Endpoint = "https://translate.googleapis.com/translate_a/single" },
        new() { Kind = OnlineTranslationProviderKind.LibreTranslate, Endpoint = "http://localhost:5000" },
        new() { Kind = OnlineTranslationProviderKind.MyMemory, Enabled = enablePublic, Endpoint = "https://api.mymemory.translated.net/get" },
        new() { Kind = OnlineTranslationProviderKind.Apertium, Enabled = enablePublic, Endpoint = "https://apertium.org/apy" }
    ];

    private static List<OnlineTranslationProvider> Load()
    {
        List<OnlineTranslationProvider> providers;
        var needsRewrite = false;
        try
        {
            // Opening the exact file distinguishes a new installation from an unreadable
            // existing preference file. Only a new installation enables public providers 1, 3 and 4 by default.
            using var stream = new FileStream(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > 128 * 1024) throw new InvalidDataException();
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() > 32) throw new InvalidDataException();
            providers = new List<OnlineTranslationProvider>();
            var seen = new HashSet<OnlineTranslationProviderKind>();
            foreach (var row in root.EnumerateArray())
            {
                // Whitelist projection only: never deserialize, decrypt or copy legacy
                // secret values. A rewrite serializes just Kind, Enabled and Endpoint.
                if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("Kind", out var kindValue) ||
                    !TryReadLegacyKind(kindValue, out var kind) || !seen.Add(kind))
                { needsRewrite = true; continue; }
                var provider = new OnlineTranslationProvider
                {
                    Kind = kind,
                    Enabled = row.TryGetProperty("Enabled", out var enabled) && enabled.ValueKind == JsonValueKind.True,
                    Endpoint = row.TryGetProperty("Endpoint", out var endpoint) && endpoint.ValueKind == JsonValueKind.String
                        ? endpoint.GetString()?.Trim().TrimEnd('/') ?? "" : ""
                };
                var hadStoredCredential = false;
                foreach (var property in row.EnumerateObject())
                {
                    if (property.Name is not ("Kind" or "Enabled" or "Endpoint")) needsRewrite = true;
                    if (property.Name.Equals("ProtectedApiKey", StringComparison.OrdinalIgnoreCase) ||
                        property.Name.Equals("ApiKey", StringComparison.OrdinalIgnoreCase))
                    {
                        // Only inspect whether a value was present; do not materialize its
                        // contents. Previously authenticated instances are not anonymous.
                        hadStoredCredential |= property.Value.ValueKind != JsonValueKind.Null &&
                            !(property.Value.ValueKind == JsonValueKind.String && property.Value.ValueEquals(""));
                    }
                }
                if (provider.Kind == OnlineTranslationProviderKind.LibreTranslate && hadStoredCredential)
                { provider.Enabled = false; needsRewrite = true; }
                if (!TryEndpoint(provider, out _))
                {
                    provider.Enabled = false;
                    provider.Endpoint = Defaults(false).Single(p => p.Kind == kind).Endpoint;
                    needsRewrite = true;
                }
                providers.Add(provider);
            }
            foreach (var missing in Defaults(false))
                if (seen.Add(missing.Kind)) { providers.Add(missing); needsRewrite = true; }
            // Preserve the surviving order and every explicit disabled choice. Removed
            // providers never cause a different service to be enabled automatically.
        }
        catch (FileNotFoundException) { return Defaults(); }
        catch (DirectoryNotFoundException) { return Defaults(); }
        catch (Exception error) when (error is JsonException or InvalidDataException)
        {
            providers = Defaults(false);
            needsRewrite = true;
            LoadWarning = "原翻译服务配置无效，已停用全部在线服务；请重新选择。";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LoadWarning = "无法读取翻译服务设置，已暂停所有在线服务；请检查配置文件的读取权限。";
            return Defaults(false);
        }
        if (needsRewrite)
        {
            try { Write(providers); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                LoadWarning = "旧翻译配置中的已移除字段未能从文件清理；当前进程不会读取或使用它们。请检查写入权限后重新保存。";
            }
        }
        return providers;
    }

    private static bool TryReadLegacyKind(JsonElement value, out OnlineTranslationProviderKind kind)
    {
        kind = default;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
        {
            if (number is not (1 or 4 or 5 or 6)) return false;
            kind = (OnlineTranslationProviderKind)number;
            return true;
        }
        if (value.ValueKind != JsonValueKind.String) return false;
        var name = value.GetString();
        if (string.Equals(name, "GooglePublic", StringComparison.OrdinalIgnoreCase) || name == "1")
        { kind = OnlineTranslationProviderKind.GooglePublic; return true; }
        if (string.Equals(name, "LibreTranslate", StringComparison.OrdinalIgnoreCase) || name == "4")
        { kind = OnlineTranslationProviderKind.LibreTranslate; return true; }
        if (string.Equals(name, "MyMemory", StringComparison.OrdinalIgnoreCase) || name == "5")
        { kind = OnlineTranslationProviderKind.MyMemory; return true; }
        if (string.Equals(name, "Apertium", StringComparison.OrdinalIgnoreCase) || name == "6")
        { kind = OnlineTranslationProviderKind.Apertium; return true; }
        return false;
    }

    internal static string? Validate(OnlineTranslationProvider provider)
    {
        if (!Enum.IsDefined(provider.Kind)) return "未知翻译服务。";
        if (!provider.Enabled) return null;
        return TryEndpoint(provider, out _) ? null :
            "地址无效：Google、MyMemory 和 Apertium 使用固定公共地址；LibreTranslate 仅支持无需授权的自托管实例（HTTPS 或本机 HTTP），不能使用 libretranslate.com 托管服务，也不能包含账户、查询参数或片段。";
    }

    internal static bool TryEndpoint(OnlineTranslationProvider provider, out Uri? uri)
    {
        if (!Uri.TryCreate(provider.Endpoint?.Trim(), UriKind.Absolute, out uri) ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) ||
            provider.Endpoint!.Length > 2048) return false;
        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (provider.Kind == OnlineTranslationProviderKind.LibreTranslate)
        {
            // The official hosted service requires authentication. No credentials or
            // query-string authorization are supported by the anonymous integration.
            if (host == "libretranslate.com" || host.EndsWith(".libretranslate.com", StringComparison.Ordinal)) return false;
            return uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback;
        }
        if (uri.Scheme != "https" || !uri.IsDefaultPort) return false;
        var path = uri.AbsolutePath.TrimEnd('/');
        return provider.Kind switch
        {
            OnlineTranslationProviderKind.GooglePublic => host == "translate.googleapis.com" && path == "/translate_a/single",
            OnlineTranslationProviderKind.MyMemory => host == "api.mymemory.translated.net" && path == "/get",
            OnlineTranslationProviderKind.Apertium => host == "apertium.org" && path == "/apy",
            _ => false
        };
    }

    internal static void Save(IReadOnlyList<OnlineTranslationProvider> draft)
    {
        var copy = draft.Select(p => p.Clone()).ToList();
        var expected = Enum.GetValues<OnlineTranslationProviderKind>().Length;
        if (copy.Count != expected || copy.Select(p => p.Kind).Distinct().Count() != expected || copy.Any(p => !Enum.IsDefined(p.Kind)))
            throw new InvalidDataException("翻译服务列表不完整。");
        foreach (var provider in copy)
        {
            provider.Endpoint = provider.Endpoint.Trim().TrimEnd('/');
            if (Validate(provider) is { } error) throw new InvalidDataException(provider.Name + "：" + error);
            if (!TryEndpoint(provider, out _))
                provider.Endpoint = Defaults(false).Single(p => p.Kind == provider.Kind).Endpoint;
        }
        lock (Gate)
        {
            Write(copy);
            _providers = copy;
            LoadWarning = "";
            Interlocked.Increment(ref _revision);
        }
        OnlineBetaUiTranslation.ResetProviderState();
        if (SettingsChanged is { } changed)
            foreach (Action handler in changed.GetInvocationList())
                try { handler(); } catch (Exception error) { ErrorPresenter.LogFallback("刷新在线翻译配置", error); }
    }

    private static void Write(IReadOnlyList<OnlineTranslationProvider> providers)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(providers, new JsonSerializerOptions { WriteIndented = true });
        Directory.CreateDirectory(App.DataDir);
        var temporary = SettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temporary, bytes); File.Move(temporary, SettingsPath, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
