using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace XCL2.App.Services;

public sealed class ExperimentalAccessState
{
    public string DeviceId { get; set; } = Guid.NewGuid().ToString("N");
    public string CycleId { get; set; } = "";
    public DateTimeOffset CycleStartedAt { get; set; }
    public DateTimeOffset CycleExpiresAt { get; set; }
    // The seed is process-local. Restarting intentionally rotates the cycle; no plaintext password is saved.
    [JsonIgnore] public byte[]? TemporarySeed { get; set; }
    public Dictionary<string, ExperimentalAccessGrant> Grants { get; set; } = new(StringComparer.Ordinal);
}

public sealed class ExperimentalAccessGrant
{
    public string TemporaryCycleId { get; set; } = "";
    public int FailedAttempts { get; set; }
    public string PermanentKey { get; set; } = "";
    public string AuthorizationId { get; set; } = "";
}

public sealed record ExperimentalKeyCycleStatus(string CycleId, DateTimeOffset StartedAt,
    DateTimeOffset ExpiresAt, int TemporaryUnlockedCount, int PermanentUnlockedCount);
public sealed record ExperimentalAccessStatus(string FeatureId, string CycleId, DateTimeOffset StartedAt,
    DateTimeOffset ExpiresAt, bool IsUnlocked, bool IsPermanent, string AuthorizationId, bool IsDebug = false);
public sealed record ExperimentalPasswordSnapshot(string FeatureId, string Password, string CycleId,
    DateTimeOffset StartedAt, DateTimeOffset ExpiresAt)
{
    public override string ToString() => $"{FeatureId}: cycle {CycleId}, expires {ExpiresAt:O}, password [redacted]";
}

/// <summary>One process-bound, 24-hour cycle for all temporary keys. Viewing never changes a valid key.</summary>
public sealed class ExperimentalAccessPolicy
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private readonly ExperimentalAccessState _state;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<string, string, bool> _permanentVerifier;
    public bool IsDirty { get; private set; }
    public bool HasRotated { get; private set; }
    public ExperimentalAccessPolicy(ExperimentalAccessState state, Func<DateTimeOffset>? clock = null,
        Func<string, string, bool>? permanentVerifier = null)
    {
        _state = state; _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _permanentVerifier = permanentVerifier ?? ((_, _) => false);
    }
    public void RotateTemporaryKeys()
    {
        var now = _clock();
        _state.CycleId = Guid.NewGuid().ToString("N");
        _state.CycleStartedAt = now; _state.CycleExpiresAt = now + Lifetime;
        if (_state.TemporarySeed != null) CryptographicOperations.ZeroMemory(_state.TemporarySeed);
        _state.TemporarySeed = RandomNumberGenerator.GetBytes(32);
        foreach (var grant in _state.Grants.Values)
        {
            grant.TemporaryCycleId = ""; grant.FailedAttempts = 0;
            // Signed author grants and their authorization IDs survive temporary rotation.
            if (string.IsNullOrEmpty(grant.PermanentKey)) grant.AuthorizationId = "";
        }
        IsDirty = true; HasRotated = true;
    }
    public void EnsureCurrentCycle()
    {
        var now = _clock();
        if (string.IsNullOrEmpty(_state.CycleId) || _state.TemporarySeed is not { Length: 32 } ||
            _state.CycleExpiresAt - _state.CycleStartedAt != Lifetime || now >= _state.CycleExpiresAt)
            RotateTemporaryKeys();
        // Clock rollback does not rotate keys; temporary access fails closed until the cycle starts again.
    }
    public string Issue(string feature) => GetPasswordSnapshot(feature).Password;
    public ExperimentalPasswordSnapshot GetPasswordSnapshot(string feature)
    {
        ValidateFeature(feature); EnsureCurrentCycle();
        if (_clock() < _state.CycleStartedAt) throw new InvalidOperationException("系统时间早于本轮密钥创建时间，请校准系统时间后重试。");
        var digest = HMACSHA256.HashData(_state.TemporarySeed!, Encoding.UTF8.GetBytes("XCL2 temporary key\0" + feature));
        try
        {
            var length = 10 + (digest[0] & 15);
            var password = new string(Enumerable.Range(1, length).Select(i => Alphabet[digest[i] % Alphabet.Length]).ToArray());
            return new(feature, password, _state.CycleId, _state.CycleStartedAt, _state.CycleExpiresAt);
        }
        finally { CryptographicOperations.ZeroMemory(digest); }
    }
    public bool IsUnlocked(string feature) => GetStatus(feature).IsUnlocked;
    public bool Unlock(string feature, string? input)
    {
        ValidateFeature(feature); EnsureCurrentCycle();
        var value = input?.Trim() ?? "";
        if (value.Length > 0 && _permanentVerifier(feature, value))
        {
            var permanent = GetOrCreate(feature);
            if (permanent.PermanentKey != value || permanent.AuthorizationId.Length == 0)
            {
                permanent.PermanentKey = value; permanent.AuthorizationId = Guid.NewGuid().ToString("N");
                permanent.TemporaryCycleId = ""; permanent.FailedAttempts = 0; IsDirty = true;
            }
            return true;
        }
        if (_clock() < _state.CycleStartedAt || value.Length is < 10 or > 25) return false;
        var expected = Encoding.ASCII.GetBytes(GetPasswordSnapshot(feature).Password);
        var actual = Encoding.ASCII.GetBytes(value.ToUpperInvariant());
        bool match;
        try { match = CryptographicOperations.FixedTimeEquals(expected, actual); }
        finally { CryptographicOperations.ZeroMemory(expected); CryptographicOperations.ZeroMemory(actual); }
        var grant = GetOrCreate(feature);
        if (!match)
        {
            grant.FailedAttempts = Math.Min(1_000_000, grant.FailedAttempts + 1); IsDirty = true;
            return false;
        }
        // Re-entering the right temporary key neither changes an existing grant ID nor extends time.
        if (GetStatus(feature).IsUnlocked) return true;
        grant.TemporaryCycleId = _state.CycleId; grant.AuthorizationId = Guid.NewGuid().ToString("N");
        grant.FailedAttempts = 0; IsDirty = true;
        return true;
    }
    public ExperimentalAccessStatus GetStatus(string feature)
    {
        ValidateFeature(feature); EnsureCurrentCycle();
        _state.Grants.TryGetValue(feature, out var grant);
        var permanent = grant != null && grant.PermanentKey.Length > 0 && _permanentVerifier(feature, grant.PermanentKey);
        var temporary = grant != null && grant.TemporaryCycleId == _state.CycleId &&
            _clock() >= _state.CycleStartedAt && _clock() < _state.CycleExpiresAt;
        return new(feature, _state.CycleId, _state.CycleStartedAt, _state.CycleExpiresAt,
            permanent || temporary, permanent, permanent || temporary ? grant!.AuthorizationId : "");
    }
    public ExperimentalKeyCycleStatus GetGlobalStatus()
    {
        EnsureCurrentCycle();
        var temporary = 0; var permanent = 0;
        foreach (var feature in _state.Grants.Keys.Where(IsKnownFeature))
        {
            var status = GetStatus(feature);
            if (status.IsPermanent) permanent++;
            else if (status.IsUnlocked) temporary++;
        }
        return new(_state.CycleId, _state.CycleStartedAt, _state.CycleExpiresAt, temporary, permanent);
    }
    public string AuthorizationId(string feature) => GetStatus(feature).AuthorizationId;
    public void Lock(string feature)
    {
        ValidateFeature(feature);
        if (_state.Grants.Remove(feature)) IsDirty = true;
        // Locking access does not replace the current cycle's password.
    }
    public void LockAll()
    {
        if (_state.Grants.Count == 0) return;
        _state.Grants.Clear(); IsDirty = true;
    }
    public DateTimeOffset? ExpiresAt(string feature)
    { var status = GetStatus(feature); return status.IsPermanent ? null : status.ExpiresAt; }
    private ExperimentalAccessGrant GetOrCreate(string feature)
    {
        if (!_state.Grants.TryGetValue(feature, out var grant)) _state.Grants[feature] = grant = new();
        return grant;
    }
    private static bool IsKnownFeature(string feature) => ExperimentalFeatureCatalog.All.Any(x => x.Id == feature);
    private static void ValidateFeature(string feature)
    { if (!IsKnownFeature(feature)) throw new ArgumentException("Unknown experimental feature.", nameof(feature)); }
}

