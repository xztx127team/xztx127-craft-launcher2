# XCL2 插件开发与导入指南

适用项目：`XCL2.App`（.NET 8 / WPF）。启动器支持实现 `IPlugin` 的托管 `.dll` 和使用 Protocol 1 的 Windows `.exe`。两者只能在 AppContainer 沙盒独立进程中运行；DLL 由独立 worker 加载，不进入启动器主进程。原有需要直接访问宿主 WPF 控件或同步渲染委托的接口不支持跨进程，需插件作者适配。

## 一、从界面导入和查看指南

1. 将 `.xcl`、`.dll`、`.exe` 或 `.xclplugin` 文件拖入启动器窗口；也可以点击常规侧栏「插件管理」，或从「设置 → 插件与扩展 → 插件管理…」进入，再点「导入插件」选择文件。插件管理是常规功能，无需解锁实验性功能，任何界面语言和简洁模式下均可使用。导入插件不要求先选择游戏版本。导入 DLL / EXE 时，请保留同目录的清单、签名和依赖文件。
2. 启动器会展示待导入文件并说明第三方来源及默认隔离方式。确认后才复制文件；权限审核与运行是后续步骤，导入本身不等于授予宿主 API 或管理员权限。
3. 插件复制到 `%APPDATA%\XCL2\Plugins\installed\<文件名（无扩展名）>\<原文件名>`。同名导入会显示「复制为副本」「替换」「取消」。副本有独立安装目录、配置与数据；替换停止旧实例后更新文件并保留配置与数据；取消不改变已有插件。DLL 的依赖 DLL 可以放在主 DLL 所在目录，不会被误扫为单独插件。
4. 导入后只刷新安装列表，不重启已有插件。旧版和零权限插件也显示「权限与运行方式」，核对申请、保留、新增、移除及无法确认的信息。新增权限默认不勾选，用户可主动选择所申请的可用权限。保存与所审查的内容指纹绑定，审核期间文件改变会要求重新检查，不把旧版本的批准用于新文件。只有主动勾选「保存后启用此插件」才提交本次插件的启动请求；否则保持禁用。依赖未初始化完成时先等待，不重启无关插件。
5. 在「设置 → 第三方插件 → 插件启动方式」选择「每次打开启动器时启动」（默认）或「只在导入时启动一次」，然后保存设置。第二种方式会记住成功启动过的文件，下次打开启动器和重新扫描时均不会自动再运行；新导入的文件在本次明确启用后运行一次。
6. 在「插件管理」点「一键打开查看插件开发指南」：指南作为 `EmbeddedResource` 编进启动器，点击时写入 `%APPDATA%\XCL2\Docs\PLUGIN_GUIDE.md` 并用系统关联程序打开。单文件打包也能打开，不依赖 exe 同目录另放 MD 文件。

### 运行方式与权限边界

DLL 与 EXE 均使用 AppContainer、只读运行副本、单进程限制及关闭即终止的 Job。插件不能直接继承启动器的句柄、环境或网络权限；DLL worker 在加载插件程序集前还会核对自身的 AppContainer 令牌。沙盒不可用、创建失败或身份校验失败时拒绝启动。历史普通用户/管理员运行设置已停用，必须重新审核当前内容，不能通过配置文件选择脱离沙盒。

权限按账户、游戏、下载、网络、文件、存档、设置、进程、界面与事件分类，可在授权窗口顶部搜索。普通读取、修改、敏感能力与禁止的代码执行分别标识。新增申请不默认批准；升级时仅预选仍需要的普通读取项，修改、网络、账户、文件和界面修改等必须重新确认。用户可只授权部分能力，未授权调用会被拒绝。

以下保留接口当前明确拒绝授权，声明这些权限不会绕过限制：

| 权限 | 当前限制 |
| --- | --- |
| `ui.components` | 不能把任意 WPF 控件、原生渲染对象或委托注入宿主 |
| `process.install`、`launch.modify` | 不能通过宿主在沙盒外执行安装程序或注入启动参数 |
| `downloads.intercept`、`providers.download`、`providers.loader` | 旧 URL、版本清单与加载器贡献链不能对所有后续请求保持隔离验证，因此在严格沙盒中停用 |
| `resources.install`、`files.instances.write`、`files.external.write` | 不能把 JAR、脚本、配置或其他内容写入沙盒外路径 |
| `instances.write`、`mods.write`、`java.select` | 不能改变宿主随后执行的实例、模组或 Java 程序 |

`launcher.launch` / `LaunchSelectedAsync` 始终拒绝，插件可选择实例并打开首页，由用户主动启动游戏。`projects.write` 仅允许受保护 broker 目录中的项目草稿；外部项目只读。`settings.write` 不能切换游戏隔离目录。长期授权或单次确认不能恢复上述被禁止能力。

`providers.mod` 仅支持查询浏览；`auth.provider` 可按逐项授权使用。插件网络 GET 通过专用宿主网络通道执行：不附带宿主凭据、不使用系统代理，连接（包括重定向）时检查 DNS 解析并固定公共地址，拒绝回环、私网、链路本地及保留地址。网络授权不授予插件进程直接联网能力。

插件可直接写入 `ctx.DataDirectory` 保存自己的缓存。宿主的项目工作副本、任务记录、变更审批与备份、安装暂存和导入背景保存在独立的受保护 broker 目录，不能由插件直接写入。首次启用新版策略会在旧实例停止后迁移已有 `.xcl2` 和 `projects` 数据，不覆盖已迁移内容，并保留旧数据。通过 Projects/Tasks/Changes API 访问这些内容，不依赖其物理存储位置。插件自有背景图片按已打开的文件句柄验证实际路径，并复制到受保护快照后交给界面加载。

