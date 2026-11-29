using System;
using System.Diagnostics;
using System.Windows;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class UpdateChangelogPopup : OverlayDialogControl
{
    private const string GitHubReleasesUrl = "https://github.com/xztx127team/xztx127-craft-launcher2/releases";
    private const string WebsiteChangelogUrl = "https://xcl.xztx127.dpdns.org/old/changelog";

    private readonly MainWindow _owner;

    public UpdateChangelogPopup(MainWindow owner)
    {
        InitializeComponent();
        _owner = owner;
        SubtitleText.Text = XCL2.App.Services.Loc.F("Str_Legacy_3ee1d0bc075176ed", "XCL 已更新到最新版本，以下是版本 {0} 的更新内容：", (GitHubReleaseNotesService.CurrentVersionString()));
        Loaded += async (_, _) => await LoadNotesAsync();
    }

    private async System.Threading.Tasks.Task LoadNotesAsync()
    {
        try
        {
            var entry = await GitHubReleaseNotesService.FetchCurrentVersionNotesAsync();
            NotesText.Text = entry == null
                ? XCL2.App.Services.Loc.T("Str_Legacy_2251af1f085e1f58", "GitHub 上暂未找到与当前程序版本一致的 Release 说明，可以稍后在「XCL 更新日志」里手动查看。")
                : entry.Body;
        }
        catch (Exception ex)
        {
            NotesText.Text = XCL2.App.Services.Loc.F("Str_Legacy_6cfbccc4dbb4424f", "获取更新日志失败（可能是网络问题或 GitHub API 限流）：{0}\n可以稍后在「XCL 更新日志」面板里重试。", (ex.Message));
        }
    }

    private void OpenGitHub_Click(object sender, RoutedEventArgs e) => OpenUrl(GitHubReleasesUrl);

    private void OpenWebsite_Click(object sender, RoutedEventArgs e) => OpenUrl(WebsiteChangelogUrl);

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_1036fa382216c6ee", "没能调起系统浏览器，你可以手动复制该地址打开：\n{0}", (url)), XCL2.App.Services.Loc.T("Str_Legacy_245d6a7af55e2a6d", "更新日志"));
        }
    }

    private void Ack_Click(object sender, RoutedEventArgs e) => Close();

    private void DontShowAgain_Click(object sender, RoutedEventArgs e)
    {
        // 只关掉"自动弹出"这一个开关，「XCL 更新日志」入口本身仍然随时可以手动打开查看。
        _owner.ConfigService.Config.ShowUpdateChangelogPopup = false;
        _owner.ConfigService.Save();
        Close();
    }
}
