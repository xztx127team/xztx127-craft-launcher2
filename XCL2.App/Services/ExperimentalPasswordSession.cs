namespace XCL2.App.Services;

/// <summary>Compatibility wrapper for callers that only need a process-local temporary key session.</summary>
public sealed class ExperimentalPasswordSession
{
    private readonly ExperimentalAccessCoordinator _coordinator;
    public ExperimentalPasswordSession(Func<DateTimeOffset>? clock = null)
        => _coordinator = new(new ExperimentalAccessState(), _ => { }, clock);
    public string Issue(string featureId) => _coordinator.GetPasswordSnapshot(featureId).Password;
    public bool Consume(string featureId, string? input) => _coordinator.Consume(featureId, input);
    public void Revoke(string featureId) => _coordinator.Revoke(featureId);
    public void RotateTemporaryKeys() => _coordinator.RotateTemporaryKeys();
}
