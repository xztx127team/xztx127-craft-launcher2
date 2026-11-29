using System.IO;
using System.Text.Json;

namespace XCL2.App.Services.Plugins;

public static class PluginTemplateGenerator
{
    /// <summary>在 targetDir（必须是一个空目录或者不存在的目录）下生成模板项目。
    /// pluginId 建议形如 "yourname.plugin-name"，会被用作类名、Id 默认值和项目名。</summary>
    public static void Generate(string targetDir, string pluginId, string displayName)
    {
        Directory.CreateDirectory(targetDir);
        var className = ToPascalCase(pluginId);
        var projectName = $"{className}Plugin";
        var idLiteral = JsonSerializer.Serialize(pluginId);
        var displayNameLiteral = JsonSerializer.Serialize(displayName);

        File.WriteAllText(Path.Combine(targetDir, "plugin.json"), JsonSerializer.Serialize(new
        {
            schemaVersion = 1, id = pluginId, name = displayName, version = "0.1.0",
            entry = projectName + ".dll", kind = "dll", minApiVersion = "2.4",
            permissions = new[] { "ui.basic", "ui.navigation" }, dependencies = Array.Empty<object>(), conflicts = Array.Empty<string>()
        }, new JsonSerializerOptions { WriteIndented = true }));

        File.WriteAllText(Path.Combine(targetDir, projectName + ".csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">

              <PropertyGroup>
                <TargetFramework>net8.0-windows10.0.19041.0</TargetFramework>
                <Nullable>enable</Nullable>
                <Xcl2HostPath Condition="'$(Xcl2HostPath)' == ''">C:\path\to\your\XCL2\XCL2.dll</Xcl2HostPath>
                <UseWPF>true</UseWPF>
                <ImplicitUsings>enable</ImplicitUsings>
                <!-- DLL 在独立工作进程中执行，默认使用 Windows AppContainer 沙盒。
                     编译期引用启动器的插件契约；不要把宿主 XCL2.dll 复制到插件输出目录。
                     UseWPF 仅供旧 IPlugin 契约的类型引用，不代表可以跨进程传递 WPF 控件。
                     把 Xcl2HostPath 改成当前宿主构建输出中的托管 XCL2.dll；不能引用单文件 EXE。 -->
              </PropertyGroup>

              <ItemGroup>
                <!-- 示例含可选高权限 API，默认不编译；启用时同时声明并审核相应权限。 -->
                <Compile Remove="Examples.cs" Condition="'$(Xcl2IncludeExamples)' != 'true'" />
                <None Update="plugin.json" CopyToOutputDirectory="PreserveNewest" />
                <Reference Include="XCL2">
                  <HintPath>$(Xcl2HostPath)</HintPath>
                  <Private>false</Private>
                </Reference>
              </ItemGroup>

            </Project>
            """);

        File.WriteAllText(Path.Combine(targetDir, projectName + ".cs"), $$"""
            using XCL2.App.Services.Plugins;

            namespace {{className}}Plugin;

            /// <summary>由“生成插件项目模板”命令生成的独立进程插件起始骨架，
            /// 具体每个成员的含义见 XCL2.App.Services.Plugins.IPlugin 上的注释，
            /// 更完整的说明见仓库根目录 PLUGIN_GUIDE.md。</summary>
            public sealed class {{className}} : IPlugin
            {
                public string Id => {{idLiteral}};
                public string DisplayName => {{displayNameLiteral}};
                public string Version => "0.1.0";
                public string Description => "在这里写一两句话描述该插件是做什么的。";
                public string Author => "";

                private PluginContext? _ctx;

                public void Initialize(PluginContext ctx)
                {
                    _ctx = ctx;
                    ctx.Log("插件已加载。");
                    // API 2.4：模板只申请基础界面与导航；每项权限仍需要用户批准。
                    ctx.Ui.RegisterButton(new PluginButtonDefinition
                    {
                        Id = "api-center", Text = "API 开发中心与样例",
                        OnClick = async ui => { await ui.Plugin.Control.NavigateAsync("api", ui.Stopping); }
                    });
                    // API 2.0：先在 plugin.json 声明 ui.preview，再由用户在 API 设置开启并授权。
                    // ctx.Preview.RegisterCard("hello", "你好，世界", "原生 WinUI 3 卡片", "worlds");
                    // ctx.Preview.SetAppearance("我的 XCL2", "#1BD96A", compact: false);
                    // await ctx.Worlds.GetSnapshotAsync(); // 需要 worlds.read


                    // 示例：读取/写入插件自己的配置。
                    var greeting = ctx.Config.Get("greeting", "Hello, XCL2!");
                    ctx.Config.Set("greeting", greeting);

                    // 注册项由宿主在插件停止/重新加载时自动释放；返回的 IDisposable 可提前注销。
                    ctx.Ui.RegisterOption(new PluginOptionDefinition
                    {
                        Id = "greeting", Title = "问候语", Kind = PluginOptionKind.Text,
                        DefaultValue = greeting, Description = "编辑后点击应用保存。"
                    });
                    ctx.Ui.RegisterDeclarativePanel("runtime-status", new[]
                    {
                        new PluginDeclarativeUiNode("插件代码在独立进程执行，宿主负责绘制这个面板。"),
                        new PluginDeclarativeUiNode("显示当前问候语", async ct =>
                        {
                            await ctx.Ui.ShowMessageAsync("问候", ctx.Config.Get("greeting", "Hello, XCL2!"));
                        })
                    });
                    ctx.Ui.RegisterDeclarativeDialog("welcome", "插件弹窗", new[]
                    {
                        new PluginDeclarativeUiNode("这是通过声明式 API 创建的弹窗。"),
                        new PluginDeclarativeUiNode("文字发送给宿主，回调代码仍留在插件工作进程。")
                    });
                    ctx.Ui.RegisterButton(new PluginButtonDefinition
                    {
                        Id = "open-welcome", Text = "打开示例弹窗",
                        OnClick = async action => { await action.Plugin.Ui.ShowDialogAsync("welcome"); }
                    });
                    ctx.Ui.RegisterButton(new PluginButtonDefinition
                    {
                        Id = "loader-help", Text = "插件加载器说明", Target = PluginUiTargets.LoaderChoice,
                        OnClick = async action => { await action.Plugin.Ui.ShowMessageAsync("插件说明", "这里可以提供加载器相关的扩展操作。"); }
                    });
                }

                public void Shutdown()
                {
                    _ctx?.Log("插件已关闭。");
                }

                // 不实现 CreateSettingsPanel：WPF 对象不能跨进程共享。
                // 设置请使用 RegisterOption / RegisterDeclarativePanel 等接口。
            }
            """);

        File.WriteAllText(Path.Combine(targetDir, "README.txt"),
            "1. 把 csproj 里 HintPath 改成当前宿主构建输出中的托管 XCL2.dll 路径（不是单文件 EXE）。\r\n" +
            "2. dotnet build -c Release\r\n" +
            "3. 将 bin/Release/net8.0-windows10.0.19041.0/" + projectName + ".dll 拖入启动器并审查来源提醒。\r\n" +
            "4. 一并打包 plugin.json 和所需依赖 DLL；在管理器审查来源与权限。默认在独立沙盒运行，不会自动提权。\r\n" +
            "5. 插件配置页可编辑问候语、打开示例弹窗；加载器选择弹窗显示扩展按钮。\r\n" +
            "6. Examples.cs 默认不编译。需要时添加 -p:Xcl2IncludeExamples=true，并按注释声明和授权相应权限，再调用样例。\r\n" +
            "7. 本模板要求 API 2.4。跨进程兼容范围见 PLUGIN_ISOLATED_API.md，旧 WPF 控件树和运行时委托不能直接使用。\r\n" +
            "更完整的 UI 注册接口见 API_REFERENCE.md，开发流程见 PLUGIN_GUIDE.md。\r\n");

        File.WriteAllText(Path.Combine(targetDir, "Examples.cs"), """
            using XCL2.App.Services.Plugins;

            // 这些示例不会自动执行。调用前在 plugin.json 声明相应权限，并由用户授权。
            public static class LauncherExamples
            {
                // 需要 ui.navigation、settings.write、ui.window。
                public static async Task CustomizeAsync(PluginContext ctx)
                {
                    if (!await ctx.Control.NavigateAsync("home", ctx.Stopping)) return;
                    await ctx.Control.UpdateSettingsAsync(new PluginSettingsPatch
                    {
                        UiSkin = "Custom", CustomAccentColor = "#27AE60", IsDarkMode = true,
                        UiZoomPercent = 110, CallbackTimeoutSeconds = 300
                    }, ctx.Stopping);
                    await ctx.Control.UpdateWindowAsync(new PluginWindowPatch
                    {
                        Title = "我的 XCL2 工作台", Width = 1200, Height = 780,
                        SidebarCollapsed = false
                    }, ctx.Stopping);
                }

                // 需要 instances.read、accounts.read、launcher.control；只选择，不启动沙盒外进程。
                public static async Task<bool> SelectFirstAsync(PluginContext ctx)
                {
                    var accounts = await ctx.Launcher.Accounts.GetSnapshotAsync(ctx.Stopping);
                    var instances = await ctx.Launcher.Instances.GetSnapshotAsync(ct: ctx.Stopping);
                    var account = accounts.Items.FirstOrDefault(a => a.IsSelected) ?? accounts.Items.FirstOrDefault();
                    var instance = instances.Items.FirstOrDefault(i => i.IsSelected && i.IsInstalled)
                        ?? instances.Items.FirstOrDefault(i => i.IsInstalled);
                    if (account == null || instance == null) return false;
                    await ctx.Control.SelectAccountAsync(account.Id, ctx.Stopping);
                    await ctx.Control.SelectInstanceAsync(instance.Id, ctx.Stopping);
                    return true;
                }

                // 需要 ui.basic、ui.navigation、instances.read、downloads.read。
                // 用户授权这些权限后，在 Initialize 中调用 RegisterDashboard(ctx)。
                public static IDisposable RegisterDashboard(PluginContext ctx)
                {
                    return ctx.Ui.RegisterDeclarativePage("launcher-dashboard", "我的启动台", new[]
                    {
                        new PluginDeclarativeUiNode("使用下面的按钮查看宿主状态或打开启动页，由用户自行启动游戏。"),
                        new PluginDeclarativeUiNode("查看实例与下载", async ct =>
                        {
                            var instances = await ctx.Launcher.Instances.GetSnapshotAsync(ct: ct);
                            var downloads = await ctx.Launcher.Downloads.GetSnapshotAsync(ct);
                            await ctx.Ui.ShowMessageAsync("启动台", $"已安装 {instances.Items.Count(i => i.IsInstalled)} 个实例；下载列表 {downloads.Items.Length} 项。");
                        }),
                        new PluginDeclarativeUiNode("打开启动页", async ct =>
                        {
                            await ctx.Control.NavigateAsync("home", ct);
                        })
                    }, showInSimplifiedMode: true);
                }

                // 安装和补全由用户在启动器内置界面发起，插件不得写入沙盒外可执行内容。
                // 需要 ui.navigation。
                public static Task<bool> OpenDownloadsAsync(PluginContext ctx) =>
                    ctx.Control.NavigateAsync("downloads", ctx.Stopping);

                // API 2.2；需要 resources.read。先让用户从来源和项目列表选择，再查询文件。
                public static async Task<IReadOnlyList<PluginResourceFile>> ListResourceFilesAsync(
                    PluginContext ctx, string sourceId, PluginResourceKind kind, string projectId,
                    string? gameVersion = null, string? loader = null) =>
                    await ctx.Resources.GetFilesAsync(new PluginResourceFileQuery(
                        sourceId, kind, projectId, gameVersion, loader), ctx.Stopping);

                // 需要 resources.install；默认不替换同名文件，也不自动安装依赖。
                public static Task<PluginDownloadAcceptance> InstallResourceAsync(
                    PluginContext ctx, PluginResourceFile selectedFile, string instanceId) =>
                    ctx.Resources.InstallAsync(new PluginResourceInstallRequest(
                        selectedFile.Token, instanceId), ctx.Stopping);
            }
            """);
        foreach (var file in new[] { EmbeddedDocumentationService.ApiFileName,
            EmbeddedDocumentationService.LauncherControlFileName, EmbeddedDocumentationService.CompositionApiFileName,
            EmbeddedDocumentationService.ApiExamplesFileName,
            EmbeddedDocumentationService.WorldsApiFileName, EmbeddedDocumentationService.PluginExeProtocolFileName,
            EmbeddedDocumentationService.PluginGuideFileName, EmbeddedDocumentationService.IsolatedPluginApiFileName })
            EmbeddedDocumentationService.Export(file, Path.Combine(targetDir, file));
    }

    private static string ToPascalCase(string id)
    {
        var parts = id.Split(new[] { '.', '-', '_', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        var name = string.Concat(parts.Select(p => char.ToUpperInvariant(p[0]) + (p.Length > 1 ? p[1..] : "")));
        if (name.Length == 0 || char.IsDigit(name[0])) name = "My" + name;
        return name;
    }
}
