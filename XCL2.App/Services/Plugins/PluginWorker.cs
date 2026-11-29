using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Windows.Threading;

namespace XCL2.App.Services.Plugins;

/// <summary>The launcher executable's early worker branch. No launcher configuration, accounts or main window is initialized.</summary>
internal static class PluginWorker
{
    internal const string Argument = "--xcl-plugin-worker";

    internal static int Run(string[] arguments)
    {
        if (arguments.Length != 1 || arguments[0] != Argument || !OperatingSystem.IsWindows() ||
            Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            return 2;
        PluginRemoteClient? remote = null;
        PluginContext? context = null;
        IPlugin? plugin = null;
        WorkerLoadContext? loadContext = null;
        var dispatcher = Dispatcher.CurrentDispatcher;
        var previousSynchronizationContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        try
        {
            // Validate the configured mode and require the sandbox token for restricted mode.
            // Device mode is a distinct, user-approved non-elevated process.
            var configuration = PluginWorkerConfiguration.Read(Environment.GetEnvironmentVariable);
            if (configuration.ExecutionMode == XCL2.App.Models.PluginExecutionMode.Sandbox)
                PluginSandboxNative.DemandCurrentSandbox();
            else
            {
                using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
                if (new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
                    throw new InvalidOperationException("设备运行不允许管理员权限。");
            }
            // The parent validates our process ID before answering hello. We also bind
            // the server PID before sending the session token. No plugin DLL is loaded yet.
            remote = PluginRemoteClient.ConnectAsync(configuration.PipeName, configuration.SessionToken,
                expectedServerPid: configuration.ParentProcessId).GetAwaiter().GetResult();
            var metadata = JsonSerializer.Deserialize<PluginMetadata>(configuration.MetadataJson, PluginRemoteClient.Json)
                ?? throw new InvalidDataException("插件元数据为空。");
            if (metadata.InstanceId != remote.PluginId) throw new InvalidDataException("工作进程的插件身份与宿主授权不一致。");
            if (!File.Exists(configuration.EntryPath) || !Directory.Exists(configuration.DataDirectory))
                throw new FileNotFoundException("插件入口或专用数据目录不存在。");
            var channel = remote;
            context = new PluginContext(metadata.InstanceId, new PluginConfigService(remote), configuration.DataDirectory,
                message => { try { channel.Request<bool>("log", new { message }); } catch { } });
            context.ExecutionMode = configuration.ExecutionMode;
            context.BindRemote(remote);
            var grants = remote.Request<System.Collections.Immutable.ImmutableArray<PluginPermissionGrant>>("permissions.snapshot");
            context.BindMetadata(metadata, grants.Where(item => item.Declared && item.Granted && item.Available).Select(item => item.Permission));

            loadContext = new WorkerLoadContext(configuration.EntryPath);
            var assembly = loadContext.LoadFromAssemblyPath(configuration.EntryPath);
            var types = assembly.GetTypes().Where(type => type.IsPublic && !type.IsAbstract && !type.IsInterface &&
                typeof(IPlugin).IsAssignableFrom(type) && type.GetConstructor(Type.EmptyTypes) != null).ToArray();
            if (types.Length != 1) throw new InvalidDataException("DLL 必须包含一个公共 IPlugin 实现及公共无参构造函数。");
            plugin = (IPlugin)Activator.CreateInstance(types[0])!;
            if (string.IsNullOrWhiteSpace(plugin.Id) ||
                !metadata.IsLegacy && (plugin.Id != metadata.DeclaredId || plugin.Version != metadata.Version))
                throw new InvalidDataException("插件运行时 ID/版本与审核清单不一致。");
            plugin.Initialize(context);
            if (!remote.Request<bool>("worker.ready", new { pluginId = plugin.Id, version = plugin.Version, settingsAvailable = false }))
                throw new PluginOperationException("InitializationRejected", "宿主拒绝了插件初始化结果。");

            // Keep a real STA dispatcher for plugin-local work. All host UI objects are
            // represented by broker requests; no WPF object is sent to the launcher.
            _ = remote.Completion.ContinueWith(_ =>
            {
                try { dispatcher.BeginInvokeShutdown(DispatcherPriority.Send); } catch { }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            if (!remote.Completion.IsCompleted) Dispatcher.Run();
            return 0;
        }
        catch (Exception error)
        {
            var code = error is PluginOperationException operation ? operation.Code : "WorkerInitializationFailed";
            var message = error is PluginOperationException safe ? safe.SafeMessage :
                "插件工作进程初始化失败（" + error.GetType().Name + "）。请检查插件接口和依赖后重试。";
            if (remote != null)
                try { remote.Request<bool>("worker.failed", new { code, message }); } catch { }
            try { Console.Error.WriteLine(code + ": " + message); } catch { }
            return 1;
        }
        finally
        {
            // Stop callbacks before plugin shutdown. A stuck plugin cannot keep the
            // launcher alive: the parent owns this worker's process/job lifetime.
            try { context?.Dispose(); } catch { }
            try { plugin?.Shutdown(); } catch { }
            try { remote?.Dispose(); } catch { }
            try { loadContext?.Unload(); } catch { }
            SynchronizationContext.SetSynchronizationContext(previousSynchronizationContext);
        }
    }

    private sealed class WorkerLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;
        private readonly string _directory;
        private readonly string _root;
        internal WorkerLoadContext(string entry) : base("XCL2.PluginWorker." + Guid.NewGuid().ToString("N"), isCollectible: true)
        {
            _directory = Path.GetDirectoryName(Path.GetFullPath(entry))!;
            _root = _directory + Path.DirectorySeparatorChar;
            _resolver = new AssemblyDependencyResolver(entry);
        }
        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name == typeof(IPlugin).Assembly.GetName().Name) return typeof(IPlugin).Assembly;
            var path = _resolver.ResolveAssemblyToPath(name);
            if (path == null && name.Name is { } simple && Path.GetFileName(simple) == simple && !simple.Contains(':'))
            {
                var adjacent = Path.Combine(_directory, simple + ".dll");
                if (File.Exists(adjacent)) path = adjacent;
            }
            return path == null ? null : LoadFromAssemblyPath(RequirePayloadPath(path));
        }
        protected override nint LoadUnmanagedDll(string name)
        {
            var path = _resolver.ResolveUnmanagedDllToPath(name);
            return path == null ? nint.Zero : LoadUnmanagedDllFromPath(RequirePayloadPath(path));
        }
        private string RequirePayloadPath(string path)
        {
            path = Path.GetFullPath(path);
            if (!path.StartsWith(_root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("插件依赖不在审核后的插件目录中。");
            for (var current = path; current != null && current.StartsWith(_root, StringComparison.OrdinalIgnoreCase);
                current = Path.GetDirectoryName(current))
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("插件依赖路径包含链接。");
            return path;
        }
    }
}
