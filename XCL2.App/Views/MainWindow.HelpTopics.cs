using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private sealed record HelpTip(FrameworkElement Target, string Key);
    private sealed record HelpTopic(string Title, Type PageType, Action Open, Func<FrameworkElement, HelpTip[]> Tips, Func<bool> IsAvailable);

    private static string HelpText(string key) => Loc.T("Str_LauncherHelp_" + key, key);

    private IEnumerable<HelpTopic> AvailableHelpTopics()
    {
        HelpTopic Page<T>(Button entry, Action open, Func<T, HelpTip[]> tips, string? title = null)
            where T : FrameworkElement => new(title ?? entry.ToolTip?.ToString() ?? entry.Name,
                typeof(T), open, page => tips((T)page),
                () => IsDirectHelpEntryAvailable(entry));

        var cfg = ConfigService.Config;
        yield return Page<HomePage>(NavHomeButton, NavigateToHome, p => [
            new(p.LaunchTile, "Launch"),
            new(p.AccountsTile, "AccountTile")]);
        yield return Page<VersionSelectPage>(NavVersionsButton, NavigateToVersions, p => [
            new(p.ExistingFolderLayout, "FolderLayout"),
            new(p.InstanceFilterBox, "InstanceFilter")]);
        if (cfg.RestrictedMode || cfg.AcceptedAgreementVersion < AgreementsText.AgreementsVersion) yield break;
        if (FeatureVisibilityService.IsVisible(cfg, FeatureVisibilityService.NavDownload))
            yield return Page<DownloadCenterPage>(NavDownloadButton, NavigateToDownloadCenter, p => [
                new(p.CatVersion, "DownloadCategory"),
                new(p.VersionSearchBox, "VersionSearch")]);
        yield return Page<LoginPage>(NavAccountsButton, NavigateToAccounts, p => [
            new(p.OfflineNameBox, "OfflineName"),
            new(p.AccountListBox, "SavedAccounts")]);
        yield return Page<WorldArchivePage>(NavWorldsButton, NavigateToWorlds, p => [
            new(p.GuideToolbar, "WorldFolder"),
            new(p.GuideSearch, "WorldSearch")]);
        yield return Page<MultiplayerPage>(NavMultiplayerButton, NavigateToMultiplayer, p => [
            new(p.StartServiceButton, "MultiplayerService"),
            new(p.JoinCodeBox, "JoinRoom")]);
        yield return Page<ModManagerPage>(NavModManagerButton, NavigateToModManager, p => [
            new(p.VersionCombo, "ModInstance"),
            new(p.ModFilterBox, "ModSearch")]);
        yield return Page<ServerManagerPage>(NavServerManagerButton, NavigateToServerManager, p => [
            new(p.CatCoreDownload, "ServerCore"),
            new(p.CatInstances, "ServerInstances")]);
        if (FeatureVisibilityService.IsVisible(cfg, FeatureVisibilityService.NavToolbox))
            yield return Page<ToolboxPage>(NavToolboxButton, NavigateToToolbox, p => [
                new(p.ToolboxMoreButton, "ToolList")]);
        yield return Page<BedrockPage>(NavBedrockButton, NavigateToBedrock, p => [
            new(p.BedrockClientTab, "BedrockClient"),
            new(p.BedrockServerTab, "BedrockServer")]);
        if (FeatureVisibilityService.IsVisible(cfg, FeatureVisibilityService.NavSettings))
            yield return Page<SettingsPage>(NavSettingsButton, NavigateToSettings, p => [
                new(p.SettingsSearchBox, "SettingsSearch")]);
        yield return Page<LogsPage>(NavLogsButton, NavigateToLogs, p => [
            new(p.ShowLogCheck, "Logs")]);
        if (FeatureVisibilityService.IsVisible(cfg, FeatureVisibilityService.NavAiAssistant))
            yield return Page<AiAssistantPanel>(NavAiAssistantButton, NavigateToAiAssistant, p => [
                new(p.InputArea, "Assistant")]);
        yield return Page<AboutHelpPage>(NavAboutHelpButton, NavigateToAboutHelp, p => [
            new(p.SubNavHelp, "HelpDocs"),
            new(p.SubNavThanks, "Credits")]);
        yield return Page<PluginManagerDialog>(NavPluginsButton, OpenPluginManager, p => [
            new(p.RescanButton, "PluginScan"),
            new(p.OpenGuideButton, "PluginGuide")]);
        yield return Page<ExperimentalFeaturesWindow>(NavExperimentalButton, OpenExperimentalFeatures, p => [
            new(p.MultiLoaderFeatureButton, "Experimental")]);
        if (cfg.SimplifiedModeEnabled)
            yield return Page<MorePage>(NavMoreButton, NavigateToMore, p => [
                new(p.MultiplayerTile, "More")]);
    }

    private bool IsDirectHelpEntryAvailable(Button entry)
    {
        if (entry.Visibility != Visibility.Visible || !entry.IsEnabled) return false;
        if (ReferenceEquals(entry, NavExperimentalButton) && !ConfigService.Config.ExperimentalFeaturesUnlocked) return false;
        if (ReferenceEquals(entry, NavAiAssistantButton) && AiAssistantConfig.AcceptedTermsVersion < AiTermsDialog.CurrentVersion) return false;
        return true;
    }
}
