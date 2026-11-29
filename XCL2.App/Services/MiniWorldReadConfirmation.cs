namespace XCL2.App.Services;

/// <summary>A new grant cannot erase an unfinished reading confirmation in an already-open panel.</summary>
public sealed class MiniWorldReadConfirmation
{
    private string _confirmedGrant;
    public bool Required { get; private set; }
    public MiniWorldReadConfirmation(string initialConfirmedGrant)
    { _confirmedGrant = initialConfirmedGrant; Required = string.IsNullOrWhiteSpace(initialConfirmedGrant); }
    public bool Observe(bool unlocked, string currentGrant)
    {
        if (!unlocked || currentGrant != _confirmedGrant) Required = true;
        return Required;
    }
    public void Confirm(string currentGrant) { _confirmedGrant = currentGrant; Required = false; }
    public bool TryConfirm(string startedGrant, bool unlocked, string currentGrant)
    {
        if (!unlocked || string.IsNullOrWhiteSpace(startedGrant) || startedGrant != currentGrant)
        { Required = true; return false; }
        Confirm(currentGrant); return true;
    }
}
