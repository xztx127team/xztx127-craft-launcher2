using System.Collections.Immutable;

namespace XCL2.App.Services.Plugins;

/// <summary>API 2.1：受授权控制的启动器操作，不暴露窗口、配置或凭据对象。</summary>
public sealed partial class PluginControlService
{
    private readonly PluginContext _context;
    internal PluginControlService(PluginContext context) => _context = context;

    private async Task<T> InvokeAsync<T>(string permission, Func<PluginHostBridge, T> action, CancellationToken ct, string remoteMethod, object? remoteArguments = null)
    {
        _context.EnsureActive();
        if (_context.Remote is { } remote)
            return await remote.RequestAsync<T>(remoteMethod, remoteArguments, ct).ConfigureAwait(false);
        using var scope = new PluginOperationScope(_context, ct, permission);
        var host = _context.Host;
        return await host.OnUiAsync(() =>
        {
            // 调用排队时可能撤销授权；在真正改动之前再次检查。
            scope.Check();
            return action(host);
        }, scope.Token).ConfigureAwait(false);
    }

    public Task<ImmutableArray<PluginPageInfo>> GetPagesAsync(CancellationToken ct = default) =>
        InvokeAsync(PluginPermissionNames.UiNavigation, host => host.Owner.GetPluginNavigablePages(), ct, "launcher.pages");
    /// <summary>通过宿主正常页面导航，保留设置页的保存/放弃确认。</summary>
    public Task<bool> NavigateAsync(string pageId, CancellationToken ct = default) =>
        InvokeAsync(PluginPermissionNames.UiNavigation, host => host.Owner.NavigateFromPlugin(pageId), ct, "launcher.navigate", new { pageId });
    public Task<PluginControlSnapshot> GetSnapshotAsync(CancellationToken ct = default) =>
        InvokeAsync(PluginPermissionNames.LauncherControl, host => host.CopyControlSnapshot(), ct, "launcher.snapshot");
    public Task<PluginWindowSnapshot> GetWindowAsync(CancellationToken ct = default) =>
        InvokeAsync(PluginPermissionNames.UiWindow, host => host.Owner.CopyPluginWindowSnapshot(), ct, "window.snapshot");
    public Task<PluginWindowSnapshot> UpdateWindowAsync(PluginWindowPatch patch, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(patch);
        return InvokeAsync(PluginPermissionNames.UiWindow, host => host.Owner.UpdateWindowFromPlugin(patch), ct, "window.update", new { patch });
    }
    public Task<PluginWindowSnapshot> SetWindowStateAsync(PluginWindowAction action, CancellationToken ct = default) =>
        InvokeAsync(PluginPermissionNames.UiWindow, host => host.Owner.SetWindowStateFromPlugin(action), ct, "window.setState", new { action });
    public Task<PluginAppearanceSnapshot> GetAppearanceAsync(CancellationToken ct = default) =>
        InvokeAsync(PluginPermissionNames.SettingsRead, host => host.CopyAppearance(), ct, "appearance.snapshot");
    public Task<PluginAppearanceSnapshot> UpdateSettingsAsync(PluginSettingsPatch patch, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(patch);
        return InvokeAsync(PluginPermissionNames.SettingsWrite, host => host.UpdateSettings(patch), ct, "settings.update", new { patch });
    }
    public Task<bool> SelectAccountAsync(string accountId, CancellationToken ct = default) =>
        InvokeAsync(PluginPermissionNames.LauncherControl, host => host.SelectAccount(accountId), ct, "launcher.selectAccount", new { accountId });
    public async Task<bool> SelectInstanceAsync(string instanceId, CancellationToken ct = default)
    {
        _context.EnsureActive();
        if (_context.Remote is { } remote)
            return await remote.RequestAsync<bool>("launcher.selectInstance", new { instanceId }, ct).ConfigureAwait(false);
        _context.Permissions.Demand(PluginPermissionNames.LauncherControl);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _context.Stopping);
        await _context.Host.GetInstancesAsync(new(true), linked.Token).ConfigureAwait(false);
        return await InvokeAsync(PluginPermissionNames.LauncherControl, host => host.SelectInstance(instanceId), linked.Token, "launcher.selectInstance", new { instanceId }).ConfigureAwait(false);
    }
    public Task<bool> CancelLaunchAsync(CancellationToken ct = default) =>
        InvokeAsync(PluginPermissionNames.LauncherControl, host => host.Owner.CancelLaunchFromPlugin(), ct, "launcher.cancelLaunch");
}
