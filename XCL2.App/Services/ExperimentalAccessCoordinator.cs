using System.Security.Cryptography;

namespace XCL2.App.Services;

/// <summary>Single-process serialized lifecycle. Persistence is injected so failure paths are testable.</summary>
public sealed class ExperimentalAccessCoordinator
{
    private readonly object _sync = new();
    private readonly Action<ExperimentalAccessState> _persist;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<string, string, bool> _verifyPermanent;
    private ExperimentalAccessState _state;
    private bool _initialized;
    private bool _inTransaction;
    public event Action? Changed;

    public ExperimentalAccessCoordinator(ExperimentalAccessState state, Action<ExperimentalAccessState> persist,
        Func<DateTimeOffset>? clock = null, Func<string, string, bool>? verifyPermanent = null)
    {
        _state = ExperimentalAccessTransaction.Clone(state);
        _persist = persist; _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _verifyPermanent = verifyPermanent ?? ((_, _) => false);
    }
    public void InitializeSession() => Execute(_ => true);
    public string DeviceId => Execute(_ => _state.DeviceId);
    public ExperimentalKeyCycleStatus GetGlobalStatus() => Execute(policy => policy.GetGlobalStatus());
    public ExperimentalAccessStatus GetStatus(string feature) => Execute(policy => policy.GetStatus(feature));
    public ExperimentalPasswordSnapshot GetPasswordSnapshot(string feature) => Execute(policy => policy.GetPasswordSnapshot(feature));
    public ExperimentalAccessStatus? GetVerifiedPermanentStatus(string feature)
    {
        lock (_sync)
        {
            if (!ExperimentalFeatureCatalog.All.Any(x => x.Id == feature)) return null;
            if (!_state.Grants.TryGetValue(feature, out var grant) || grant.PermanentKey.Length == 0 ||
                !_verifyPermanent(feature, grant.PermanentKey)) return null;
            return new(feature, _state.CycleId, _state.CycleStartedAt, _state.CycleExpiresAt,
                true, true, grant.AuthorizationId);
        }
    }
    public bool IsUnlocked(string feature) => GetStatus(feature).IsUnlocked;
    public bool Consume(string feature, string? input) => Execute(policy => policy.Unlock(feature, input));
    public void Revoke(string feature) => Execute(policy => { policy.Lock(feature); return true; });
    public void LockAll() => Execute(policy => { policy.LockAll(); return true; });
    public ExperimentalKeyCycleStatus RotateTemporaryKeys() => Execute(policy => policy.GetGlobalStatus(), forceRotation: true);

    /// <summary>Cheap background tick: no cloning, signature verification or write during a valid cycle.</summary>
    public void RefreshIfExpired()
    {
        lock (_sync)
        {
            if (!_initialized || _inTransaction || _clock() < _state.CycleExpiresAt) return;
        }
        Execute(_ => true);
    }

    private T Execute<T>(Func<ExperimentalAccessPolicy, T> action, bool forceRotation = false)
    {
        T result;
        bool rotated;
        lock (_sync)
        {
            if (_inTransaction) throw new InvalidOperationException("实验性功能密钥事务正在保存，请稍后再试。");
            var staged = ExperimentalAccessTransaction.Clone(_state);
            _inTransaction = true;
            try
            {
                var policy = new ExperimentalAccessPolicy(staged, _clock, _verifyPermanent);
                if (!_initialized || forceRotation) policy.RotateTemporaryKeys();
                else policy.EnsureCurrentCycle();
                result = action(policy);
                if (policy.IsDirty) _persist(staged);
                rotated = policy.HasRotated;
                if (_state.TemporarySeed != null) CryptographicOperations.ZeroMemory(_state.TemporarySeed);
                _state = staged;
                _initialized = true;
            }
            catch
            {
                if (staged.TemporarySeed != null) CryptographicOperations.ZeroMemory(staged.TemporarySeed);
                throw;
            }
            finally { _inTransaction = false; }
        }
        // Subscribers may read snapshots or update UI. They must not run inside the persistence lock.
        if (rotated && Changed is { } changed)
            foreach (Action listener in changed.GetInvocationList())
                try { listener(); } catch { /* A presentation failure cannot roll back a committed rotation. */ }
        return result;
    }
}
