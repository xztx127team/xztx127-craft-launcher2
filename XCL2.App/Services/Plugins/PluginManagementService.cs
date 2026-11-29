using System.Collections.Immutable;

namespace XCL2.App.Services.Plugins;

/// <summary>API 2.2：实例、模组、运行时与下载管理。不会授予任意文件或进程访问。</summary>
public sealed class PluginManagementService
{
    private readonly PluginContext _context;
    internal PluginManagementService(PluginContext context) => _context = context;
    private async Task<T> UiAsync<T>(string permission, Func<PluginHostBridge, T> operation, CancellationToken ct)
    {
        using var scope = new PluginOperationScope(_context, ct, permission);
        return await _context.Host.OnUiAsync(() => { scope.Check(); return operation(_context.Host); }, scope.Token).ConfigureAwait(false);
    }
    private async Task<T> InstanceAsync<T>(string instanceId, string permission,
        Func<PluginHostBridge, PluginHostBridge.IndexedInstance, T> operation, CancellationToken ct)
    {
        using var scope = new PluginOperationScope(_context, ct, permission);
        var host = _context.Host;
        await host.GetInstancesAsync(new(true), scope.Token).ConfigureAwait(false);
        return await host.OnUiAsync(() => { scope.Check(); return operation(host, host.RequireManagedInstance(instanceId)); }, scope.Token).ConfigureAwait(false);
    }
    public Task<ImmutableArray<PluginGameFolder>> GetFoldersAsync(CancellationToken ct = default) =>
        _context.Remote is { } remote ? remote.RequestAsync<ImmutableArray<PluginGameFolder>>("folders.list", null, ct) :
        UiAsync(PluginPermissionNames.InstancesRead, host => host.CopyManagedFolders(), ct);
    public Task<PluginInstanceDirectories> GetInstanceDirectoriesAsync(string instanceId, CancellationToken ct = default) =>
        _context.Remote is { } remote ? remote.RequestAsync<PluginInstanceDirectories>("instances.directories", new { instanceId }, ct) :
        InstanceAsync(instanceId, PluginPermissionNames.InstancesRead, (host, instance) => host.CopyInstanceDirectories(instance), ct);
    public Task<bool> SetInstanceHiddenAsync(string instanceId, bool hidden, CancellationToken ct = default) =>
        _context.Remote is { } remote ? remote.RequestAsync<bool>("instances.setHidden", new { instanceId, hidden }, ct) :
        InstanceAsync(instanceId, PluginPermissionNames.InstancesWrite, (host, instance) => host.SetInstanceHidden(instance, hidden), ct);
    /// <summary>返回改名后的新实例 ID；原 ID 随目录名变化而失效。</summary>
    public Task<string> RenameInstanceAsync(string instanceId, string newName, CancellationToken ct = default) =>
        _context.Remote is { } remote ? remote.RequestAsync<string>("instances.rename", new { instanceId, newName }, ct) :
        InstanceAsync(instanceId, PluginPermissionNames.InstancesWrite, (host, instance) => host.RenameManagedInstance(instance, newName), ct);
    /// <summary>null 恢复全局隔离设置；只改变设置，不搬移已有存档和模组。</summary>
    public Task<bool> SetInstanceIsolationAsync(string instanceId, bool? isolated, CancellationToken ct = default) =>
        _context.Remote is { } remote ? remote.RequestAsync<bool>("instances.setIsolation", new { instanceId, isolated }, ct) :
        InstanceAsync(instanceId, PluginPermissionNames.InstancesWrite, (host, instance) => host.SetInstanceIsolation(instance, isolated), ct);
    public Task<PluginMod> SetModEnabledAsync(string instanceId, string fileName, bool enabled, CancellationToken ct = default) =>
        _context.Remote is { } remote ? remote.RequestAsync<PluginMod>("mods.setEnabled", new { instanceId, fileName, enabled }, ct) :
        InstanceAsync(instanceId, PluginPermissionNames.ModsWrite, (host, instance) => host.SetManagedModEnabled(instance, fileName, enabled), ct);
    public Task<ImmutableArray<PluginJavaRuntime>> GetJavaRuntimesAsync(CancellationToken ct = default) =>
        _context.Remote is { } remote ? remote.RequestAsync<ImmutableArray<PluginJavaRuntime>>("java.list", null, ct) :
        UiAsync(PluginPermissionNames.JavaRead, host => host.CopyManagedJavas(), ct);
    /// <summary>instanceId 为空时设置全局默认；javaId 为空则清除覆盖并恢复自动/全局选择。</summary>
    public async Task<bool> SelectJavaAsync(string? javaId, string? instanceId = null, CancellationToken ct = default)
    {
        if (_context.Remote is { } remote) return await remote.RequestAsync<bool>("java.select", new { javaId, instanceId }, ct).ConfigureAwait(false);
        if (instanceId == null)
            return await UiAsync(PluginPermissionNames.JavaSelect, host => host.SelectManagedJava(javaId, null), ct).ConfigureAwait(false);
        return await InstanceAsync(instanceId, PluginPermissionNames.JavaSelect,
            (host, instance) => host.SelectManagedJava(javaId, instance), ct).ConfigureAwait(false);
    }
    public Task<PluginDownloadDetails> GetDownloadAsync(Guid downloadId, CancellationToken ct = default) =>
        _context.Remote is { } remote ? remote.RequestAsync<PluginDownloadDetails>("downloads.get", new { downloadId }, ct) :
        UiAsync(PluginPermissionNames.DownloadsRead, host => host.CopyDownloadDetails(downloadId), ct);
    public Task<PluginDownloadDetails> PauseDownloadAsync(Guid downloadId, CancellationToken ct = default) =>
        _context.Remote is { } remote ? remote.RequestAsync<PluginDownloadDetails>("downloads.pause", new { downloadId }, ct) :
        UiAsync(PluginPermissionNames.DownloadsControl, host => host.ControlDownload(downloadId, "pause"), ct);
    public Task<PluginDownloadDetails> ResumeDownloadAsync(Guid downloadId, CancellationToken ct = default) =>
        _context.Remote is { } remote ? remote.RequestAsync<PluginDownloadDetails>("downloads.resume", new { downloadId }, ct) :
        UiAsync(PluginPermissionNames.DownloadsControl, host => host.ControlDownload(downloadId, "resume"), ct);
    public Task<bool> CancelDownloadAsync(Guid downloadId, CancellationToken ct = default) =>
        _context.Remote is { } remote ? remote.RequestAsync<bool>("downloads.cancel", new { downloadId }, ct) :
        UiAsync(PluginPermissionNames.DownloadsControl, host => host.CancelManagedDownload(downloadId), ct);
    /// <summary>仅清理已完成、失败和取消的列表记录；不删除已下载文件。</summary>
    public Task<int> ClearFinishedDownloadsAsync(CancellationToken ct = default) =>
        _context.Remote is { } remote ? remote.RequestAsync<int>("downloads.clearFinished", null, ct) :
        UiAsync(PluginPermissionNames.DownloadsControl, host => host.ClearFinishedDownloads(), ct);
    public async Task<PluginDownloadAcceptance> RepairInstanceAsync(string instanceId, CancellationToken ct = default)
    {
        if (_context.Remote is { } remote) return await remote.RequestAsync<PluginDownloadAcceptance>("instances.repair", new { instanceId }, ct).ConfigureAwait(false);
        using var scope = new PluginOperationScope(_context, ct, PluginPermissionNames.InstancesWrite, PluginPermissionNames.ResourcesInstall);
        var host = _context.Host;
        await host.GetInstancesAsync(new(true), scope.Token).ConfigureAwait(false);
        return await host.OnUiAsync(() =>
        {
            scope.Check();
            var instance = host.RequireManagedInstance(instanceId);
            host.EnsureInstanceWritable(instance);
            var folder = new Models.GameFolder { Path = instance.Root, Name = instance.Root };
            var item = DownloadQueueService.Instance.StartNew("补全文件 " + instance.VersionId, async (item, token) =>
            {
                using var running = new PluginOperationScope(_context, token, PluginPermissionNames.InstancesWrite, PluginPermissionNames.ResourcesInstall);
                await host.OnUiAsync(() =>
                {
                    running.Check();
                    host.EnsureInstanceWritable(host.RequireManagedInstance(instanceId), checkDownloads: false);
                    return true;
                }, running.Token);
                var error = await host.Owner.RepairInstanceWithoutLaunchAsync(folder, instance.VersionId, item.CreateProgress(), running.Token);
                running.Check();
                if (error != null) throw new PluginOperationException("RepairFailed", host.Safe(error));
                host.NotifyInstanceCreated(instance.Root, instance.VersionId);
            }, instance.VersionId, instance.Root);
            return new PluginDownloadAcceptance(item.Id, "Queued");
        }, scope.Token).ConfigureAwait(false);
    }
}

