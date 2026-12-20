using System.Collections.Immutable;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace XCL2.App.Services;

public static partial class LocalizationService
{
    private static CancellationTokenSource? _onlineBetaCancellation;
    private static int _onlineBetaCompleted;
    private static int _onlineBetaTotal;
    private static int _onlineSettingsRefreshQueued;
    private static string? _onlineProgressCode;
    public static int OnlineBetaCompleted => Volatile.Read(ref _onlineBetaCompleted);
    public static int OnlineBetaTotal => Volatile.Read(ref _onlineBetaTotal);
    public static event Action? OnlineBetaProgressChanged;

    public static bool IsOnlineBeta(string? code)
        => SupportedLanguages.Any(option => option.IsOnlineBeta
            && string.Equals(option.Code, code, StringComparison.OrdinalIgnoreCase));

    internal static bool CanRequestOnlineBeta(string? selectedCode, string? consentCode)
        => IsOnlineBeta(selectedCode) && !string.IsNullOrWhiteSpace(consentCode)
           && string.Equals(selectedCode, consentCode, StringComparison.OrdinalIgnoreCase);

    private static void CancelUnconsentedOnlineTranslation()
    {
        if (CanRequestOnlineBeta(CurrentLanguageCode, ConfigService.Active?.Config.BetaOnlineTranslationConsentCode)) return;
        try { Volatile.Read(ref _onlineBetaCancellation)?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private static void NotifyBetaProgress()
    {
        if (OnlineBetaProgressChanged is not { } handlers) return;
        foreach (Action handler in handlers.GetInvocationList())
            try { handler(); }
            catch (Exception ex) { ErrorPresenter.LogFallback("Refresh online beta progress", ex); }
    }

    private static void OnOnlineTranslationSettingsChanged()
    {
        // Cancel immediately even if the dispatcher is busy: an old provider response
        // must never become visible after its credentials/endpoint/order were changed.
        try { Volatile.Read(ref _onlineBetaCancellation)?.Cancel(); } catch (ObjectDisposedException) { }
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted ||
            Interlocked.Exchange(ref _onlineSettingsRefreshQueued, 1) != 0) return;
        try
        {
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                Interlocked.Exchange(ref _onlineSettingsRefreshQueued, 0);
                if (_activeLanguageDictionary is { } dictionary && IsOnlineBeta(CurrentLanguageCode))
                    StartOrCancelBetaTranslation(CurrentLanguageCode, dictionary);
            }));
        }
        catch (InvalidOperationException) when (dispatcher.HasShutdownStarted)
        { Interlocked.Exchange(ref _onlineSettingsRefreshQueued, 0); }
    }

    private static void StartOrCancelBetaTranslation(string code, ResourceDictionary activeDictionary)
    {
        var old = Interlocked.Exchange(ref _onlineBetaCancellation, null);
        try { old?.Cancel(); } catch (ObjectDisposedException) { }
        if (_onlineProgressCode != code || !IsOnlineBeta(code))
        {
            _onlineProgressCode = code;
            Volatile.Write(ref _onlineBetaCompleted, 0);
            Volatile.Write(ref _onlineBetaTotal, 0);
            NotifyBetaProgress();
        }
        var selected = SupportedLanguages.FirstOrDefault(o => o.IsOnlineBeta && o.Code == code);
        if (selected is null || !CanRequestOnlineBeta(code, ConfigService.Active?.Config.BetaOnlineTranslationConsentCode))
            return;

        // Source templates stay separate from translated display text. Retrying the same
        // language or changing a provider must never translate a previous translation.
        var baseline = Volatile.Read(ref _activeBaseStrings);
        var currentDisplay = Volatile.Read(ref _activeStrings);
        var cts = new CancellationTokenSource();
        Interlocked.Exchange(ref _onlineBetaCancellation, cts);
        var dispatcher = Application.Current.Dispatcher;
        _ = Task.Run(async () =>
        {
            var english = baseline.Where(pair => pair.Value.Any(char.IsLetter))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            // Persistent immutable updates copy only changed paths, not all 7,800
            // strings for each small translated batch. UI and worker readers stay safe.
            var displayed = currentDisplay.ToImmutableDictionary(StringComparer.Ordinal);
            var completed = new HashSet<string>(StringComparer.Ordinal);
            var published = Stopwatch.StartNew();
            bool firstDelivery = true;

            bool CanPublish()
            {
                if (cts.IsCancellationRequested || !ReferenceEquals(Volatile.Read(ref _onlineBetaCancellation), cts) ||
                    CurrentLanguageCode != code || !ReferenceEquals(_activeLanguageDictionary, activeDictionary) ||
                    !Application.Current.Resources.MergedDictionaries.Contains(activeDictionary) ||
                    !CanRequestOnlineBeta(code, ConfigService.Active?.Config.BetaOnlineTranslationConsentCode))
                {
                    cts.Cancel();
                    return false;
                }
                return true;
            }

            async Task DeliverAsync(IReadOnlyDictionary<string, string> batch, CancellationToken cancellation)
            {
                cancellation.ThrowIfCancellationRequested();
                var changed = new List<KeyValuePair<string, string>>(batch.Count);
                foreach (var pair in batch)
                {
                    if (!english.TryGetValue(pair.Key, out var source) ||
                        !OnlineBetaUiTranslation.Validate(source, pair.Value)) continue;
                    completed.Add(pair.Key);
                    if (!displayed.TryGetValue(pair.Key, out var current) || current != pair.Value) changed.Add(pair);
                }
                // Reused translations can finish many tiny page groups without any
                // network wait. Keep those groups from monopolizing the dispatcher.
                var remainingDelay = 100 - published.ElapsedMilliseconds;
                if (!firstDelivery && remainingDelay > 0)
                    await Task.Delay((int)remainingDelay, cancellation).ConfigureAwait(false);
                firstDelivery = false;

                foreach (var slice in changed.Chunk(256))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (dispatcher.HasShutdownStarted) return;
                    displayed = displayed.SetItems(slice);
                    var snapshot = displayed;
                    await dispatcher.InvokeAsync(() =>
                    {
                        if (!CanPublish()) return;
                        // ResourceDictionary batches invalidate DynamicResource owners
                        // once at EndInit, rather than once per translated key.
                        activeDictionary.BeginInit();
                        try
                        {
                            foreach (var pair in slice) activeDictionary[pair.Key] = pair.Value;
                            Volatile.Write(ref _activeStrings, snapshot);
                        }
                        finally { activeDictionary.EndInit(); }
                    }, DispatcherPriority.Background, cancellation);
                }
                cancellation.ThrowIfCancellationRequested();
                if (dispatcher.HasShutdownStarted) return;
                var count = completed.Count;
                await dispatcher.InvokeAsync(() =>
                {
                    if (!CanPublish()) return;
                    var progressChanged = OnlineBetaTotal != english.Count || OnlineBetaCompleted != count;
                    Volatile.Write(ref _onlineBetaTotal, english.Count);
                    Volatile.Write(ref _onlineBetaCompleted, count);
                    if (progressChanged) NotifyBetaProgress();
                    // Incoming translations never trigger LanguageChanged, rebuild
                    // pages, reset styles, or touch content supplied by the user.
                }, DispatcherPriority.Background, cancellation);
                published.Restart();
            }
            try
            {
                await OnlineBetaUiTranslation.MaintainCacheAsync(cts.Token).ConfigureAwait(false);
                var cache = OnlineBetaUiTranslation.Load(code);
                var cached = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (key, source) in english)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    if (OnlineBetaUiTranslation.TryCached(key, source, cache, out var translated)) cached[key] = translated;
                }
                await DeliverAsync(cached, cts.Token).ConfigureAwait(false);
                await OnlineBetaUiTranslation.TranslateCatalogueAsync(code, selected.OnlineTranslationCode,
                    english, cache, DeliverAsync, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested || dispatcher.HasShutdownStarted) { }
            catch (Exception ex)
            { ErrorPresenter.LogFallback("Online beta interface translation (offline fallback retained)", ex); }
            finally
            {
                Interlocked.CompareExchange(ref _onlineBetaCancellation, null, cts);
                cts.Dispose();
            }
        });
    }
}
