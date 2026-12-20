using XCL2.App.Services;
using System.Windows;
using System.Windows.Controls;

namespace XCL2.App.Views;

/// <summary>「更多」磁贴页：简洁模式开启后，从侧边栏收起的那九个导航按钮（联机大厅、
/// Mod 管理、服务器管理、百宝箱、基岩版启动、鸣谢与帮助、日志、AI 助手、实验性功能）
/// 在这里重新以磁贴形式摆出来，避免用户找不到入口。每个磁贴点击直接转发到 MainWindow
/// 已有的 NavigateToXxx() / OpenExperimentalFeatures()，不重复实现导航逻辑，
/// 参考 HomePage.xaml.cs 里 TileLaunch_Click 等现有写法。</summary>
public partial class MorePage : UserControl
{
    private readonly MainWindow _owner;

    public MorePage(MainWindow owner)
    {
        _owner = owner;
        InitializeComponent();
        TileGrid.Margin = new Thickness(-6);
        foreach (var child in TileGrid.Children.OfType<Button>()) child.Margin = new Thickness(6);
        SizeChanged += (_,_) => TileGrid.Columns = ActualWidth < 440 ? 1 : ActualWidth < 760 ? 2 : 3;
        Loaded += (_,_) => ApplyTileVisibility();
    }

    private void MultiplayerTile_Click(object sender, RoutedEventArgs e) => _owner.NavigateToMultiplayer();

    private void ModManagerTile_Click(object sender, RoutedEventArgs e) => _owner.NavigateToModManager();

    private void ServerManagerTile_Click(object sender, RoutedEventArgs e) => _owner.NavigateToServerManager();

    private void ToolboxTile_Click(object sender, RoutedEventArgs e) => _owner.NavigateToToolbox();

    private void BedrockTile_Click(object sender, RoutedEventArgs e) => _owner.NavigateToBedrock();

    private void AboutHelpTile_Click(object sender, RoutedEventArgs e) => _owner.NavigateToAboutHelp();

    private void LogsTile_Click(object sender, RoutedEventArgs e) => _owner.NavigateToLogs();

    private void AiAssistantTile_Click(object sender, RoutedEventArgs e) => _owner.NavigateToAiAssistant();

    private void ExperimentalTile_Click(object sender, RoutedEventArgs e) => _owner.OpenExperimentalFeatures();

    internal void ApplyTileVisibility()
    {
        var config = _owner.ConfigService.Config;
        MultiplayerTile.Visibility = FeatureVisibilityService.IsVisible(config, FeatureVisibilityService.NavMultiplayer) ? Visibility.Visible : Visibility.Collapsed;
        ModManagerTile.Visibility = FeatureVisibilityService.IsVisible(config, FeatureVisibilityService.NavModManager) ? Visibility.Visible : Visibility.Collapsed;
        ServerManagerTile.Visibility = FeatureVisibilityService.IsVisible(config, FeatureVisibilityService.NavServerManager) ? Visibility.Visible : Visibility.Collapsed;
        ToolboxTile.Visibility = FeatureVisibilityService.IsVisible(config, FeatureVisibilityService.NavToolbox) ? Visibility.Visible : Visibility.Collapsed;
        BedrockTile.Visibility = FeatureVisibilityService.IsVisible(config, FeatureVisibilityService.NavBedrock) ? Visibility.Visible : Visibility.Collapsed;
        AboutHelpTile.Visibility = FeatureVisibilityService.IsVisible(config, FeatureVisibilityService.NavAboutHelp) ? Visibility.Visible : Visibility.Collapsed;
        LogsTile.Visibility = FeatureVisibilityService.IsVisible(config, FeatureVisibilityService.NavLogs) ? Visibility.Visible : Visibility.Collapsed;
        AiAssistantTile.Visibility = FeatureVisibilityService.IsVisible(config, FeatureVisibilityService.NavAiAssistant) ? Visibility.Visible : Visibility.Collapsed;
        ExperimentalTile.Visibility = FeatureVisibilityService.IsVisible(config, FeatureVisibilityService.NavExperimental) ? Visibility.Visible : Visibility.Collapsed;
    }
}