/// <summary>Author signs XCL2P.base64url(JSON).base64url(RSA-PSS-SHA256); only public key ships.</summary>
public static class ExperimentalPermanentKey
{
    public static bool Verify(string key, string deviceId, string feature, string publicKeyPem)
    {
        try
        {
            if (key.Length > 8192 || publicKeyPem.Length == 0) return false;
            var parts = key.Split('.'); if (parts.Length != 3 || parts[0] != "XCL2P") return false;
            byte[] Decode(string input) => Convert.FromBase64String(input.Replace('-', '+').Replace('_', '/').PadRight((input.Length + 3) / 4 * 4, '='));
            var payload = Decode(parts[1]); var signature = Decode(parts[2]);
            using var rsa = RSA.Create(); rsa.ImportFromPem(publicKeyPem);
            if (rsa.KeySize < 2048 || !rsa.VerifyData(payload, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss)) return false;
            using var json = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 4 }); var data = json.RootElement;
            return data.GetProperty("version").GetInt32() == 1 && data.GetProperty("device").GetString() == deviceId &&
                data.GetProperty("permanent").GetBoolean() && (data.GetProperty("feature").GetString() is "*" || data.GetProperty("feature").GetString() == feature);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or CryptographicException or JsonException or InvalidOperationException or KeyNotFoundException) { return false; }
    }
}

/// <summary>Clones process-only seed explicitly; publishes state only after persistence succeeds.</summary>
public static class ExperimentalAccessTransaction
{
    public static ExperimentalAccessState Clone(ExperimentalAccessState current)
    {
        var staged = JsonSerializer.Deserialize<ExperimentalAccessState>(JsonSerializer.Serialize(current))
            ?? throw new InvalidOperationException("Cannot clone experimental access state.");
        staged.TemporarySeed = current.TemporarySeed?.ToArray();
        return staged;
    }
    public static (ExperimentalAccessState State, T Result) Commit<T>(ExperimentalAccessState current,
        Func<ExperimentalAccessState, T> change, Action<ExperimentalAccessState> persist)
    {
        var staged = Clone(current);
        try
        {
            var result = change(staged);
            persist(staged);
            return (staged, result);
        }
        catch
        {
            if (staged.TemporarySeed != null) CryptographicOperations.ZeroMemory(staged.TemporarySeed);
            throw;
        }
    }
}
