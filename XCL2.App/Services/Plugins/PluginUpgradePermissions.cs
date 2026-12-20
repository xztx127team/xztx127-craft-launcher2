using System.Collections.Immutable;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Reflection.Emit;

namespace XCL2.App.Services.Plugins;

internal sealed record PluginPermissionAnalysis(ImmutableArray<string> Required, ImmutableArray<string> Warnings,
    bool HasCustomSettingsPanel)
{
    internal ImmutableArray<string> Evidence { get; init; } = ImmutableArray<string>.Empty;
}

/// <summary>Reads imported host API calls without loading or executing a plugin. No default grants are added.</summary>
internal static class PluginUpgradePermissions
{
    internal static ImmutableArray<string> Discover(string entry, CancellationToken ct) => Discover(entry, ct, out _);

    internal static ImmutableArray<string> Discover(string entry, CancellationToken ct, out bool hasCustomSettingsPanel)
    {
        var result = Analyze(entry, ct);
        hasCustomSettingsPanel = result.HasCustomSettingsPanel;
        return result.Required;
    }

    internal static PluginPermissionAnalysis Analyze(string entry, CancellationToken ct)
    {
        var hasCustomSettingsPanel = false;
        var requestedPermissions = new HashSet<string>(StringComparer.Ordinal);
        var warnings = new HashSet<string>(StringComparer.Ordinal);
        var evidence = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>(); pending.Enqueue(entry);
        var root = Path.GetDirectoryName(Path.GetFullPath(entry))!;
        long totalBytes = 0;
        RequirePhysicalFile(entry, root);
        // .NET apphost EXEs have no CLR metadata. Their actual imports live in the companion DLL.
        if (Path.GetExtension(entry).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            var companion = Path.ChangeExtension(entry, ".dll");
            if (File.Exists(companion)) pending.Enqueue(companion);
            warnings.Add("EXE 的管道请求和原生代码不能完整静态推断，请核对 plugin.json 中明确声明的权限。");
        }
        while (pending.TryDequeue(out var path))
        {
            ct.ThrowIfCancellationRequested();
            if (!seen.Add(path)) continue;
            RequirePhysicalFile(path, root);
            totalBytes = checked(totalBytes + new FileInfo(path).Length);
            if (seen.Count > 4096 || totalBytes > 512L * 1024 * 1024)
                throw new InvalidDataException("插件权限扫描超过文件数量或体积上限。");
            using var input = File.OpenRead(path);
            using var pe = new PEReader(input);
            if (!pe.HasMetadata)
            {
                warnings.Add("检测到无托管元数据的程序：" + Path.GetFileName(path) + "；其权限必须在 plugin.json 明确声明。");
                continue;
            }
            var reader = pe.GetMetadataReader();
            foreach (var handle in reader.TypeDefinitions)
            {
                var implementation = reader.GetTypeDefinition(handle);
                var isPlugin = implementation.GetInterfaceImplementations().Any(h =>
                {
                    var contract = reader.GetInterfaceImplementation(h).Interface;
                    if (contract.Kind != HandleKind.TypeReference) return false;
                    var type = reader.GetTypeReference((TypeReferenceHandle)contract);
                    return reader.GetString(type.Namespace) == "XCL2.App.Services.Plugins" && reader.GetString(type.Name) == "IPlugin" && IsHostReference(reader, type);
                });
                if (!isPlugin) continue;
                foreach (var methodHandle in implementation.GetMethods())
                {
                    var method = reader.GetMethodDefinition(methodHandle);
                    if (method.RelativeVirtualAddress == 0 || !reader.GetString(method.Name).Split('.').Last().Equals("CreateSettingsPanel", StringComparison.Ordinal)) continue;
                    hasCustomSettingsPanel = true;
                    // Returning a freshly constructed UserControl (including a local subclass)
                    // is positive evidence. A return-null body still requests no UI permission.
                    if (ReturnsConstructedSettingsControl(reader, pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!))
                    {
                        requestedPermissions.Add("ui.basic");
                        evidence.Add(Path.GetFileName(path) + ": CreateSettingsPanel 返回新建控件 → ui.basic");
                    }
                }
            }
            foreach (var handle in reader.MemberReferences)
            {
                var member = reader.GetMemberReference(handle);
                var type = ResolveType(reader, member.Parent);
                var typeNamespace = type.Namespace;
                var typeName = type.Name.Split('`')[0];
                var methodName = reader.GetString(member.Name);
                if (typeNamespace.StartsWith("System.Reflection", StringComparison.Ordinal) || typeNamespace == "System.IO.Pipes" ||
                    typeNamespace == "System.Runtime.InteropServices" && typeName == "NativeLibrary" ||
                    typeNamespace == "System" && typeName == "Type" && methodName is ("GetMethod" or "GetMethods" or "InvokeMember"))
                    warnings.Add("检测到反射、动态加载或管道调用，静态扫描可能遗漏权限，请核对插件作者的声明。");
                if (typeNamespace != "XCL2.App.Services.Plugins" || !type.IsHost) continue;
                var permissions = ForMember(typeName, methodName).ToArray();
                requestedPermissions.UnionWith(permissions);
                foreach (var permission in permissions) evidence.Add(Path.GetFileName(path) + ": " + typeName + "." + methodName + " → " + permission);
                if (typeName == "PluginLoginBroker" && methodName == "AuthorizeAsync")
                    warnings.Add("登录请求是否需要 network 取决于运行时登录类型；在线登录须明确声明 network。");
                if (permissions.Length == 0 && IsPermissionApi(typeName) && !IsPermissionFree(typeName, methodName))
                    warnings.Add("尚不能推断接口 " + typeName + "." + methodName + " 的权限，请在 plugin.json 明确声明。");
            }
            foreach (var handle in reader.MethodDefinitions)
            {
                ct.ThrowIfCancellationRequested();
                var method = reader.GetMethodDefinition(handle);
                if ((method.Attributes & System.Reflection.MethodAttributes.PinvokeImpl) != 0)
                    warnings.Add("检测到 P/Invoke 原生调用，不能静态确定其全部行为；请核对作者声明并保留沙盒运行。");
                if (method.RelativeVirtualAddress == 0 || (method.ImplAttributes & System.Reflection.MethodImplAttributes.CodeTypeMask) != System.Reflection.MethodImplAttributes.IL) continue;
                string? literal = null;
                foreach (var instruction in Instructions(pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!))
                {
                    if (instruction.Code == OpCodes.Nop) continue;
                    if (instruction.Code == OpCodes.Ldstr)
                    {
                        literal = reader.GetUserString(MetadataTokens.UserStringHandle(instruction.Operand & 0x00ffffff));
                        continue;
                    }
                    if ((instruction.Code == OpCodes.Call || instruction.Code == OpCodes.Callvirt) &&
                        TryResolveHostCall(reader, instruction.Operand, out var targetType, out var targetMethod) &&
                        targetType == "PluginPermissionService" && targetMethod == "Demand")
                    {
                        if (literal != null && PluginPermissionNames.All.Contains(literal, StringComparer.Ordinal))
                        {
                            requestedPermissions.Add(literal);
                            evidence.Add(Path.GetFileName(path) + ": Permissions.Demand 常量 → " + literal);
                        }
                        else warnings.Add("检测到动态或未知的 Permissions.Demand 参数，无法确定完整权限，请核对作者清单。");
                    }
                    literal = null;
                }
            }
            // Generic subscriptions need only their concrete event permission, never every event permission.
            for (var row = 1; row <= reader.GetTableRowCount(TableIndex.MethodSpec); row++)
            {
                var spec = reader.GetMethodSpecification(MetadataTokens.MethodSpecificationHandle(row));
                if (spec.Method.Kind != HandleKind.MemberReference) continue;
                var member = reader.GetMemberReference((MemberReferenceHandle)spec.Method);
                if (reader.GetString(member.Name) != "Subscribe") continue;
                var type = ResolveType(reader, member.Parent);
                if (type.Namespace != "XCL2.App.Services.Plugins" || type.Name != "PluginEventService" || !type.IsHost) continue;
                var arguments = spec.DecodeSignature(new ReferencedTypes(), null);
                if (arguments.Length == 1 && arguments[0].IsHost && arguments[0].Namespace == "XCL2.App.Services.Plugins" && ForEvent(arguments[0].Name) is { } permission)
                {
                    requestedPermissions.Add(permission);
                    evidence.Add(Path.GetFileName(path) + ": Subscribe<" + arguments[0].Name + "> → " + permission);
                }
            }
            foreach (var handle in reader.AssemblyReferences)
            {
                var name = reader.GetString(reader.GetAssemblyReference(handle).Name);
                if (Path.GetFileName(name) != name || name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || name is "." or "..")
                    throw new InvalidDataException("插件依赖程序集名称包含目录或驱动器标记。");
                var dependency = Path.Combine(Path.GetDirectoryName(path)!, name + ".dll");
                if (!File.Exists(dependency)) dependency = Path.Combine(root, name + ".dll");
                if (File.Exists(dependency) && name != typeof(IPlugin).Assembly.GetName().Name) pending.Enqueue(dependency);
                else if (name != typeof(IPlugin).Assembly.GetName().Name && !IsFrameworkAssembly(name))
                    warnings.Add("未找到依赖 " + name + "，无法扫描其中的权限调用。");
            }
        }
        if (hasCustomSettingsPanel && !requestedPermissions.Contains("ui.basic"))
            warnings.Add("UnknownSettingsPanel：检测到 CreateSettingsPanel 实现；若返回自定义界面，须明确声明 ui.basic，返回 null 则不需要。");
        return new(requestedPermissions.OrderBy(p => p, StringComparer.Ordinal).ToImmutableArray(),
            warnings.OrderBy(p => p, StringComparer.Ordinal).ToImmutableArray(), hasCustomSettingsPanel)
        { Evidence = evidence.OrderBy(value => value, StringComparer.Ordinal).ToImmutableArray() };
    }

