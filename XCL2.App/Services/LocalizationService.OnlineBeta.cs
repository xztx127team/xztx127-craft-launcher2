using System.Collections.Frozen;
using System.Windows;
using System.Windows.Threading;

namespace XCL2.App.Services;

public static partial class LocalizationService
{
    private static CancellationTokenSource? _onlineBetaCancellation;
    private static int _onlineBetaCompleted;
    private static int _onlineBetaTotal;
    public static int OnlineBetaCompleted => Volatile.Read(ref _onlineBetaCompleted);
    public static int OnlineBetaTotal => Volatile.Read(ref _onlineBetaTotal);
    public static event Action? OnlineBetaProgressChanged;

    public static bool IsOnlineBeta(string? code)
        => SupportedLanguages.Any(option => option.IsOnlineBeta
            && string.Equals(option.Code, code, StringComparison.OrdinalIgnoreCase));

    internal static bool CanRequestOnlineBeta(string? selectedCode, string? consentCode)
        => IsOnlineBeta(selectedCode) && !string.IsNullOrWhiteSpace(consentCode)
           && string.Equals(selectedCode, consentCode, StringComparison.OrdinalIgnoreCase);

    private static void NotifyBetaProgress()
    {
        if (OnlineBetaProgressChanged is not { } handlers) return;
        foreach (Action handler in handlers.GetInvocationList())
            try { handler(); }
            catch (Exception ex) { ErrorPresenter.LogFallback("Refresh online beta progress", ex); }
    }

    private static void StartOrCancelBetaTranslation(string code, ResourceDictionary activeDictionary)
    {
        var old = Interlocked.Exchange(ref _onlineBetaCancellation, null);
        try { old?.Cancel(); } catch (ObjectDisposedException) { }
        Volatile.Write(ref _onlineBetaCompleted, 0);
        Volatile.Write(ref _onlineBetaTotal, 0);
        NotifyBetaProgress();
        var selected = SupportedLanguages.FirstOrDefault(o => o.IsOnlineBeta && o.Code == code);
        if (selected is null || !CanRequestOnlineBeta(code, ConfigService.Active?.Config.BetaOnlineTranslationConsentCode))
            return;

        // Apply has already loaded the English fallback. Snapshot it once; never load
        // or deserialize a disk cache on the dispatcher (including on launcher startup).
        var english = Volatile.Read(ref _activeStrings);
        Volatile.Write(ref _onlineBetaTotal, english.Count);
        var cts = new CancellationTokenSource();
        Interlocked.Exchange(ref _onlineBetaCancellation, cts);
        var dispatcher = Application.Current.Dispatcher;
        _ = Task.Run(async () =>
        {
            var displayed = new Dictionary<string, string>(english, StringComparer.Ordinal);
            var completed = new HashSet<string>(StringComparer.Ordinal);
            async Task DeliverAsync(IReadOnlyDictionary<string, string> batch, CancellationToken cancellation)
            {
                // Validation and immutable snapshot construction run on this worker.
                var valid = batch.Where(item => english.TryGetValue(item.Key, out var source)
                    && OnlineBetaUiTranslation.Validate(source, item.Value)).ToArray();
                foreach (var (key, value) in valid) { displayed[key] = value; completed.Add(key); }
                var snapshot = displayed.ToFrozenDictionary(StringComparer.Ordinal);
                // Bound each dispatcher turn so input, navigation and downloads keep responding.
                foreach (var slice in valid.Chunk(12))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (dispatcher.HasShutdownStarted) return;
                    await dispatcher.InvokeAsync(() =>
                    {
                        if (cts.IsCancellationRequested || CurrentLanguageCode != code
                            || !Application.Current.Resources.MergedDictionaries.Contains(activeDictionary)) return;
                        foreach (var (key, value) in slice) activeDictionary[key] = value;
                    }, DispatcherPriority.Background, cancellation);
                }
                if (dispatcher.HasShutdownStarted) return;
                await dispatcher.InvokeAsync(() =>
                {
                    if (cts.IsCancellationRequested || CurrentLanguageCode != code
                        || !Application.Current.Resources.MergedDictionaries.Contains(activeDictionary)) return;
                    Volatile.Write(ref _activeStrings, snapshot);
                    Volatile.Write(ref _onlineBetaCompleted, completed.Count);
                    NotifyBetaProgress();
                    // Do not fire LanguageChanged or reset styles for incoming translations:
                    // subscribers may rebuild pages, discard input, or restart expensive work.
                    // DynamicResource labels update in place; code-behind uses the new snapshot
                    // on its next normal refresh or when that interface is opened again.
                }, DispatcherPriority.Background, cancellation);
            }
            try
            {
                await OnlineBetaUiTranslation.MaintainCacheAsync(cts.Token).ConfigureAwait(false);
                var cache = OnlineBetaUiTranslation.Load(code);
                var cached = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (key, source) in english)
                    if (OnlineBetaUiTranslation.TryCached(key, source, cache, out var translated)) cached[key] = translated;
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
