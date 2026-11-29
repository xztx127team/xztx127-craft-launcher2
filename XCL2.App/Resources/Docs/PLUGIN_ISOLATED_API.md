# 独立进程插件 API 兼容范围

DLL 插件在工作进程中执行 `IPlugin.Initialize`。宿主 API 使用经过身份验证的命名管道，请求由启动器按当前权限处理；工作进程不会因调用旧 API 而加载另一个本地宿主、建立只在自身有效的界面注册，或自行读取启动器的项目和任务数据。注册返回的 `IDisposable` 会注销宿主注册和本地回调，插件停止时也会清理。

DLL 与 EXE 只支持严格 AppContainer 沙盒。旧用户进程和管理员进程设置已停用，旧授权需要重新审核。升级时普通读取权限可预选保留，写入和敏感能力必须重新确认。

| 服务 | 独立进程支持 | 约束 |
| --- | --- | --- |
| Config / Permissions / Launcher / Control | 配置、权限查询、业务快照、导航、账户/实例选择和取消启动通过管道 | launcher.launch 始终拒绝；不能修改隔离目录、Java、JVM 参数或环境 |
| Management | 目录、实例/模组/Java 查询、下载任务控制 | 实例修改、模组切换、Java 选择与文件补全不可用 |
| Resources | 来源、资源搜索/文件列表、游戏版本查询 | resources.install 不可授权；不能写入沙盒外游戏目录 |
| Worlds | 列表、详情、编辑字段、修改、生成副本 | 沿用存档访问权限及宿主存档检查 |
| Preview | 注册/更新卡片、外观覆盖 | 受新界面配置及权限限制 |
| Network | `GetTextAsync` | 经宿主处理，受 network 权限、响应和消息大小限制；逐连接校验公共地址，拒绝私网、回环、重定向绕过及 DNS 重绑定，不提供宿主凭据 |
| Messages | 插件列表、发送、订阅 | 仍有通道和权限检查 |
| Events | 生命周期及业务事件订阅、实例创建校验 | `launch.modify` 与 `downloads.intercept` 当前不可用；受支持回调在工作进程执行，返回计划仍由宿主校验 |
| Providers | 模组查询、登录提供者 | 模组来源仅可浏览；不能安装其可执行内容。下载镜像/版本清单及加载器来源停用；请求网络使用 `Network` |
| 安装工作区 | 保留旧接口名称供迁移 | 所需安装/文件写入权限不可授予，不会运行宿主权限安装器 |
| 登录代理 | `AuthorizeAsync` | 账户登录和用户确认在宿主完成；插件只拿临时票据 |
| Projects | 全部 27 个工作台接口 | 外部项目只读；插件草稿由受保护 broker 保存，写入范围限定在其 projects 子目录 |
| Tasks | 全部 33 个工作台接口 | 存储和修订号归宿主，任务与审批备份放在插件不可直接写入的 broker 目录 |
| Changes | 全部 10 个工作台接口 | 仅可修改和回滚 broker 内插件草稿；外部项目不能覆盖可执行文件或启动配置，审批不能放宽此边界 |
| Queries | 全部 39 个工作台接口 | 查询参数和取消令牌分开传递 |
| Ui | 按钮、基础选项/设置、实例动作、背景、导入背景、弹窗通知、消息和确认框 | 回调留在工作进程；选项使用内置类型、候选值和范围检查 |

## 需要迁移的旧界面 API

以下调用返回明确的 `PluginOperationException`，`Code = "UnsupportedAcrossProcess"`，不会登记一个启动器看不到的工作进程 UI：

- `RunOnUiAsync`，以及传入 `CreateContent` 的 `RegisterPanel`、`RegisterDialog`、`RegisterNavigationPage`。
- 带自定义 `Validate` 或 `OnChanged` 委托的旧选项/设置。可以改用内置检查并通过 `Config` 读取值，或提供提交按钮。
- `Components` 控件树查看/修改/刷新，以及 `Runtime` 启动内核、头像、渲染委托注册。
- 任何尚未适配、要求直接访问宿主内部对象的接口。

旧 `IPlugin` 二进制入口仍可加载，但依赖上述能力的插件需要修改代码；这不是完整的旧 WPF 插件二进制兼容承诺。`IPlugin.CreateSettingsPanel` 返回的 WPF 控件不能显示在另一个进程中，设置应通过声明式注册或选项 API 提供。

## 声明式面板、弹窗和页面

`RegisterDeclarativePanel`、`RegisterDeclarativeDialog`、`RegisterDeclarativePage` 接收 `PluginDeclarativeUiNode` 列表。每项是文字，或有工作进程回调的文字按钮。宿主只接收文字、排列参数和不透明回调 ID，不接收程序集、控件、XAML 或序列化委托。

```csharp
context.Ui.RegisterDeclarativePanel("status", new[]
{
    new PluginDeclarativeUiNode("这个面板由启动器绘制。"),
    new PluginDeclarativeUiNode("查看实例数量", async ct =>
    {
        var count = await context.Queries.GetInstanceCount(ct);
        await context.Ui.ShowMessageAsync("实例", $"当前有 {count} 个实例。");
    })
});

context.Ui.RegisterOption(new PluginOptionDefinition
{
    Id = "enabled", Title = "启用功能", Kind = PluginOptionKind.Toggle
    // 未指定默认值时使用 false，不会把 null 传入布尔选项。
});
```

每份内容最多 64 项，每项文字最多 16384 字符；还需满足管道消息上限。取消和断链会停止等待，调用者不得在不确定宿主是否已完成写入时自动重试修改操作。

## 验证边界

`Tests/PluginSecurity` 直接编译实际策略代码，覆盖升级授权、内容指纹、路径链接、参数和环境边界、受限权限、公共 IP 与主机分类。Windows 上直接运行构建生成的 `PluginSecurity.exe --windows-integration` 可验证实际 AppContainer 的外部文件、broker 文件、子进程及回环网络拒绝；非 Windows 环境只运行平台无关策略检查。Windows 原生隔离和 WPF 页面显示仍需在 Windows 上实际验证，源码检查不能证明这些平台行为。
