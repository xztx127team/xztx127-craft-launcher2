using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using XCL2.App.Models;
using XCL2.App.Views;

namespace XCL2.App.Services;

internal static class TouchUseTerms
{
    private static readonly Lazy<string?> UserId = new(() =>
    {
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            var sid = user.User?.Value;
            return string.IsNullOrEmpty(sid) ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("XCL2 touch terms|" + sid)));
        }
        catch (Exception ex)
        {
            ErrorPresenter.LogFallback("无法确认当前触屏用户", ex);
            return null;
        }
    });
    private static bool _prompting;

    internal static string? CurrentUserId => UserId.Value;

    internal static bool IsAccepted(AppConfig? config) => config?.HasAcceptedTouchTerms(UserId.Value) == true;

    internal static void DemandForLaunch(bool touchMode)
    {
        if (touchMode && !IsAccepted(ConfigService.Active?.Config))
            throw new InvalidOperationException(Loc.T("Str_TouchTerms_Required", "使用触屏功能前，请先阅读并同意触屏使用条款。"));
    }

    // All interactive callers run on the main dispatcher. A nested launch cannot borrow a pending decision.
    internal static bool Ensure(ConfigService config, CancellationToken cancellation = default)
    {
        if (cancellation.IsCancellationRequested) return false;
        if (IsAccepted(config.Config)) return true;
        if (_prompting) return false;
        _prompting = true;
        try
        {
            var dialog = ExperimentalGateWindow.CreateTouchTerms();
            using var cancel = cancellation.Register(() =>
            {
                if (!dialog.Dispatcher.HasShutdownStarted) dialog.Dispatcher.BeginInvoke(new Action(dialog.Close));
            });
            if (dialog.ShowDialog() != true || !dialog.Confirmed || cancellation.IsCancellationRequested) return false;
            var current = config.Config;
            try
            {
                if (UserId.Value is not string user) throw new InvalidOperationException("Missing Windows user SID");
                current.SaveTouchTermsAcceptance(user, config.Save);
                return true;
            }
            catch (Exception ex)
            {
                ErrorPresenter.LogFallback("保存触屏同意记录失败", ex);
                MessageBoxDialog.ShowWarning(Loc.T("Str_TouchTerms_SaveFailed", "无法保存您的同意记录，触屏功能未启用。"));
                return false;
            }
        }
        finally { _prompting = false; }
    }
}
