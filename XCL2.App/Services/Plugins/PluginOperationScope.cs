namespace XCL2.App.Services.Plugins;

/// <summary>Host-owned authorization state, never supplied by an IPC request.</summary>
internal interface IPluginOperationAuthority
{
    string Identity { get; }
    long Revision { get; }
    CancellationToken Stopping { get; }
    event Action? AuthorizationChanged;
    void EnsureActive();
    void Demand(string permission);
}

/// <summary>Binds an operation to one host context, identity, revision and permission set.</summary>
internal sealed class PluginOperationScope : IDisposable
{
    private readonly IPluginOperationAuthority _authority;
    private readonly string _identity;
    private readonly string[] _permissions;
    private readonly long _revision;
    private readonly CancellationTokenSource _linked;
    internal CancellationToken Token => _linked.Token;
    internal PluginOperationScope(IPluginOperationAuthority authority, CancellationToken ct, params string[] permissions)
    {
        _authority = authority;
        _identity = authority.Identity;
        _revision = authority.Revision;
        _permissions = permissions.Distinct(StringComparer.Ordinal).ToArray();
        _linked = CancellationTokenSource.CreateLinkedTokenSource(ct, authority.Stopping);
        authority.AuthorizationChanged += OnAuthorizationChanged;
        try { Check(); }
        catch { Dispose(); throw; }
    }
    private void OnAuthorizationChanged() { try { _linked.Cancel(); } catch (ObjectDisposedException) { } }
    internal void Check()
    {
        _authority.EnsureActive();
        DemandSameAuthorization();
        foreach (var permission in _permissions) _authority.Demand(permission);
        // A permission implementation can observe a concurrent revision change.
        DemandSameAuthorization();
        Token.ThrowIfCancellationRequested();
    }
    private void DemandSameAuthorization()
    {
        if (_revision != _authority.Revision || !string.Equals(_identity, _authority.Identity, StringComparison.Ordinal))
            throw new PluginOperationException("AuthorizationChanged", "操作期间授权已变更，请重新请求。");
    }
    public void Dispose() { _authority.AuthorizationChanged -= OnAuthorizationChanged; _linked.Dispose(); }
}
