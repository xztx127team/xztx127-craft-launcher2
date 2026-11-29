using System.Collections.Immutable;
using System.Text.Json;

namespace XCL2.App.Services.Plugins;

public sealed partial class PluginProviderService
{
    private IDisposable RegisterRemoteProvider(PluginRemoteClient remote, string kind,
        PluginProviderDefinition definition, object provider)
    {
        var callbacks = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string name, Func<JsonElement, CancellationToken, ValueTask<object?>> callback)
            => callbacks.Add(name, remote.RegisterCallback(callback));
        static T Read<T>(JsonElement value)
            => value.Deserialize<T>(PluginRemoteClient.Json) is { } parsed ? parsed
                : throw new PluginOperationException("InvalidCallback", "提供者回调参数为空。");
        static string Text(JsonElement value, string key)
            => value.GetProperty(key).GetString() ?? throw new PluginOperationException("InvalidCallback", "提供者回调字段为空：" + key);
        try
        {
            switch (kind)
            {
                case "download" when provider is IPluginDownloadProvider downloads:
                    Add("getManifest", async (_, ct) => await downloads.GetManifestAsync(ct).ConfigureAwait(false));
                    Add("resolveFile", async (payload, ct) => await downloads.ResolveFileAsync(Read<PluginFileRequest>(payload), ct).ConfigureAwait(false));
                    break;
                case "mod" when provider is IPluginModProvider mods:
                    Add("search", async (payload, ct) => await mods.SearchAsync(Read<PluginModQuery>(payload), ct).ConfigureAwait(false));
                    Add("getDetails", async (payload, ct) => await mods.GetDetailsAsync(Text(payload, "projectId"), ct).ConfigureAwait(false));
                    Add("getFiles", async (payload, ct) => await mods.GetFilesAsync(Text(payload, "projectId"),
                        payload.GetProperty("gameVersion").GetString(), payload.GetProperty("loader").GetString(), ct).ConfigureAwait(false));
                    break;
                case "loader" when provider is IPluginLoaderInstaller loader:
                    Add("getBuilds", async (payload, ct) => await loader.GetBuildsAsync(Text(payload, "minecraftVersion"), ct).ConfigureAwait(false));
                    Add("install", async (payload, ct) =>
                    {
                        var workspace = new PluginInstallWorkspace(_context, Text(payload, "workspaceId"), Text(payload, "versionId"), ct);
                        try { await loader.InstallAsync(workspace, Read<PluginLoaderInstallRequest>(payload.GetProperty("request")), ct).ConfigureAwait(false); return true; }
                        finally { workspace.Close(); }
                    });
                    break;
                case "login" when provider is IPluginLoginProvider login:
                    Add("login", async (payload, ct) =>
                    {
                        var broker = new PluginLoginBroker(_context, Text(payload, "brokerId"), ct);
                        try { return await login.LoginAsync(broker, ct).ConfigureAwait(false); }
                        finally { broker.Close(); }
                    });
                    break;
                default:
                    throw new ArgumentException("提供者类型与接口不匹配。", nameof(provider));
            }
            return _context.Track(remote.RegisterRemote("providers.register", new { kind, definition, callbacks }, callbacks.Values.ToArray()));
        }
        catch
        {
            foreach (var callbackId in callbacks.Values) remote.RemoveCallback(callbackId);
            throw;
        }
    }
}
