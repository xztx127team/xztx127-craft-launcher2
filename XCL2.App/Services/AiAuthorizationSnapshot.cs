using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>Pending consent is bound to its original authority and can never revive after revocation.</summary>
internal sealed class AiAuthorizationSnapshot
{
    private static readonly object Gate = new();
    private static readonly List<WeakReference<AiAuthorizationSnapshot>> Pending = new();
    private static readonly AsyncLocal<ToolScope?> Current = new();
    private readonly AiRequestEndpointScope? _endpointScope = AiRequestEndpointScope.Current.Value;
    private int _revoked;

    internal static string ChangedMessage => Loc.T("Str_AiPermission_AuthorizationChanged",
        "授权、工作目录或 AI 接口已变更，本次操作已停止；此前执行的部分可能已经产生修改。请重新发起请求以便确认。");
    internal string Fingerprint { get; }
    internal bool IsRevoked => Volatile.Read(ref _revoked) != 0;

    internal AiAuthorizationSnapshot(AiAssistantConfig config)
    {
        Fingerprint = CreateFingerprint(config);
        lock (Gate)
        {
            Pending.RemoveAll(reference => !reference.TryGetTarget(out _));
            Pending.Add(new(this));
        }
    }

    // Called synchronously on settings saves and live AI config changes. Polling alone can
    // miss a quick revoke/restore while a confirmation dialog or queued action is pending.
    internal static void ObserveConfiguration(AiAssistantConfig? config)
    {
        string? fingerprint = null;
        try { if (config != null) fingerprint = CreateFingerprint(config); }
        catch { /* Concurrent or invalid configuration cannot extend outstanding authority. */ }
        lock (Gate)
        {
            for (var index = Pending.Count - 1; index >= 0; index--)
            {
                if (!Pending[index].TryGetTarget(out var snapshot)) { Pending.RemoveAt(index); continue; }
                if (snapshot.Fingerprint != fingerprint) Interlocked.Exchange(ref snapshot._revoked, 1);
            }
        }
    }

    internal bool IsCurrent(AiAssistantConfig? config)
    {
        if (IsRevoked) return false;
        try
        {
            if (config != null && Fingerprint == CreateFingerprint(config))
            {
                _endpointScope?.DemandUnchanged(config);
                return !IsRevoked;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* Fail closed, including mutable collections changed during serialization. */ }
        Interlocked.Exchange(ref _revoked, 1);
        return false;
    }

    internal static IDisposable EnterToolScope(Func<AiAssistantConfig?> currentConfig)
    {
        // Nested compatibility entry points retain their caller's snapshot.
        Current.Value?.Demand();
        var scope = new ToolScope(currentConfig, Current.Value);
        scope.Demand();
        Current.Value = scope;
        return scope;
    }

    internal static void DemandCurrent() => Current.Value?.Demand();

    private sealed class ToolScope : IDisposable
    {
        private readonly Func<AiAssistantConfig?> _currentConfig;
        private readonly ToolScope? _previous;
        private readonly AiAuthorizationSnapshot _snapshot;
        internal ToolScope(Func<AiAssistantConfig?> currentConfig, ToolScope? previous)
        {
            _currentConfig = currentConfig;
            _previous = previous;
            _snapshot = new(currentConfig() ?? throw new UnauthorizedAccessException(ChangedMessage));
        }
        internal void Demand()
        {
            _previous?.Demand();
            if (!_snapshot.IsCurrent(_currentConfig())) throw new UnauthorizedAccessException(ChangedMessage);
        }
        public void Dispose() => Current.Value = _previous;
    }

    // Only digests are retained. Accounting, model labels, appearance and temperature do
    // not alter authority. Recipient identity is shared with the actual HTTP routing gate.
    private static string CreateFingerprint(AiAssistantConfig config) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            config.Enabled, config.WorkMode, config.WorkingDirectory, config.WorkingDirectories,
            config.FullDiskAccess, config.AbsoluteAccess, config.UnrestrictedAccess, config.SystemControlAccess,
            config.AllowShellCommands, config.AllowAllShellCommands, config.AllowCrashLogReading,
            CommandPermissions = config.CommandPermissions ?? new AiCommandPermissions(),
            Recipient = AiRequestEndpointScope.Fingerprint(config)
        }))));
}
