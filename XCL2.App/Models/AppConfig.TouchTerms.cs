namespace XCL2.App.Models;

public partial class AppConfig
{
    internal const int TouchTermsVersion = 1;
    public int AcceptedTouchTermsVersion { get; set; }
    public string AcceptedTouchTermsUser { get; set; } = "";
    internal bool HasAcceptedTouchTerms(string? user) =>
        !string.IsNullOrEmpty(user) && AcceptedTouchTermsVersion == TouchTermsVersion && AcceptedTouchTermsUser == user;

    internal void SaveTouchTermsAcceptance(string user, Action save)
    {
        var previousVersion = AcceptedTouchTermsVersion;
        var previousUser = AcceptedTouchTermsUser;
        AcceptedTouchTermsVersion = TouchTermsVersion;
        AcceptedTouchTermsUser = user;
        try { save(); }
        catch
        {
            AcceptedTouchTermsVersion = previousVersion;
            AcceptedTouchTermsUser = previousUser;
            throw;
        }
    }
}