## 二、DLL 插件：创建与构建

「插件管理 → 生成插件项目模板」可生成 `.csproj`、实现了接口的 `.cs` 和 `README.txt`。把项目里的 `<HintPath>` 改成当前宿主构建输出中的托管 `XCL2.dll` 路径（不能引用单文件发布的 EXE）；这个引用只在编译时使用，`<Private>false</Private>` 表示输出目录不复制启动器本体。

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0-windows10.0.19041.0</TargetFramework>
    <Nullable>enable</Nullable>
    <UseWPF>true</UseWPF>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="XCL2">
      <HintPath>C:\path\to\XCL2.dll</HintPath>
      <Private>false</Private>
    </Reference>
  </ItemGroup>
</Project>
```

在模板目录运行 `dotnet build -c Release`。产物通常位于 `bin/Release/net8.0-windows10.0.19041.0/<项目名>.dll`；将这个主 DLL 拖入启动器，确认提示后即安装。一个主 DLL 应有一个公共、非抽象、带公共无参构造函数的 `IPlugin` 实现类。如果需要其他 NuGet DLL，请把这些依赖复制到主 DLL 安装后的同名子目录。宿主程序集 `XCL2.dll` 不要作为插件依赖再次复制。

最小实现：

```csharp
using System.Windows.Controls;
using XCL2.App.Services.Plugins;

public sealed class ExamplePlugin : IPlugin
{
    public string Id => "example.demo";
    public string DisplayName => "演示插件";
    public string Version => "1.0.0";
    public string Description => "保存一次计数并写日志。";
    public string Author => "Example";
    private PluginContext? _context;

    public void Initialize(PluginContext ctx)
    {
        _context = ctx;
        int count = ctx.Config.Get("starts", 0);
        ctx.Config.Set("starts", count + 1);
        ctx.Log($"本插件累计启动 {count + 1} 次");
    }

    public void Shutdown()
    {
        _context?.Log("停止运行");
        _context = null;
    }

