using System.IO;
using System.Text.Json;

namespace XCL2.App.Services;

public static class TokenGateService
{
    private static readonly Lazy<ExperimentalAccessCoordinator> Coordinator = new(CreateCoordinator);
    private static Timer? _cycleTimer;
    private static long _lastTimerErrorAt = -60_000;
    private static string StatePath => Path.Combine(App.DataDir, "experimental-access.json");
    public static event Action? Changed;

    private static ExperimentalAccessCoordinator Manager
    {
        get
        {
            if (_cycleTimer == null)
            {
                var candidate = new Timer(_ => RefreshExpiredCycle(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
                if (Interlocked.CompareExchange(ref _cycleTimer, candidate, null) != null) candidate.Dispose();
            }
            return Coordinator.Value;
        }
    }
    private static ExperimentalAccessCoordinator CreateCoordinator()
    {
        var state = Read();
        var coordinator = new ExperimentalAccessCoordinator(state, Save, verifyPermanent: (feature, key) =>
        {
            try
            {
                using var stream = typeof(TokenGateService).Assembly.GetManifestResourceStream("XCL2.App.ExperimentalAuthorPublicKey");
                if (stream != null)
                {
                    using var reader = new StreamReader(stream);
                    if (ExperimentalPermanentKey.Verify(key, state.DeviceId, feature, reader.ReadToEnd())) return true;
                }
                // Keep verifying previously issued keys when the old public key is already installed.
                var path = Path.Combine(AppContext.BaseDirectory, "experimental-author-public.pem");
                if (File.Exists(path) && ExperimentalPermanentKey.Verify(key, state.DeviceId, feature, File.ReadAllText(path))) return true;
                using var legacy = typeof(TokenGateService).Assembly.GetManifestResourceStream("XCL2.App.LegacyExperimentalAuthorPublicKey");
                if (legacy == null) return false;
                using var legacyReader = new StreamReader(legacy);
                return ExperimentalPermanentKey.Verify(key, state.DeviceId, feature, legacyReader.ReadToEnd());
            }
            catch { return false; }
        });
        coordinator.Changed += () =>
        {
            if (Changed is { } changed)
                foreach (Action listener in changed.GetInvocationList())
                    try { listener(); } catch { }
        };
        return coordinator;
    }
    // Call only after the single-instance guard accepts this process as the primary launcher.
    public static void InitializeSession() => Manager.InitializeSession();
    public static void Shutdown() => Interlocked.Exchange(ref _cycleTimer, null)?.Dispose();
    public static string DeviceId => Manager.DeviceId;
    public static ExperimentalKeyCycleStatus GetGlobalStatus() => Manager.GetGlobalStatus();
    public static ExperimentalKeyCycleStatus RotateTemporaryKeys() => Manager.RotateTemporaryKeys();
    public static ExperimentalAccessStatus GetStatus(string featureId)
    {
        try
        {
            var status = Manager.GetStatus(featureId);
            return App.StartupArgs.DebugMode ? status with { IsUnlocked = true, AuthorizationId = "debug", IsDebug = true } : status;
        }
        catch
        {
            if (App.StartupArgs.DebugMode)
                return new(featureId, "debug", DateTimeOffset.MinValue, DateTimeOffset.MaxValue, true, false, "debug", true);
            // Failure to persist a temporary rotation cannot revoke an already verified author grant.
            var permanent = Manager.GetVerifiedPermanentStatus(featureId);
            if (permanent != null) return permanent;
            throw;
        }
    }
    public static ExperimentalPasswordSnapshot GetPasswordSnapshot(string featureId) => Manager.GetPasswordSnapshot(featureId);
    public static string Issue(string featureId) => GetPasswordSnapshot(featureId).Password;
    public static bool IsUnlocked(string featureId)
    {
        if (App.StartupArgs.DebugMode) return true;
        try { return GetStatus(featureId).IsUnlocked; }
        catch { return false; } // A failed startup/expiry write cannot resurrect old temporary grants.
    }
    public static string AuthorizationId(string featureId)
    {
        if (App.StartupArgs.DebugMode) return "debug";
        try { return GetStatus(featureId).AuthorizationId; }
        catch { return ""; }
    }
    public static bool Consume(string featureId, string? input) => App.StartupArgs.DebugMode || Manager.Consume(featureId, input);
    public static void Revoke(string featureId) => Manager.Revoke(featureId);
    public static void LockAll() => Manager.LockAll();
    public static DateTimeOffset? ExpiresAt(string featureId)
    { var status = GetStatus(featureId); return status.IsPermanent || status.IsDebug ? null : status.ExpiresAt; }
    public static bool ValidateMultiLoaderToken(string? input) => Consume("multi-loader", input);
    private static void RefreshExpiredCycle()
    {
        if (!Coordinator.IsValueCreated) return;
        try { Coordinator.Value.RefreshIfExpired(); }
        catch (Exception ex)
        {
            var now = Environment.TickCount64;
            var last = Interlocked.Read(ref _lastTimerErrorAt);
            if (now - last >= 60_000 && Interlocked.CompareExchange(ref _lastTimerErrorAt, now, last) == last)
                LauncherLogService.AppendLine("[实验功能] 无法刷新已过期的临时密钥；临时授权保持锁定：" + ex.Message);
        }
    }
    private static ExperimentalAccessState Read()
    {
        try
        {
            if (File.Exists(StatePath) && new FileInfo(StatePath).Length < 128 * 1024)
            {
                var state = JsonSerializer.Deserialize<ExperimentalAccessState>(File.ReadAllText(StatePath));
                if (state != null && Guid.TryParseExact(state.DeviceId, "N", out _) && state.CycleId != null && state.Grants != null &&
                    state.Grants.Values.All(x => x != null && x.TemporaryCycleId != null && x.PermanentKey != null && x.AuthorizationId != null)) return state;
            }
        }
        catch (Exception ex) { LauncherLogService.AppendLine("[实验功能] 授权记录不可读，已回到锁定状态：" + ex.Message); }
        return new();
    }
    private static void Save(ExperimentalAccessState state)
    {
        Directory.CreateDirectory(App.DataDir);
        var temporary = StatePath + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(state));
            File.Move(temporary, StatePath, true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        }
    }
}
