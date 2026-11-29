using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>A running turn cannot adopt a newly configured recipient for its existing context.</summary>
internal sealed class AiRequestEndpointScope : IDisposable
{
    internal static readonly AsyncLocal<AiRequestEndpointScope?> Current = new();
    internal static string ChangedMessage => Loc.T("Str_AiProvider_ScopeChanged", "AI 接口、密钥或模型路由已变更，本轮已停止。请检查新接口后重新发送；旧工具上下文不会自动发送给新接口。");
    private readonly Func<AiAssistantConfig> _currentConfig;
    private readonly Func<long> _currentRevision;
    private readonly long _revision;
    private readonly string _fingerprint;
    private readonly CancellationTokenSource _cancellation;
    private readonly Timer _monitor;
    private int _changed;
    private int _disposed;

    internal AiRequestEndpointScope(Func<AiAssistantConfig> currentConfig, Func<long> currentRevision, CancellationToken ct)
    {
        _currentConfig = currentConfig;
        _currentRevision = currentRevision;
        _revision = currentRevision();
        _fingerprint = Fingerprint(currentConfig());
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _monitor = new Timer(_ => CheckForChange(), null, TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(250));
    }

    internal CancellationToken Token => _cancellation.Token;
    internal bool HasChanged => Volatile.Read(ref _changed) != 0;

    internal void DemandUnchanged(AiAssistantConfig config)
    {
        CheckForChange();
        if (!HasChanged && _fingerprint != Fingerprint(config)) Revoke();
        if (HasChanged) throw new InvalidOperationException(ChangedMessage);
        Token.ThrowIfCancellationRequested();
    }

    private void CheckForChange()
    {
        if (Volatile.Read(ref _disposed) != 0 || HasChanged) return;
        try
        {
            if (_revision == _currentRevision() && _fingerprint == Fingerprint(_currentConfig())) return;
        }
        catch { /* Concurrent edits cannot extend permission to send existing context. */ }
        Revoke();
    }

    private void Revoke()
    {
        if (Interlocked.Exchange(ref _changed, 1) != 0) return;
        try { _cancellation.Cancel(); }
        catch (ObjectDisposedException) { }
        catch (AggregateException) { /* All cancellation callbacks were still attempted. */ }
    }

    // Include all recipient/routing choices, but not accounting, appearance, temperature or
    // tool-result history. Keep only a digest; never retain credentials in diagnostic state.
    internal static string Fingerprint(AiAssistantConfig config) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            config.UseCustomApiKey, config.MixBuiltInApi, config.BaseUrl, config.ApiProtocol,
            config.ApiKey, config.ApiKeys,
            Endpoints = config.ApiEndpoints?.Select(e => e == null ? null : new { e.Id, e.Enabled, e.BaseUrl, e.Protocol, e.ApiKeys }),
            Models = config.CustomModels?.Select(m => m == null ? null : new { m.Id, m.ProviderId, m.ProviderBaseUrl, m.ProviderApiKey, m.Tier }),
            config.ModelTierOverrides, config.SelectedModel, config.NormalModelId, config.ExpertModelId,
            config.RoutingMode, config.AutoModelRouting, config.EnableEndpointFailover, config.EnableApiKeyFailover,
            config.AcceptedTermsVersion, config.EffectivePseudoAiMode
        }))));

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _monitor.Dispose();
        _cancellation.Dispose();
    }
}