    private static bool IsFrameworkAssembly(string name) => name is "mscorlib" or "netstandard" or "System" or
        "WindowsBase" or "PresentationCore" or "PresentationFramework" or "Microsoft.CSharp" || name.StartsWith("System.", StringComparison.Ordinal);

    private static bool IsPermissionApi(string type) => type.EndsWith("Service", StringComparison.Ordinal) ||
        type is "PluginLoginBroker" or "PluginInstallWorkspace" || type.StartsWith("IPlugin", StringComparison.Ordinal);

    private static bool IsPermissionFree(string type, string method) => method is ".ctor" or "Dispose" ||
        method.StartsWith("get_", StringComparison.Ordinal) || type is "PluginConfigService" or "PluginPermissionService" or "IPlugin" or "IPluginSettingsPanel" ||
        (type, method) is ("PluginUiService", "GetDialogTarget") or ("PluginEventService", "Subscribe");

    private static bool IsHostReference(MetadataReader reader, TypeReference type) =>
        type.ResolutionScope.Kind == HandleKind.AssemblyReference &&
        reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name) == typeof(IPlugin).Assembly.GetName().Name;

    internal static IEnumerable<string> ForMember(string type, string method)
    {
        if (method is ".ctor" or "Dispose" || method.StartsWith("get_", StringComparison.Ordinal)) return Array.Empty<string>();
        var permission = (type, method) switch
        {
            ("PluginUiService", "RunOnUiAsync" or "RegisterDialog" or "RegisterButton" or "RegisterOption" or "RegisterPanel" or "SubscribeDialogs" or "ShowDialogAsync" or "ShowMessageAsync" or "ConfirmAsync" or "OpenUrlAsync" or "RegisterDeclarativePanel" or "RegisterDeclarativeDialog") => "ui.basic",
            ("PluginUiService", "RegisterNavigationPage" or "RegisterDeclarativePage") => "ui.navigation",
            ("PluginUiService", "RegisterInstanceAction") => "ui.instanceActions",
            ("PluginUiService", "RegisterSetting") => "ui.settings",
            ("PluginUiService", "RegisterBackground") => "ui.background",
            ("PluginComponentService", "Register" or "Inspect" or "Refresh") => "ui.components",
            ("PluginRuntimeService", "RegisterLaunchMiddleware" or "RegisterAvatarRenderer" or "RegisterSkinModelRenderer") => "ui.components",
            ("PluginPreviewService", "RegisterCard" or "UpdateCard" or "SetAppearance") => "ui.preview",
            ("PluginControlService", "GetPagesAsync" or "NavigateAsync") => "ui.navigation",
            ("PluginControlService", "GetWindowAsync" or "UpdateWindowAsync" or "SetWindowStateAsync") => "ui.window",
            ("PluginControlService", "GetAppearanceAsync") => "settings.read",
            ("PluginControlService", "UpdateSettingsAsync") => "settings.write",
            ("PluginControlService", "GetSnapshotAsync" or "SelectAccountAsync" or "SelectInstanceAsync" or "LaunchSelectedAsync" or "CancelLaunchAsync") => "launcher.control",
            ("PluginEventService", "InterceptLaunch") => "launch.modify",
            ("PluginEventService", "InterceptDownload") => "downloads.intercept",
            ("PluginEventService", "InterceptInstanceCreation") => "instances.validate",
            ("PluginProviderService", "RegisterLoginProvider") => "auth.provider",
            ("PluginLoginBroker", "AuthorizeAsync") => "auth.provider",
            ("PluginNetworkService", "GetTextAsync") => "network",
            ("PluginMessageService", "GetPeers" or "Subscribe" or "SendAsync") => "plugin.messaging",
            ("PluginWorldService", "GetSnapshotAsync" or "GetEditSchema" or "GetAsync") => "worlds.read",
            ("PluginWorldService", "UpdateAsync" or "GenerateCopyAsync") => "worlds.write",
            ("PluginInstallWorkspace", "WriteVersionJsonAsync") => "files.instances.write",
            ("IPluginAccounts", "GetSnapshotAsync" or "GetSelectedAsync") => "accounts.read",
            ("IPluginInstances", "GetSnapshotAsync" or "GetDetailsAsync" or "GetSelectedAsync") => "instances.read",
            ("IPluginMods", "GetSnapshotAsync") => "mods.read",
            ("IPluginDownloads", "GetSnapshotAsync") => "downloads.read",
            ("IPluginSettings", "GetSnapshotAsync") => "settings.read",
            ("IPluginEnvironment", "GetSnapshotAsync") => "environment.read",
            ("PluginManagementService", "GetFoldersAsync" or "GetInstanceDirectoriesAsync") => "instances.read",
            ("PluginManagementService", "SetInstanceHiddenAsync" or "RenameInstanceAsync" or "SetInstanceIsolationAsync") => "instances.write",
            ("PluginManagementService", "SetModEnabledAsync") => "mods.write",
            ("PluginManagementService", "GetJavaRuntimesAsync") => "java.read",
            ("PluginManagementService", "SelectJavaAsync") => "java.select",
            ("PluginManagementService", "GetDownloadAsync") => "downloads.read",
            ("PluginManagementService", "PauseDownloadAsync" or "ResumeDownloadAsync" or "CancelDownloadAsync" or "ClearFinishedDownloadsAsync") => "downloads.control",
            ("PluginResourceService", "GetSourcesAsync" or "SearchAsync" or "GetFilesAsync" or "GetGameVersionsAsync") => "resources.read",
            ("PluginResourceService", "InstallAsync") => "resources.install",
            ("PluginProjectService", "ChooseFolderAsync" or "GetOpenProjects" or "GetProject" or "CloseProject" or "GetFiles" or "GetDirectories" or "SearchText" or "SearchRegex" or "ReadRange" or "ReadHead" or "ReadTail" or "ReadText" or "ReadBytes" or "GetHash" or "GetFileInfo" or "FileExists" or "GetExtensionStats" or "GetLargestFiles" or "FindFiles" or "GetFileCount" or "GetTotalBytes" or "GetNewlineStyle" or "GetEncoding" or "ReadJson" or "GetJsonProperties" or "ReadJsonPointer") => "projects.read",
            ("PluginTaskService", "List" or "Find" or "GetActive" or "GetCompleted" or "GetArchived" or "Get" or "Create" or "Rename" or "SetGoal" or "SetProjectRoot" or "SetMode" or "SetNextAction" or "SetNotes" or "AppendNotes" or "Archive" or "AddStep" or "RemoveStep" or "RenameStep" or "SetStepStatus" or "SetStepEvidence" or "ReplaceSteps" or "GetSteps" or "GetPendingSteps" or "GetCompletedSteps" or "Checkpoint" or "GetCheckpoints" or "Pause" or "Resume" or "Complete" or "AddChange" or "GetChanges" or "GetProgress" or "Clone") => "tasks.manage",
            ("PluginQueryService", "GetInstalledInstances" or "GetIncompleteInstances" or "GetHiddenInstances" or "GetVisibleInstances" or "GetVanillaInstances" or "FindInstancesByName" or "FindInstancesByVersion" or "FindInstancesByLoader" or "GetInstance" or "InstanceExists" or "GetInstanceCount" or "GetMinecraftVersions" or "GetLoaders" or "GetInstancePage") => "instances.read",
            ("PluginQueryService", "GetEnabledMods" or "GetDisabledMods" or "FindModsById" or "FindModsByName" or "GetModByFile" or "GetModCount" or "GetModBytes" or "GetLargestMods" or "GetDuplicateModIds" or "GetModPage") => "mods.read",
            ("PluginQueryService", "GetActiveDownloads" or "GetPausedDownloads" or "GetCompletedDownloads" or "GetFailedDownloads" or "GetCanceledDownloads" or "GetInstanceDownloads" or "GetDownload" or "GetDownloadCount") => "downloads.read",
            ("PluginQueryService", "GetOfflineAccounts" or "GetMicrosoftAccounts" or "GetAuthServerAccounts" or "GetGuestAccounts" or "GetAccount" or "FindAccounts" or "GetAccountCount") => "accounts.read",
            _ => null
        };
        if (permission != null) return new[] { permission };
        if ((type, method) is ("PluginProviderService", "RegisterDownloadProvider")) return new[] { "providers.download", "network" };
        if ((type, method) is ("PluginProviderService", "RegisterModProvider")) return new[] { "providers.mod", "network" };
        if ((type, method) is ("PluginProviderService", "RegisterLoaderInstaller")) return new[] { "providers.loader", "network" };
        if ((type, method) is ("PluginManagementService", "RepairInstanceAsync") or ("PluginResourceService", "InstallGameVersionAsync")) return new[] { "instances.write", "resources.install" };
        if ((type, method) is ("PluginProjectService", "OpenDataProject") || (type == "PluginChangeService" && method is ("PrepareWrite" or "PreparePatch" or "PrepareDelete" or "List" or "Get" or "GetBefore" or "GetAfter" or "GetDiff" or "ApplyAsync" or "RollbackAsync"))) return new[] { "projects.read", "projects.write" };
        if ((type, method) is ("PluginInstallWorkspace", "DownloadFileAsync")) return new[] { "files.instances.write", "network" };
        if ((type, method) is ("PluginInstallWorkspace", "RunJavaInstallerAsync")) return new[] { "files.instances.write", "process.install" };
        if ((type, method) is ("PluginUiService", "ImportBackgroundImageAsync")) return new[] { "ui.background", "files.external.read" };
        // AuthorizeAsync depends on request.Kind (offline/online); its exact requirements belong in the manifest.
        return Array.Empty<string>();
    }

    internal static string? ForEvent(string name) => name.Split('.').Last() switch
    {
        "PluginLauncherReady" or "PluginLauncherStopping" => "events.lifecycle",
        "PluginAccountAdded" or "PluginAccountUpdated" or "PluginAccountRemoved" or "PluginAccountSelectionChanged" => "accounts.read",
        "PluginInstanceCreated" or "PluginInstanceRemoved" or "PluginInstanceRenamed" or "PluginInstanceSelectionChanged" or "PluginInstanceVisibilityChanged" or "PluginInstanceCatalogChanged" or "PluginGameStarted" or "PluginGameExited" or "PluginGameCrashed" => "instances.read",
        "PluginDownloadCreated" or "PluginDownloadProgressChanged" or "PluginDownloadCompleted" or "PluginDownloadFailed" or "PluginDownloadCanceled" or "PluginDownloadRemoved" => "downloads.read",
        "PluginModInstalled" or "PluginModRemoved" or "PluginModEnabledChanged" or "PluginModCatalogChanged" => "mods.read",
        "PluginSettingsChanged" => "settings.read",
        "PluginPeerUnavailable" => "plugin.messaging",
        _ => null
    };

    private static void RequirePhysicalFile(string path, string root)
    {
        path = Path.GetFullPath(path); root = Path.GetFullPath(root);
        var relative = Path.GetRelativePath(root, path);
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw new InvalidDataException("插件权限扫描文件位于包目录之外。");
        var ancestors = new Stack<string>();
        for (string? current = path; current != null; current = Path.GetDirectoryName(current)) ancestors.Push(current);
        while (ancestors.TryPop(out var item))
            if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("插件权限扫描不跟随文件链接或目录联接。");
    }

    private readonly record struct ReferencedType(string Namespace, string Name, string? Assembly)
    {
        internal bool IsHost => Assembly == typeof(IPlugin).Assembly.GetName().Name;
        internal static ReferencedType Unknown => new("", "", null);
    }
    private static ReferencedType ResolveType(MetadataReader reader, EntityHandle handle, int depth = 0)
    {
        if (depth > 32) throw new BadImageFormatException("插件类型签名嵌套过深。");
        if (handle.Kind == HandleKind.TypeReference)
        {
            var type = reader.GetTypeReference((TypeReferenceHandle)handle);
            var ns = reader.GetString(type.Namespace); var name = reader.GetString(type.Name);
            if (type.ResolutionScope.Kind == HandleKind.AssemblyReference)
                return new(ns, name, reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name));
            if (type.ResolutionScope.Kind == HandleKind.TypeReference)
            {
                var parent = ResolveType(reader, type.ResolutionScope, depth + 1);
                return new(ns.Length == 0 ? parent.Namespace : ns, parent.Name + "." + name, parent.Assembly);
            }
            return new(ns, name, null);
        }
        if (handle.Kind == HandleKind.TypeDefinition)
        {
            var type = reader.GetTypeDefinition((TypeDefinitionHandle)handle);
            return new(reader.GetString(type.Namespace), reader.GetString(type.Name), null);
        }
        if (handle.Kind == HandleKind.TypeSpecification)
            return reader.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(new ReferencedTypes(depth + 1), null);
        return ReferencedType.Unknown;
    }
    private static EntityHandle MethodHandle(MetadataReader reader, int token)
    {
        var handle = MetadataTokens.EntityHandle(token);
        for (var i = 0; handle.Kind == HandleKind.MethodSpecification && i < 16; i++)
            handle = reader.GetMethodSpecification((MethodSpecificationHandle)handle).Method;
        return handle;
    }
    private static bool TryResolveHostCall(MetadataReader reader, int token, out string typeName, out string methodName)
    {
        typeName = methodName = "";
        var handle = MethodHandle(reader, token);
        if (handle.Kind != HandleKind.MemberReference) return false;
        var member = reader.GetMemberReference((MemberReferenceHandle)handle);
        var type = ResolveType(reader, member.Parent);
        if (!type.IsHost || type.Namespace != "XCL2.App.Services.Plugins") return false;
        typeName = type.Name.Split('`')[0]; methodName = reader.GetString(member.Name); return true;
    }
    private static bool IsWpfControl(MetadataReader reader, EntityHandle handle, int depth = 0)
    {
        if (depth > 32 || handle.IsNil) return false;
        if (handle.Kind == HandleKind.TypeDefinition)
            return IsWpfControl(reader, reader.GetTypeDefinition((TypeDefinitionHandle)handle).BaseType, depth + 1);
        var type = ResolveType(reader, handle);
        return type.Assembly == "PresentationFramework" && type.Namespace == "System.Windows.Controls" &&
            type.Name is "UserControl" or "ContentControl" or "Control";
    }
    private static (MethodSignature<ReferencedType> Signature, EntityHandle Parent) Signature(MetadataReader reader, int token)
    {
        var handle = MethodHandle(reader, token);
        if (handle.Kind == HandleKind.MemberReference)
        {
            var member = reader.GetMemberReference((MemberReferenceHandle)handle);
            return (member.DecodeMethodSignature(new ReferencedTypes(), null), member.Parent);
        }
        if (handle.Kind == HandleKind.MethodDefinition)
        {
            var method = reader.GetMethodDefinition((MethodDefinitionHandle)handle);
            return (method.DecodeSignature(new ReferencedTypes(), null), method.GetDeclaringType());
        }
        throw new BadImageFormatException("插件调用指令包含无效方法引用。");
    }
    private static bool ReturnsConstructedSettingsControl(MetadataReader reader, byte[] bytes)
    {
        // A small conservative value tracker. Unknown values never justify permissions;
        // simple Debug/Release locals and object initializers preserve newly created controls.
        var stack = new List<bool>(); var locals = new Dictionary<int, bool>();
        bool Pop() { if (stack.Count == 0) return false; var value = stack[^1]; stack.RemoveAt(stack.Count - 1); return value; }
        foreach (var instruction in Instructions(bytes))
        {
            var op = instruction.Code;
            if (op == OpCodes.Nop || op == OpCodes.Br || op == OpCodes.Br_S) continue;
            if (op == OpCodes.Ret) { if (Pop()) return true; continue; }
            if (op == OpCodes.Dup) { stack.Add(stack.Count > 0 && stack[^1]); continue; }
            if (op == OpCodes.Pop) { Pop(); continue; }
            if (op == OpCodes.Stloc || op == OpCodes.Stloc_S || op == OpCodes.Stloc_0 || op == OpCodes.Stloc_1 || op == OpCodes.Stloc_2 || op == OpCodes.Stloc_3)
            { locals[LocalIndex(instruction)] = Pop(); continue; }
            if (op == OpCodes.Ldloc || op == OpCodes.Ldloc_S || op == OpCodes.Ldloc_0 || op == OpCodes.Ldloc_1 || op == OpCodes.Ldloc_2 || op == OpCodes.Ldloc_3)
            { stack.Add(locals.GetValueOrDefault(LocalIndex(instruction))); continue; }
            if (op == OpCodes.Newobj || op == OpCodes.Call || op == OpCodes.Callvirt)
            {
                var method = Signature(reader, instruction.Operand);
                var count = method.Signature.ParameterTypes.Length + (op != OpCodes.Newobj && method.Signature.Header.IsInstance ? 1 : 0);
                for (var i = 0; i < count; i++) Pop();
                if (op == OpCodes.Newobj) stack.Add(IsWpfControl(reader, method.Parent));
                else if (method.Signature.ReturnType.Name != nameof(PrimitiveTypeCode.Void)) stack.Add(false);
                continue;
            }
            if (op == OpCodes.Castclass) { var known = Pop(); stack.Add(known && IsWpfControl(reader, MetadataTokens.EntityHandle(instruction.Operand))); continue; }
            if (op == OpCodes.Stfld) { Pop(); Pop(); continue; }
            if (op.FlowControl is FlowControl.Cond_Branch or FlowControl.Branch)
            { stack.Clear(); locals.Clear(); continue; }
            if (op.StackBehaviourPop == StackBehaviour.Pop0 && op.StackBehaviourPush != StackBehaviour.Push0)
            { stack.Add(false); continue; }
            stack.Clear();
        }
        return false;
    }
    private static int LocalIndex(Instruction instruction) => instruction.Code.Name switch
    {
        "ldloc.0" or "stloc.0" => 0, "ldloc.1" or "stloc.1" => 1,
        "ldloc.2" or "stloc.2" => 2, "ldloc.3" or "stloc.3" => 3, _ => instruction.Operand
    };
    private readonly record struct Instruction(OpCode Code, int Operand);
    private static readonly Dictionary<ushort, OpCode> Codes = typeof(OpCodes).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(field => field.FieldType == typeof(OpCode)).Select(field => (OpCode)field.GetValue(null)!)
        .GroupBy(code => unchecked((ushort)code.Value)).ToDictionary(group => group.Key, group => group.First());
    private static IEnumerable<Instruction> Instructions(byte[] bytes)
    {
        for (var offset = 0; offset < bytes.Length;)
        {
            ushort value = bytes[offset++];
            if (value == 0xfe)
            {
                if (offset == bytes.Length) throw new BadImageFormatException("插件 IL 指令不完整。");
                value = (ushort)(0xfe00 | bytes[offset++]);
            }
            if (!Codes.TryGetValue(value, out var code)) throw new BadImageFormatException("插件包含未知 IL 指令。");
            var size = code.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineBrTarget or OperandType.InlineField or OperandType.InlineI or OperandType.InlineMethod or
                    OperandType.InlineSig or OperandType.InlineString or OperandType.InlineTok or OperandType.InlineType or OperandType.ShortInlineR => 4,
                OperandType.InlineSwitch => 4,
                _ => throw new BadImageFormatException("插件 IL 操作数类型无效。")
            };
            if (size > bytes.Length - offset) throw new BadImageFormatException("插件 IL 操作数不完整。");
            var operand = size switch { 1 => bytes[offset], 2 => BitConverter.ToUInt16(bytes, offset), >= 4 => BitConverter.ToInt32(bytes, offset), _ => 0 };
            if (code.OperandType == OperandType.InlineSwitch)
            {
                if (operand < 0 || operand > (bytes.Length - offset - 4) / 4) throw new BadImageFormatException("插件 IL switch 表无效。");
                size += operand * 4;
            }
            offset += size;
            yield return new(code, operand);
        }
    }
    private sealed class ReferencedTypes(int depth = 0) : ISignatureTypeProvider<ReferencedType, object?>
    {
        public ReferencedType GetArrayType(ReferencedType elementType, ArrayShape shape) => elementType;
        public ReferencedType GetByReferenceType(ReferencedType elementType) => elementType;
        public ReferencedType GetFunctionPointerType(MethodSignature<ReferencedType> signature) => ReferencedType.Unknown;
        public ReferencedType GetGenericInstantiation(ReferencedType genericType, ImmutableArray<ReferencedType> typeArguments) => genericType;
        public ReferencedType GetGenericMethodParameter(object? genericContext, int index) => ReferencedType.Unknown;
        public ReferencedType GetGenericTypeParameter(object? genericContext, int index) => ReferencedType.Unknown;
        public ReferencedType GetModifiedType(ReferencedType modifier, ReferencedType unmodifiedType, bool isRequired) => unmodifiedType;
        public ReferencedType GetPinnedType(ReferencedType elementType) => elementType;
        public ReferencedType GetPointerType(ReferencedType elementType) => elementType;
        public ReferencedType GetPrimitiveType(PrimitiveTypeCode typeCode) => new("", typeCode.ToString(), null);
        public ReferencedType GetSZArrayType(ReferencedType elementType) => elementType;
        public ReferencedType GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => ResolveType(reader, handle, depth + 1);
        public ReferencedType GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => ResolveType(reader, handle, depth + 1);
        public ReferencedType GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) => ResolveType(reader, handle, depth + 1);
    }
}