    // The launcher cannot host a UserControl created inside another process.
    // Use supported declarative registrations for a launcher-side settings surface.
    public UserControl? CreateSettingsPanel(PluginContext ctx) => null;
}
```

### `IPlugin` 完整接口

| 成员 / 函数 | 类型 / 入参 → 返回 | 约定 |
| --- | --- | --- |
| `Id` | `string` | 唯一且稳定的标识，用于配置文件和数据目录；建议 `作者.插件名`，发布后不要更改。 |
| `DisplayName` | `string` | 列表显示名称，可修改。 |
| `Version` | `string` | 展示版本号，建议 `1.0.0`。 |
| `Description` | `string` | 列表中的功能描述。 |
| `Author` | `string` | 作者名称；可返回空字符串。 |
| `Initialize(PluginContext ctx)` | `void` | 符合启动策略并完成进程身份握手后，在 DLL worker 的 STA 线程调用；保存上下文、挂接事件、启动任务。异常向宿主报告，不在启动器进程执行插件构造或初始化。 |
| `Shutdown()` | `void` | worker 正常停止时尽力调用，解除订阅并释放资源；强制停止、崩溃或系统结束进程时不保证执行。 |
| `CreateSettingsPanel(PluginContext ctx)` | `UserControl?` | 保留旧契约，任意 `UserControl` 不跨进程挂载到启动器。管理页显示已保存配置与支持的声明式注册内容；需要旧控件树的插件须修改接口。 |

`Initialize` 和 `Shutdown` 在同一轮扫描中最多各调用一次；点「重新扫描」会先关停上一轮，再重新启动符合设置的插件。插件停止由独立进程生命周期控制；清理失败不允许插件继续拥有有效宿主会话。仅导入运行一次模式下，后续启动不会调用该 DLL 的构造函数或 `Initialize`。

### `PluginContext` 常用公开成员

| 成员 | 类型 | 用法 |
| --- | --- | --- |
| `PluginContext(string pluginId, PluginConfigService config, string dataDirectory, Action<string> log)` | 构造函数 | 由宿主创建并传给 `Initialize`；一般不需要插件手动构造。 |
| `PluginId` | `string` | 原安装与 `IPlugin.Id` 相同；副本附加独立实例后缀。请用它作为实例级注册标识。 |
| `Config` | `PluginConfigService` | 当前插件的 JSON 设置入口。 |
| `DataDirectory` | `string` | 宿主提供的专属可写目录。具体路径取决于隔离方式，缓存文件写入这里，不要自行拼接启动器数据路径。 |
| `Log` | `Action<string>` | 调用 `ctx.Log("消息")` 将带插件 ID 前缀的文字写入启动器日志。 |
| `ApiVersion` | `Version` | 读取当前宿主 API 版本；接口是否可用同时取决于权限、运行模式和跨进程支持。 |
| `Ui` | `PluginUiService` | 原有弹窗、按钮、选项与面板入口。 |
| `Components` | `PluginComponentService` | 组件定位、增删、移动、替换和布局。 |
| `Runtime` | `PluginRuntimeService` | 游戏启动内核、头像渲染及实时模型渲染后端。 |
| `Permissions` | `PluginPermissionService` | 查询当前授权与能力快照。 |
| `Launcher` | `PluginLauncherService` | 账户、实例、Mod、下载、设置、环境的只读快照。 |
| `Control` | `PluginControlService` | 导航、窗口、外观、启动控制与设置补丁。 |
| `Management` | `PluginManagementService` | 实例、Mod、Java 和下载管理（API 2.2）。 |
| `Resources` | `PluginResourceService` | 游戏版本及社区资源查询与安装（API 2.2）。 |
| `Events` | `PluginEventService` | 业务事件订阅和受权限控制的干预。 |
| `Providers` | `PluginProviderService` | 注册下载、Mod、Loader 与登录来源。 |
| `Network` | `PluginNetworkService` | 受限网络 GET。 |
| `Messages` | `PluginMessageService` | 已声明依赖插件间的消息。 |
| `Preview` | `PluginPreviewService` | 原生 WinUI 预览卡片和外观。 |
| `Worlds` | `PluginWorldService` | 存档查询、修改和复制。 |
| `Stopping` | `CancellationToken` | 停止前取消，供后台任务响应。 |

### `PluginConfigService` 完整公开方法

配置由宿主按插件实例独立保存，worker 通过受校验的会话读写。文件系统隔离由 AppContainer 提供，不依赖配置文件名区分；不要绕过 `ctx.Config` 去猜测宿主配置路径。

| 方法 | 输入 → 输出 | 失败/保存行为 |
| --- | --- | --- |
| `Get<T>(string key, T fallback)` | 键及默认值 → `T` | 键不存在或反序列化失败时返回 `fallback`，不抛反序列化异常。 |
| `Set<T>(string key, T value)` | 键及可 JSON 序列化的值 → `void` | 覆盖键并同步重写配置文件；序列化或文件 IO 失败可能抛异常。 |
| `Remove(string key)` | 键 → `void` | 存在时删除并同步保存，不存在时不写文件。 |
| `Snapshot()` | 无参 → `IReadOnlyDictionary<string, JsonElement>` | 获取当前配置视图，用于管理页只读预览；调用者不要修改其中的 `JsonElement`。 |

例如：`var enabled = ctx.Config.Get("enabled", true); ctx.Config.Set("enabled", false); ctx.Config.Remove("old-key");`。配置的内部构造和保存函数由宿主调用，并不是对插件开放的公共 API。

### 配置面板与旧 `IPluginSettingsPanel` 契约

插件管理页显示宿主已注册的声明式选项与本插件配置快照。配置通过 `ctx.Config` 保存；不调用 worker 中的 `CreateSettingsPanel`，也不将插件自造的 `UserControl` 或 `Save()` 委托放进启动器执行。

旧接口 `IPluginSettingsPanel.Save()` 仅为旧源码保留类型兼容。依赖该接口的插件应迁移为受支持的声明式设置及回调；当前不提供普通用户或管理员运行模式，不能通过提升权限恢复这些接口。

## 三、EXE 插件：进程协议与限制

EXE 不实现 `IPlugin`，也不会把程序集加载进启动器进程。当前宿主已经实现 Protocol 1 双向命名管道：带 `plugin.json`、通过权限审核的 EXE 可以使用只读快照、事件、干预链、消息、Provider、配置/日志，以及声明式 UI 注册；没有完整清单的旧 EXE 也不得自动获得宿主权限或绕过默认沙盒；需按识别结果审核，并由作者为动态行为补充声明。

| 进程输入 / 生命周期 | 约定 |
| --- | --- |
| `XCL2_PLUGIN_DATA_DIR` | 该插件实例专属可写目录。 |
| `XCL2_PLUGIN_PIPE` | 本次启动专属命名管道。 |
| `XCL2_PLUGIN_SESSION_TOKEN` | 本次启动的随机握手令牌。 |
| `XCL2_PLUGIN_PROTOCOL_VERSION` | 当前为 `1`。 |
| 标准命令行参数 | 不附加插件专用参数；协议参数全部通过环境变量传递。 |
| 启动时机 | `EachLaunch` 每次启动/重扫运行；`OnceOnImport` 成功启动后记住状态。 |
| 关闭时机 | 退出、禁用、卸载、重新扫描时撤销注册并结束仍由宿主管理的 EXE 进程树。 |
| 身份校验 | 管道按当前用户与具体沙盒 SID 控制访问，并核验真实客户端 PID 与本次受托管进程一致；会话令牌不可跨进程复用。 |

Protocol 1 使用“4 字节小端长度 + UTF-8 JSON”帧。握手成功后，EXE 可以调用 `accounts.*`、`instances.*`、`mods.list`、`downloads.list`、`settings.snapshot`、`environment.snapshot`、`config.*`、`events.*`、`messages.*`、`providers.register`、安装工作区、登录 broker，以及 `ui.registerPage/registerDialog/registerButton/registerPanel/registerOption/registerSetting/registerBackground/registerInstanceAction` 等受权限控制的方法。多个事件/消息/弹窗订阅都返回独立 `registrationId`，可通过 `registrations.remove` 单独注销。

EXE UI 使用声明式 `text` / `button` 节点，不跨进程传 `FrameworkElement`。依赖真实 WPF 对象或同步进程内委托的 `PluginComponentService.Register`、头像/3D 渲染器和旧 `RegisterLaunchMiddleware` 不伪造跨进程等价物；`events.interceptLaunch` 在当前严格沙盒策略中不可用，不开放原始 JVM 参数注入。完整帧格式、方法表和限制见插件管理里的「EXE 插件协议」或内嵌 `PLUGIN_EXE_PROTOCOL.md`。

## 四、宿主侧管理 API（供启动器开发者）

以下 API 属于启动器内部集成入口；普通 DLL 插件只需实现第二节的接口。

| API | 参数 → 返回 | 说明 |
| --- | --- | --- |
| `new PluginManager(Action<string>? logSink = null)` | 日志回调 → `PluginManager` | 创建目录，初始化管理器。主窗口保留一个实例。 |
| `PluginManager.InstalledDirectory` | 属性 → `string` | 已安装插件根目录。 |
| `PluginManager.Plugins` | 属性 → `IReadOnlyList<LoadedPluginInfo>` | 最近一次扫描结果；用于渲染状态。 |
| `PluginManager.StartPolicy` | `PluginLaunchMode` 读写 | 扫描前设置为配置里的策略。`EachLaunch` 默认；`OnceOnImport` 只启动尚未成功启动过的文件。 |
| `PluginManager.InstallFromFile(string sourcePath)` | DLL / EXE / `.xcl` / `.xclplugin` 的绝对路径 → 已安装入口路径 | 校验格式并安装到插件子目录；XCL 包会先安全解包并验证包根 `plugin.json` 的入口；带清单的 DLL / EXE 会同时复制完整产物目录。同名冲突按重载语义处理；本函数本身不运行插件，调用方必须先确认用户意愿，随后调用 `ScanAndLoad()`。 |
| `PluginManager.ScanAndLoad()` | 无参 → `void` | 结束上轮、扫描插件、按策略启动、持久化状态。单个插件失败记录 `LoadError`，不阻断其他插件。 |
| `PluginManager.SetEnabled(string filePath, bool enabled)` | 安装路径及布尔值 → `void` | 立即持久化启用开关；再调用 `ScanAndLoad()` 才实际启动/停止。 |
| `PluginManager.ShutdownAll()` | 无参 → `void` | 撤销插件会话及注册、停止受托管独立进程；不在启动器内卸载第三方 DLL。 |
| `PluginTemplateGenerator.Generate(string targetDir, string pluginId, string displayName)` | 目录、插件 ID、显示名 → `void` | 在目标目录生成 .NET 8 WPF 插件项目及说明；目标目录应为空或不存在。 |

`LoadedPluginInfo` 向管理页公开的字段：`FilePath`（安装路径）、`Plugin`（旧版契约，进程外插件不向主进程提供真实插件对象）、`LoadError`（错误文本）、`Enabled`（用户开关）、`Context`（本轮宿主侧授权与注册上下文）、`IsExecutable`（是否 EXE）、`RunningProcess`（本轮 DLL worker 或 EXE 托管进程）、`ExecutionMode`（所选隔离／系统身份）、`RuntimeStatus`（握手与初始化状态）、`StartedOnce`（是否已成功启动）。`PluginLaunchMode` 的枚举值为 `EachLaunch` 与 `OnceOnImport`；保存位置是全局 `AppConfig.PluginLaunchMode`，插件运行记录保存在 `%APPDATA%\XCL2\Plugins\plugins-state.json`。旧版单纯布尔值的启用记录可以读取并升级。

**调用顺序示例**（提示确认由 UI 层负责）：

```csharp
manager.StartPolicy = config.PluginLaunchMode;
manager.InstallFromFile(selectedPluginPath);
manager.ScanAndLoad();
// 程序退出时：manager.ShutdownAll();
```

## 五、快捷启动指令

命令行 `-gui <页面名>` 仍受支持。新增简写与其使用同一份页面搜索索引；一次指定一个页面即可：

| 指令 | 打开的页面/面板 | 指令 | 打开的页面/面板 |
| --- | --- | --- | --- |
| `--home` | 首页 | `--versions` | 版本管理 |
| `--downloads` | 下载中心 | `--multiplayer` | 联机 |
| `--mods` | Mod 管理 | `--servers` | 服务端管理 |
| `--accounts` | 账户 | `--settings` | 设置 |
| `--logs` | 日志 | `--toolbox` | 百宝箱 |
| `--bedrock` | 基岩版启动 | `--about` | 鸣谢与帮助 |
| `--experimental` | 实验性功能 | `--ai` | AI 助手 |

例如 `XCL2.exe --settings`、`XCL2.exe --logs`。输入 `XCL2.exe -help` 可查看完整参数说明；命令行语法由 `CommandLineService.Parse(string[] args)` 解析，页面导航由主窗口在首帧显示后执行。

## 六、排查

- **DLL 显示加载失败**：确认是 .NET 8 WPF 类库，公共实现类有公共无参构造函数，引用了当前启动器程序集，依赖 DLL 与主 DLL 在同一子目录。管理页 `LoadError` 和启动器日志会提供具体异常。
- **没有再运行**：检查「设置 → 第三方插件」是否选了「只在导入时启动一次」。切回「每次打开启动器时启动」并保存，下次启动或手动重新扫描即可运行。
- **更改启用开关没立即生效**：管理页启用开关需点底部「保存」；「权限与运行方式」则在自身保存后立即生效。配置需有效的宿主会话和 `ui.basic` 授权。
- **打开指南失败**：确认系统为 `.md` 文件设置了关联程序，并检查 `%APPDATA%\XCL2\Docs` 是否可写。源码仓库中的 `PLUGIN_GUIDE.md` 也可以直接阅读。


## 七、开放 UI：弹窗、按钮、选项和面板

`ctx.Ui` 的历史类型与 API_REFERENCE.md 第 10 节保留供迁移参考。当前所有模式均为进程外运行：只有已实现的声明式注册和回调可用，任意 WPF 对象、工厂或同步委托不能直接传递。请以本版本 `permissions.snapshot` 与方法调用结果核对支持情况。

- `RegisterDialog` + `ShowDialogAsync`：用工厂注册自定义弹窗，接收参数，返回 true/false/null，可嵌套打开；宿主提供标题、关闭按钮和滚动区域。
- `RegisterButton`：注册异步按钮，支持执行中禁用、失败显示和日志。
- `RegisterOption`：注册开关、文本、数字、下拉选项，支持默认值、范围、校验和保存回调；自动使用当前插件配置文件。开关和下拉即时保存，文本和数字点击“应用”保存。
- `RegisterPanel`：旧契约可接受 WPF 内容工厂；当前需改用跨进程声明式面板，不能把 worker 的 WPF 对象挂载到宿主。
- `ShowMessageAsync` / `ConfirmAsync`：直接使用宿主提示、确认弹窗。
- `SubscribeDialogs`：获取 Overlay 弹窗打开/关闭通知，不改写宿主确认流程。
- `RunOnUiAsync`：只安排当前进程的 UI 操作，不获得宿主控件或 Dispatcher；后台任务使用 `ctx.Stopping` 响应停止。

受支持的按钮、选项和声明式面板默认显示在自己的插件配置页。可通过 `Target` 指定加载器选择、插件管理、多加载器安装、创建服务端、实验性功能等目标；不能通过目标标识获取宿主控件对象。注册 UI 并不自动实现新的 Minecraft 加载器安装流程；业务操作由插件回调实现。

注册返回的 `IDisposable` 可提前注销；若不保存返回值，宿主也会在停止、重载和初始化失败时清理注册项。宿主先取消令牌、关闭插件弹窗并移除 UI，再调用 `Shutdown()`；Shutdown 中仍可保存配置与写日志，不要重新注册 UI。

“生成插件项目模板”已同步包含文本选项、插件弹窗、配置页按钮及加载器选择弹窗按钮示例。模板引用当前构建输出的托管 `XCL2.dll`，不把宿主程序集复制进插件目录。


## 八、历史兼容参考：管理操作与组件扩展（API 1.2）

以下旧组件、渲染器及同步启动中间件示例依赖进程内执行，当前 worker 模式不开放。保留这些源码说明便于作者识别需要改写的调用，并非可通过管理员授权启用的功能。

### 插件管理

所有现有插件管理入口共用同一列表。每行新增独立的「选择」框和「删除」按钮；工具栏支持全选、启用所选、禁用所选和删除所选。启用/禁用先暂存，点击底部「保存」落盘并重新加载；「取消」丢弃未保存的开关变更。删除有一次确认，确认后立即停止并删除安装文件，不受底部「取消」影响。禁用、加载失败、DLL、EXE 均可选择和删除。

删除独立插件会删除整个安装子目录（含依赖），旧版根目录安装只删除对应入口文件。配置和 data 目录保留，避免丢失用户内容。批量删除逐项执行并报告失败，失败项仍可重试；文件占用导致残留时会明确提示。EXE 停止失败时不删除其文件。

同名导入有三个实际按钮：

- **复制为副本**：分配 `名称-copy-N` 安装目录，保留主二进制原名；安装清单记录独立实例后缀。同一 DLL 的 `IPlugin.Id` 不需要改写，宿主传入的 `ctx.PluginId` 带后缀，配置、数据、UI 注册与原件隔离。若原安装有独立依赖目录，会复制现有依赖，再写入本次导入的主文件。插件自行使用硬编码全局路径或单例资源的行为仍需插件作者处理。
- **替换**：先在暂存目录准备文件，再停止旧实例并交换安装目录；保留原配置、数据及已有依赖。成功替换重置运行记录，因此「只在导入时启动一次」也会运行新版本。导入按钮和拖拽共用流程。
- **取消**：不复制文件、不停止原实例、不改变状态。

插件从独立运行副本启动；DLL 只在 worker 进程中加载。沙盒运行副本为只读，持久缓存应写入 `ctx.DataDirectory`；退出时按进程边界回收。运行副本清理失败会记录，不修改原安装目录来伪装隔离。

新增服务接口：

| 接口 | 行为 |
| --- | --- |
| `FindInstallConflict(sourcePath)` | 返回冲突安装目录或旧版入口，无冲突返回 null。 |
| `InstallFromFile(sourcePath, PluginInstallConflictAction)` | Copy / Replace / Cancel；取消冲突返回 null，成功返回入口路径。 |
| `SetEnabled(IEnumerable<string>, bool)` | 批量保存启用状态；调用 `ScanAndLoad()` 应用生命周期。 |
| `Uninstall(IEnumerable<string>)` | 返回逐项 `PluginOperationResult(FilePath, Success, Error)`；成功但有清理残留时 Error 是提示。 |
| `Changed` | 扫描、删除后通知列表更新。 |

原有单参数 `InstallFromFile` 与单文件 `SetEnabled` 保留；有重名选择需求的调用方应改用新重载。

### 任意视图的组件定位与布局

`ctx.Components.Register(PluginComponentDefinition)` 返回可撤销的 `IDisposable`。停止插件、初始化失败或删除插件时，宿主自动撤回注册的组件操作。原 `ctx.Ui` 固定扩展区 API 保持兼容。

| 字段 | 含义 |
| --- | --- |
| `Id` | 当前插件内唯一的注册 ID。 |
| `Target` | `view:MainWindow`、`view:SettingsPage`、`dialog:PluginManagerDialog` 等实际类名。 |
| `Action` | Add、Move、Remove、Replace、Configure。 |
| `Selector` | 被操作控件的唯一 Name，或 Inspect 返回的 `$root/0/1` 路径。Add 不需要。 |
| `Parent` | Add/Move 目标容器的选择器。 |
| `Index` | 插入 Panel 的位置，-1 表示末尾。 |
| `Order` | 小值先执行；同值按插件实例 ID、注册 ID 排序。 |
| `CreateContent` | Add/Replace 必填，`Func<PluginUiContext, FrameworkElement>`；每次返回全新控件。 |
| `Layout` | Grid 行列和跨度、Canvas 四边坐标、宽高、Margin、水平/垂直对齐、ZIndex、Dock。未指定值保持现状。 |

先在视图打开后用 `ctx.Components.Inspect("view:MainWindow")` 查看路径、Name、类型、父路径和实际尺寸。优先使用稳定的 Name；匿名路径依赖当前组件树顺序。名称重复或不存在会记录错误，不会猜测目标。当前支持对 Panel、Decorator、ContentControl 中的子组件作结构操作；ItemsSource 生成的列表条目等应修改数据源或替换其外层宿主。根视图本身不能删除或移动，可操作根视图的内容组件。动态重新生成的控件可调用 `ctx.Components.Refresh()` 重新应用注册。

示例：向主窗口添加精确坐标的画布及按钮，并移动现有组件：

```csharp
ctx.Components.Register(new PluginComponentDefinition
{
    Id = "canvas", Target = "view:MainWindow", Action = PluginComponentAction.Add,
    Parent = "AppBodyGrid", Order = 0,
    CreateContent = _ => new System.Windows.Controls.Canvas { Name = "MyPluginCanvas" },
    Layout = new PluginComponentLayout { Row = 0, Column = 1, ZIndex = 10 }
});
ctx.Components.Register(new PluginComponentDefinition
{
    Id = "button", Target = "view:MainWindow", Action = PluginComponentAction.Add,
    Parent = "MyPluginCanvas", Order = 1,
    CreateContent = _ => new System.Windows.Controls.Button { Content = "自定义按钮" },
    Layout = new PluginComponentLayout { Left = 120, Top = 64, Width = 140, Height = 40 }
});
ctx.Components.Register(new PluginComponentDefinition
{
    Id = "move-title", Target = "view:MainWindow", Action = PluginComponentAction.Configure,
    Selector = "TitleBarText", Layout = new PluginComponentLayout { Margin = new System.Windows.Thickness(20, 0, 0, 0) }
});
```

Remove 使用 Selector 指定组件；Move 额外指定 Parent、Index 和 Layout；Replace 额外提供 CreateContent，默认继承旧控件的布局再应用显式 Layout。多插件修改依序应用、逆序撤回；控件工厂错误会记录日志并回滚当前操作。新控件的计时器、外部订阅及原生渲染资源仍由插件响应 Unloaded / Stopping 释放。

### 渲染器与启动内核

以下是旧版进程内替换契约，当前进程外插件不能注册这些委托：

- `ctx.Runtime.RegisterLaunchMiddleware(id, middleware, order)` 已接入 `LauncherService.Launch`。回调收到 `PluginLaunchRequest`（Plugin、Options）和 `next()`。可修改选项后调用 next，也可完全接管 Java 游戏进程创建并返回 `GameProcessInfo`。每个回调最多调用一次 next，避免重复启动。异常记录后传播，不自动重启另一套内核。回调必须同步完成，不得保留 next 在后台调用。替换内核负责自己创建的进程、输出接管和异常清理。导出启动脚本和基岩版启动流程仍使用原有实现。
- `ctx.Runtime.RegisterAvatarRenderer(id, renderer, order)` 已接入 `SkinAvatarRenderService.RenderFaceAvatar`。回调收到皮肤 PNG 字节、尺寸、帽子层选项和 next，可返回自定义 PNG。渲染器失败或未返回 PNG 签名时记录日志并回退后续渲染器。回调可能来自后台线程，不要直接操作 UI。
- 整块 UI/3D 渲染区域可用 Components 的 Replace 替换。例如 `dialog:SkinModelViewerDialog` 的 `ModelViewport`，可换成插件自己的 WPF 控件或原生图形宿主。替换后插件须实现自己的交互、数据更新和资源释放；旧控件的私有事件处理不会自动转移给新控件。

```csharp
ctx.Runtime.RegisterLaunchMiddleware("custom-launch", (request, next) =>
{
    request.Plugin.Log("自定义启动前处理");
    return next(); // 或返回由自有内核创建的 GameProcessInfo
});
ctx.Runtime.RegisterAvatarRenderer("custom-avatar", (request, next) =>
{
    return next(); // 改为返回自有渲染器生成的 PNG 字节即可接管
});
```

原件和副本分别注册，各自停止时只注销自己的扩展。正在执行的同步回调不会被强制中断，后台工作应响应 `ctx.Stopping`。

这里的「内核」是启动器的游戏启动实现，「渲染」包括头像生成和可替换视图宿主；不等于运行时替换 .NET/WPF 底层渲染引擎，也不自动修改 Minecraft JVM 内部渲染器。后者需要对应的游戏模组或原生后端实现。

### API 1.3：全视图绝对定位

Add / Move 的 `Parent = "$overlay"` 会为该视图自动建立覆盖客户内容区域的 Canvas。
`Left/Top/Right/Bottom` 均为该视图内的 DIP，不再依赖原控件所在 Grid 行列或 StackPanel 的排列。
画布空白区域不拦截输入；卸载插件会移回原控件，并撤掉画布及临时宿主。

```csharp
ctx.Components.Register(new PluginComponentDefinition
{
    Id = "move-title-anywhere", Target = "view:MainWindow",
    Action = PluginComponentAction.Move, Selector = "TitleBarText", Parent = "$overlay",
    Layout = new PluginComponentLayout
    {
        Left = 140, Top = 70, Width = 300, Height = 40,
        Margin = new System.Windows.Thickness(0), ZIndex = 20
    }
});
ctx.Components.Register(new PluginComponentDefinition
{
    Id = "new-widget", Target = "view:MainWindow", Action = PluginComponentAction.Add,
    Parent = "$overlay", Order = 10,
    Layout = new PluginComponentLayout { Right = 24, Bottom = 24, Width = 160, Height = 44 },
    CreateContent = _ => new System.Windows.Controls.Button { Content = "我的组件" }
});
```

删除使用 `Action = Remove` 和 `Selector`；替换使用 `Action = Replace` 和 `CreateContent`。
`Configure` 还可控制 Min/MaxWidth、Min/MaxHeight、Opacity、Visibility、IsHitTestVisible、
ClipToBounds、RenderTransform 和 RenderTransformOrigin。Inspect 增加 X、Y（相对于目标视图）及 ZIndex。
自定义布局可以保存在插件 Config 中，再据此注册上述操作；返回的句柄 Dispose 后即可撤销并重新注册。

### API 1.3：实时模型渲染后端

`ctx.Runtime.RegisterSkinModelRenderer(id, factory, order)` 已接入皮肤纸娃娃的 `ModelRenderHost`。
该接口替换整个渲染控件，可使用 WPF、D3DImage 或插件自行实现的原生图形宿主。
工厂收到 `PluginSkinModelRenderRequest(Plugin, Skin, SlimModel, Username)`；不传递账户令牌。
工厂及后端方法均在 UI 线程调用，每个打开的预览独立创建实例。

```csharp
ctx.Runtime.RegisterSkinModelRenderer("custom-engine", request => new MyRenderer(request), order: -10);
```

`MyRenderer` 实现 `IPluginSkinModelRenderer`：

| 成员 | 责任 |
| --- | --- |
| `FrameworkElement View` | 未挂载的新控件；自行实现旋转、缩放等交互。 |
| `SetSkin(BitmapSource, bool slimModel)` | 接收初始皮肤及在线皮肤加载后的原始贴图更新。 |
| `SetMotion(string)` | idle / walk / attack / hurt / sprint；状态变化时调用。 |
| `RenderFrame(TimeSpan elapsed)` | 每帧经过时间，独立渲染循环可留空。 |
| `Dispose()` | 释放 GPU、原生窗口、订阅和后台任务；应可重复安全调用。 |

小 Order 优先；工厂失败后尝试下一个后端，全部不可用则使用内置 WPF 3D。
运行中的后端异常会释放并回退内置渲染。禁用、删除或重新加载插件会刷新已打开的预览；
视图卸载时释放后端。启动内核仍使用 RegisterLaunchMiddleware，可完全接管进程创建。
这里开放的是启动器的组件、启动实现与渲染宿主；Minecraft 游戏内部的渲染器仍需游戏模组实现。

### API 1.4–1.9 能力索引

这些能力在 1.4–1.9 阶段引入；当前宿主 API 为 2.2。1.4–1.9 继续保留前述 UI/组件/渲染接口，并新增：清单、依赖与逐项授权；只读业务快照和生命周期/账户/实例/下载/Mod 事件；启动、下载与实例创建拦截；下载/Mod/Loader/登录提供者；受限网络与安装工作区；导航页、实例右键动作、设置项、背景和插件消息；EXE 双向命名管道协议及结构化命令行结果。

历史宿主内部保留的组件与渲染接线不代表跨进程开放。导航、设置、背景、实例动作、事件和 Provider 需经过对应远程接口、会话身份和逐项授权；不支持的进程内委托应由作者改写，不能通过提升权限恢复。

### 本次交付状态

已做源码级并集、注册链、XAML/XML 与事件处理器静态检查。当前交付环境没有 .NET SDK，因此未执行 Windows/net8.0-windows 实际编译或运行测试。

## 升级到 API 2.0 与签名包

插件管理中的“升级插件”支持复制旧二进制迁移清单，或从 .csproj / 源码 ZIP 在临时副本中尝试编译。编译参数提供 `Xcl2HostPath` 指向当前宿主管理程序集；项目应使用 `<HintPath>$(Xcl2HostPath)</HintPath>`。它不会自动改写任意旧接口调用。

用户会先看到升级说明、备份范围、本地编译行为及权限识别限制。全部插件文件、配置、数据和启用状态先备份并校验，再生成待审查升级包；安装需另行确认，安装后默认禁用。备份暂停的插件保持停止，不自动重新启动无关插件；可在管理页逐项“启动 / 重载”。源码不会发送给远程 AI。本地 `dotnet build` 以启动器当前身份在插件沙盒外执行，依赖恢复可能联网，MSBuild 自定义目标可能执行代码及访问文件；插件默认沙盒运行不代表编译也经过沙盒隔离。

新版包使用 schemaVersion 2 与 ECDSA 完整性签名；API 下限至少为 2.0，同时保留作者声明的更高下限与上限，不能通过清单迁移掩盖不兼容范围；迁移签名来自本机临时密钥，不代表原作者身份。请保留迁移报告并重新核对权限和运行兼容性。备份管理与恢复入口位于插件管理页。新版备份布局为 schemaVersion 3，包含受保护 broker 目录中的项目草稿、任务步骤、变更记录和迁移标记，以及沙盒持久数据；不包含临时文件或运行副本。恢复旧版备份时，会保留其未记录的 broker／沙盒数据。备份与恢复校验在后台进行；取消发生在提交前，已经开始的目录交换必须整体完成或回滚。恢复失败且回滚不完整时保留两份恢复目录并显示位置，不删除唯一副本。升级包还绑定生成预览时的 SHA-256；包文件被修改后必须重新生成并审核。

权限取自新源码或编译产物的 `plugin.json`，并补入入口与配套依赖中可识别的宿主 API 调用，包括 .NET EXE 的同名 DLL。源码没有清单时，不继承旧安装的权限列表；不会统一补入 `ui.basic`、`ui.components`。报告分别列出作者声明、扫描结果和最终申请列表。原生代码、反射、动态管道请求、缺失依赖及无法判断的配置界面会提示“可能有权限不准问题”；请作者在清单中明确补充真实需求。静态扫描不执行插件，也不能推断任意动态行为。

安装完成后，点右上角“权限与运行方式”复核当前安装内容。仅预选仍然申请且旧版本已批准的普通读取权限；修改、网络、文件、账户等敏感授权须重新确认，移除不再申请的项，新增权限由用户选择。保存时再次校验内容指纹；插件文件在窗口打开后变化会拒绝套用旧批准。升级后默认禁用，只允许沙盒运行；旧管理员或普通用户进程授权已停用。保存授权默认保持禁用；只有主动勾选“保存后启用此插件”才请求启动本项。可以只批准部分权限后明确选择有限能力运行，未获授权的实际调用会被拒绝。

生成完成后可使用两个独立的导出入口：

| 入口 | 选项 | 内容与限制 |
| --- | --- | --- |
| 导出插件 | XCL（`.xcl`，也兼容 `.xclplugin`） | 完整入口、清单、依赖、迁移报告和签名。 |
| 导出插件 | DLL / EXE | 按真实入口类型导出到新文件夹，保留配套文件；DLL 与 EXE 管道插件不能仅通过改扩展名转换。 |
| 导出源码 | 文件夹 / ZIP | 本次编译使用的源码副本、更新后的 `plugin.json`、迁移报告和重新构建说明；排除 `bin`、`obj` 等构建缓存。 |

本次未导入源码时，“导出源码”不可用并说明原因，不会把二进制伪装成源码。导出不覆盖已有文件。关闭升级弹窗时清理临时副本，已导出的文件保留；如需源码，请在关闭前导出。源码再次编译后必须重新生成签名，不能复用旧签名。

内置界面预览与存档 API、DLL 用法、EXE 管道方法详见 API_REFERENCE 与 PLUGIN_EXE_PROTOCOL 的 API 2.0 章节。


> 兼容性说明：本指南后续历史 API 契约仅描述类型和原有用途。以当前跨进程支持及 `permissions.snapshot` 为准；任意控件树、渲染器和同步旧中间件不会在主进程执行。

## API 2.1 开发中心与控制接口

“设置 → 第三方插件 → API 开发中心 / 样例”提供七个内置专题，支持离线阅读与单独导出；插件管理中的 API 按钮也进入同一页面。生成模板现在包含 Examples.cs 及全部专题文档。

模板权限应只声明实际调用所需能力。旧模板若申请 ui.components 并直接操作 WPF 控件树，需要改为支持的声明式注册；不能靠勾选权限恢复该跨进程不支持的行为。想使用窗口控制、启动控制、设置写入时，再分别声明 ui.window、launcher.control、settings.write，并请用户在插件管理授权。只使用控制接口可声明 minApiVersion 为 2.1；使用本次业务操作接口时声明 2.2。

`ctx.Control` 可控制已有页面、账户和实例选择、取消待启动请求、窗口标题与布局、主题和透明度等；不能发起沙盒外游戏启动。它与已有 Components、Ui、Preview、Providers、Events 接口组合，实现更完整的启动器定制。API 参数和权限详见 API_LAUNCHER_CONTROL.md。

耗时回调可将等待延长至 3600 秒；默认三秒。不要在 UI 上同步等待长任务，取消令牌应一路传递。撤销权限只影响后续调用，已保存的设置不会自动回退。


## API 2.2：自己的启动台与资源工作流

当前模板的 `minApiVersion` 为 2.4，默认只声明 ui.basic、ui.navigation。`Examples.cs` 默认不参与编译，启用时添加 `-p:Xcl2IncludeExamples=true` 并声明、审核相应权限。它包含声明式 `LauncherExamples.RegisterDashboard(ctx)`：在插件 Initialize 中调用前，添加并授权注释要求的 instances.read、downloads.read、launcher.control，即可注册查看实例和下载数量、导航至首页或下载页的页面。游戏启动由用户在启动器中主动执行。页面由宿主绘制，回调留在插件工作进程；额外业务调用不会自动执行。完整兼容范围及旧 WPF 接口迁移方式见 `PLUGIN_ISOLATED_API.md`。

社区资源查询使用 `ctx.Resources.GetSourcesAsync → SearchAsync → GetFilesAsync`。`RepairInstanceAsync`、`InstallAsync` 与版本安装接口保留签名供旧插件识别，严格沙盒下拒绝调用。插件可导航至启动器内置下载页，由用户自行选择受信任来源；不能通过插件 Mod 来源按钮把 JAR 安装到沙盒外。

能力矩阵、所有新方法的 DLL / EXE 对照、字段、权限及错误边界见 `API_LAUNCHER_COMPOSITION.md`。插件 Mod 来源已放入社区资源“来源”下拉列表的插件分组，来源可用性仍取决于插件是否运行及授权是否保留。
