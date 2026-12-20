using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class ServerManagerPage
{
    private CancellationTokenSource? _mcCatalogCancellation;
    private CancellationTokenSource? _buildCatalogCancellation;
    private ServerCoreType? _loadedCatalogCore;
    private ServerCoreType? _loadedBuildCore;
    private string? _loadedBuildMcVersion;

    private bool IsCoreCatalogActive => _initialized && IsLoaded && IsVisible && CorePanel.IsVisible;

    private static bool RequiresCoreBuild(ServerCoreType coreType)
        => coreType is not (ServerCoreType.Vanilla or ServerCoreType.Spigot or ServerCoreType.NeoForge);

    private void ResumeCoreCatalog()
    {
        if (!IsCoreCatalogActive) return;
        if (_mcCatalogCancellation != null) return;
        if (_loadedCatalogCore != _selectedCoreType)
        {
            _ = LoadMcVersionsAsync();
            return;
        }
        if (RequiresCoreBuild(_selectedCoreType) && McVersionCombo.SelectedItem is string mcVersion &&
            _buildCatalogCancellation == null &&
            (_loadedBuildCore != _selectedCoreType || _loadedBuildMcVersion != mcVersion))
            _ = LoadCoreBuildsAsync(mcVersion);
        UpdateCoreDownloadAvailability();
    }

    private void CancelCoreBuildRequest()
    {
        ++_buildVersionRequest;
        var cancellation = _buildCatalogCancellation;
        _buildCatalogCancellation = null;
        // Providers can register expensive cancellation callbacks. The common helper
        // runs those asynchronously; the request's finally owns source disposal.
        BackgroundCatalogRequest.Cancel(cancellation);
    }

    private void CancelCoreCatalogRequests()
    {
        ++_mcVersionRequest;
        var cancellation = _mcCatalogCancellation;
        _mcCatalogCancellation = null;
        BackgroundCatalogRequest.Cancel(cancellation);
        CancelCoreBuildRequest();
        UpdateCoreDownloadAvailability();
    }

    private void ClearCoreBuildCatalog()
    {
        _loadedBuildCore = null;
        _loadedBuildMcVersion = null;
        _buildVersions = new();
        BuildVersionCombo.ItemsSource = _buildVersions;
    }

    private void ClearCoreCatalog()
    {
        _loadedCatalogCore = null;
        _mcVersions = new();
        McVersionCombo.ItemsSource = _mcVersions;
        ClearCoreBuildCatalog();
        UpdateCoreDownloadAvailability();
    }

    private bool IsCoreDownloadReady()
    {
        if (!IsCoreCatalogActive || _mcCatalogCancellation != null || _buildCatalogCancellation != null ||
            _loadedCatalogCore != _selectedCoreType ||
            McVersionCombo.SelectedItem is not string mcVersion || string.IsNullOrWhiteSpace(mcVersion) ||
            !_mcVersions.Contains(mcVersion, StringComparer.Ordinal)) return false;
        return !RequiresCoreBuild(_selectedCoreType) ||
            _loadedBuildCore == _selectedCoreType && _loadedBuildMcVersion == mcVersion &&
            BuildVersionCombo.SelectedItem is ServerCoreBuild build &&
            !string.IsNullOrWhiteSpace(build.DisplayVersion) && _buildVersions.Contains(build);
    }

    private void UpdateCoreDownloadAvailability()
    {
        if (!_initialized) return;
        McVersionCombo.IsEnabled = IsCoreCatalogActive && _mcCatalogCancellation == null;
        BuildVersionCombo.IsEnabled = IsCoreCatalogActive && _mcCatalogCancellation == null &&
            _buildCatalogCancellation == null && _buildVersions.Count > 0;
        DownloadCoreBtn.IsEnabled = IsCoreDownloadReady();
    }

    private async Task LoadMcVersionsAsync()
    {
        if (!IsCoreCatalogActive || _mcCatalogCancellation != null) return;
        CancelCoreBuildRequest();
        ClearCoreCatalog();
        var request = ++_mcVersionRequest;
        var coreType = _selectedCoreType;
        var cancellation = new CancellationTokenSource();
        _mcCatalogCancellation = cancellation;
        UpdateCoreDownloadAvailability();
        bool IsCurrent() => IsCoreCatalogActive && !cancellation.IsCancellationRequested &&
            request == _mcVersionRequest && coreType == _selectedCoreType &&
            ReferenceEquals(_mcCatalogCancellation, cancellation);
        try
        {
            var versions = await BackgroundCatalogRequest.RunAsync(async token =>
            {
                // Construct the HTTP/proxy client and parse catalogs on the worker,
                // including synchronous prefixes of otherwise asynchronous services.
                var service = _coreService.Value;
                var values = coreType switch
                {
                    ServerCoreType.Vanilla or ServerCoreType.Spigot => await service.GetVanillaVersionsAsync(false, token),
                    ServerCoreType.Paper => await service.GetPaperVersionsAsync(token),
                    ServerCoreType.Fabric => await service.GetFabricMcVersionsAsync(token),
                    ServerCoreType.Forge => await service.GetForgeVersionsAsync(token),
                    ServerCoreType.NeoForge => await service.GetNeoForgeVersionsAsync(token),
                    ServerCoreType.Purpur => await service.GetPurpurVersionsAsync(token),
                    ServerCoreType.Folia => await service.GetFoliaVersionsAsync(token),
                    ServerCoreType.Velocity => await service.GetVelocityVersionsAsync(token),
                    ServerCoreType.Waterfall => await service.GetWaterfallVersionsAsync(token),
                    _ => new List<string>()
                };
                token.ThrowIfCancellationRequested();
                return values.Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal).ToList();
            }, TimeSpan.FromSeconds(45), cancellation.Token);
            if (!IsCurrent()) return;
            _loadedCatalogCore = coreType;
            _mcVersions = versions;
            McVersionCombo.ItemsSource = _mcVersions;
            if (versions.Count > 0) McVersionCombo.SelectedIndex = 0;
        }
        catch (OperationCanceledException) when (!IsCurrent()) { }
        catch (Exception ex)
        {
            if (!IsCurrent()) return;
            ErrorPresenter.ShowFriendlyError(
                Loc.T("Str_Cs_Couldn_T_Fetch_The_Version_List_This_Is_", "获取版本列表失败，可能是网络连接问题或下载源暂时不可用，请检查网络后重试。"),
                Loc.F("Str_Legacy_31bc3bf2c0773f8d", "[获取版本列表失败] {0}", ex),
                Loc.T("Str_Cs_Couldn_T_Fetch_Versions", "获取版本列表失败"));
        }
        finally
        {
            if (ReferenceEquals(_mcCatalogCancellation, cancellation))
            {
                _mcCatalogCancellation = null;
                UpdateCoreDownloadAvailability();
            }
            cancellation.Dispose();
        }
    }

    private void McVersionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized) return;
        CancelCoreBuildRequest();
        ClearCoreBuildCatalog();
        if (IsCoreCatalogActive && _loadedCatalogCore == _selectedCoreType &&
            RequiresCoreBuild(_selectedCoreType) && McVersionCombo.SelectedItem is string mcVersion)
            _ = LoadCoreBuildsAsync(mcVersion);
        UpdateCoreDownloadAvailability();
    }

    private async Task LoadCoreBuildsAsync(string mcVersion)
    {
        if (!IsCoreCatalogActive || !RequiresCoreBuild(_selectedCoreType) ||
            _buildCatalogCancellation != null || _loadedCatalogCore != _selectedCoreType ||
            !_mcVersions.Contains(mcVersion, StringComparer.Ordinal)) return;
        ClearCoreBuildCatalog();
        var request = ++_buildVersionRequest;
        var coreType = _selectedCoreType;
        var cancellation = new CancellationTokenSource();
        _buildCatalogCancellation = cancellation;
        UpdateCoreDownloadAvailability();
        bool IsCurrent() => IsCoreCatalogActive && !cancellation.IsCancellationRequested &&
            request == _buildVersionRequest && coreType == _selectedCoreType &&
            string.Equals(McVersionCombo.SelectedItem as string, mcVersion, StringComparison.Ordinal) &&
            ReferenceEquals(_buildCatalogCancellation, cancellation);
        try
        {
            var builds = await BackgroundCatalogRequest.RunAsync(async token =>
            {
                var service = _coreService.Value;
                var values = coreType switch
                {
                    ServerCoreType.Paper => await service.GetPaperBuildsAsync(mcVersion, token),
                    ServerCoreType.Fabric => await service.GetFabricLoaderVersionsAsync(token),
                    ServerCoreType.Forge => await service.GetForgeInstallerVersionsAsync(mcVersion, token),
                    ServerCoreType.Purpur => await service.GetPurpurBuildsAsync(mcVersion, token),
                    ServerCoreType.Folia => await service.GetFoliaBuildsAsync(mcVersion, token),
                    ServerCoreType.Velocity => await service.GetVelocityBuildsAsync(mcVersion, token),
                    ServerCoreType.Waterfall => await service.GetWaterfallBuildsAsync(mcVersion, token),
                    _ => new List<ServerCoreBuild>()
                };
                token.ThrowIfCancellationRequested();
                return values.Where(build => build != null && !string.IsNullOrWhiteSpace(build.DisplayVersion))
                    .DistinctBy(build => build.DisplayVersion, StringComparer.Ordinal).ToList();
            }, TimeSpan.FromSeconds(45), cancellation.Token);
            if (!IsCurrent()) return;
            _loadedBuildCore = coreType;
            _loadedBuildMcVersion = mcVersion;
            _buildVersions = builds;
            BuildVersionCombo.ItemsSource = builds;
            BuildVersionCombo.SelectedItem = builds.FirstOrDefault(build => build.IsRecommended) ?? builds.FirstOrDefault();
        }
        catch (OperationCanceledException) when (!IsCurrent()) { }
        catch (Exception ex)
        {
            if (!IsCurrent()) return;
            ErrorPresenter.ShowFriendlyError(
                Loc.T("Str_Cs_Couldn_T_Fetch_The_Build_List_This_Is_Us", "获取构建版本列表失败，可能是网络连接问题或下载源暂时不可用，请检查网络后重试。"),
                Loc.F("Str_Legacy_4ddf6bfa23548f0d", "[获取构建版本列表失败] {0}", ex),
                Loc.T("Str_Cs_Couldn_T_Fetch_Builds", "获取构建版本列表失败"));
        }
        finally
        {
            if (ReferenceEquals(_buildCatalogCancellation, cancellation))
            {
                _buildCatalogCancellation = null;
                UpdateCoreDownloadAvailability();
            }
            cancellation.Dispose();
        }
    }
}
