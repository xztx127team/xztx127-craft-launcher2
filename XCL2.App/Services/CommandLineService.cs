using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace XCL2.App.Services;

/// <summary>
/// 启动器命令行参数解析。
///
/// 支持的参数：
///   -help                                查看帮助并退出
///   -r --账户名 &lt;name&gt; --实例名称 &lt;name&gt;    用指定账户 + 指定实例（版本）直接启动游戏
///   -gui &lt;页面名&gt;                         启动后跳转到对应页面（复用现有的页面搜索关键字表）
///   --d --版本 &lt;mcVersion&gt; --加载器 &lt;loader&gt; 打开下载中心；--版本 留空时会弹出下载页面让用户自行选择，
///                                          填写时会自动跳到下载中心并按版本号筛选好，--加载器可选
///
/// 参数之间不区分大小写，"--参数 值" 和 "--参数=值" 两种写法都支持，方便脚本调用。
/// 新增 --debug、--play、--open、页面快捷方式、窗口尺寸、会话内存与减弱动效；
/// 以单遍消费方式保留参数值，不对值中的选项字样再次扫描。尚未接入的旧进阶项明确报错，不接受无效果的设置。
/// 只做“解析”，不做任何跳转/启动的具体动作——具体动作由 App.xaml.cs / MainWindow 消费本类结果后执行，
/// 这样解析逻辑本身可以脱离 WPF 独立测试。
/// </summary>
public static class CommandLineService
{
    public sealed class ParsedArgs
    {
        /// <summary>命中 -help，只需要打印帮助然后退出，不需要往下走任何其它逻辑。</summary>
        public bool ShowHelp;
        /// <summary>--debug：仅本次会话开放启动器调试面板和 F3 组合键，不额外创建控制台。</summary>
        public bool DebugMode;
        /// <summary>--debug-panel：同时启用调试模式，在首帧后打开信息面板。</summary>
        public bool ShowDebugPanel;
        /// <summary>错误由入口统一展示；有错误时不得执行启动、清理等命令行动作。</summary>
        public List<string> Diagnostics { get; } = new();
        public bool HasErrors => Diagnostics.Count != 0;

        /// <summary>命中 -r，需要用指定账户+实例直接启动游戏。</summary>
        public bool LaunchGame;
        /// <summary>--play 可省略账户名，使用当前选中的账户；旧 -r 不使用此默认行为。</summary>
        public bool UseSelectedAccount;
        public string? AccountName;
        public string? InstanceName;
        public string? ResultFile;
        public bool ListInstances;
        public bool ListAccounts;

        /// <summary>命中 -gui &lt;page&gt;，需要跳转到的页面名（原样传入，交给 MainWindow 的页面关键字表去匹配）。</summary>
        public string? GuiPage;

        /// <summary>命中 --d，需要打开下载中心；Version 为空时弹出下载页面让用户手动选。</summary>
        public bool OpenDownload;
        public string? DownloadVersion;
        public string? DownloadLoader;

        /// <summary>用户显式输入 -l；先重启一次，再转换成隐藏的 --guest-session。</summary>
        public bool GuestModeRelaunchRequested;
        /// <summary>隐藏参数：当前该进程就是一次性访客会话，不再二次重启。</summary>
        public bool EnterGuestMode;

        /// <summary>隐藏参数 --preview-session：仅由 MainWindow.RequestPreviewModeRestart 生成的重启
        /// 进程带上，标记"这次启动只用来展示新界面预览"。跟 --guest-session 同一套模式：磁盘配置
        /// 永远不记录该状态，只影响当次进程——正常双击启动、或者用户在预览里点"关闭预览"触发的
        /// 下一次重启都不会再带该参数，从而回到原有默认界面，不会重新进入/停留在预览里。</summary>
        public bool EnterPreviewMode;
        /// <summary>隐藏参数：开机 Run 项启动，用来应用“弹出/最小化/托盘”行为。</summary>
        public bool StartedByAutoStart;
        /// <summary>隐藏参数：重启接力时等待旧进程 PID 退出，避免误撞多开检测。</summary>
        public int WaitForPid;

        /// <summary>--skip-update-check：仅本次跳过启动器自动更新检查。</summary>
        public bool SkipUpdateCheck;
        /// <summary>仅本次会话的启动器窗口尺寸。</summary>
        public int? WindowWidth;
        public int? WindowHeight;
        /// <summary>--reduced-motion：仅本次关闭界面动效。</summary>
        public bool DisableAnimations;
        public bool DebugAprilFools;
        public string? HolidayPreview;
        /// <summary>游戏启动时使用的显式 Java 路径；不存在时报告错误。</summary>
        public string? JavaPathOverride;
        public int? MinMemoryMb;
        public int? MaxMemoryMb;
        /// <summary>用户明确指定的本次 JVM 参数；在保存的高级参数之后追加。</summary>
        public string? ExtraJvmArgs;
        public string? ExtraGameArgs;
        public string? AutoJoinServer;
        public bool LaunchFullscreen;

        // Retained CLR fields for already compiled callers. Unsupported switches report diagnostics and never set these fields.
        [Obsolete("Unsupported CLI option; parsing reports an error.")]
        public bool CheckUpdateOnly, ForceOffline, ForcePortable, DisableTray, StartMinimized, StartMaximized,
            ResetWindowLayout, SafeMode, ShowDebugConsole, ClearCacheOnStart, DisableSingleInstance, DisableGpuAcceleration, VerboseLogging;
        [Obsolete("Unsupported CLI option; parsing reports an error.")]
        public string? LanguageOverride, ThemeOverride, ConfigPathOverride, InstanceDirOverride, ExportLogsPath;
        [Obsolete("Unsupported CLI option; parsing reports an error.")]
        public int? UiZoomPercent;

        /// <summary>隐藏参数 --just-updated：只由 UpdateCheckService 生成的重启脚本自动带上，
        /// 标记\"这次启动是自动更新流程重启回来的那一次\"，不写进帮助文本、也不建议用户手动使用。
        /// MainWindow 首帧后据此决定是否弹出「这次更新了什么」的内嵌变更日志弹窗，见
        /// MainWindow.ApplyStartupArgs 和 AppConfig.ShowUpdateChangelogPopup。</summary>
        public bool JustUpdated;

        /// <summary>是否解析出了任何一个需要 MainWindow 首帧后处理的有效动作。</summary>
        public bool HasAnyAction => ShowHelp || ShowDebugPanel || LaunchGame || ListInstances || ListAccounts || GuiPage != null || OpenDownload || EnterGuestMode ||
            EnterPreviewMode || StartedByAutoStart || JustUpdated;
    }

    public const string HelpText = """
XCL2 启动器 · 命令行帮助

常用启动参数：
  --help / -help / -h                  显示帮助并退出
  --debug                             开启调试模式；F3 显示/隐藏实时调试面板
  --debug --help                      查看调试面板和全部 F3 组合键
  --debug-panel                       开启调试模式并直接显示面板，无需再按 F3
  --play <实例名>                     启动指定实例，默认使用当前选中的账户
  --account <账户名>                  与 --play 配合选择账户；名称含空格时加引号
  --open <页面名>                     打开指定页面，例如 设置、下载中心、日志、百宝箱
  --settings / --downloads / --logs   直接打开设置 / 下载中心 / 日志
  --home / --instances               直接打开首页 / 版本管理
  --accounts / --mods / --worlds      打开账户 / 模组 / 存档
  --plugins / --ai / --toolbox        打开插件 / AI 助手 / 百宝箱
  --servers / --multiplayer          打开服务端管理 / 联机
  --bedrock / --about                打开基岩版 / 鸣谢与帮助
  --preview-holiday=<节日>            all 打开全部节日试玩，单独预览（兼容 --holiday-preview）：christmas、new-year、spring-festival、lantern-festival、dragon-boat、qixi、mid-autumn、childrens-day、national-day、halloween、spring-eve、laba、double-ninth、valentine
  --guest / --preview                进入本次访客 / 界面预览会话
  --performance                      打开性能悬浮窗详细设置，不自动开启监控
  --window-size <宽>x<高>             指定启动器窗口尺寸，例如 1280x800
  --width <像素> --height <像素>       分别指定启动器窗口宽度、高度
  --memory <最大值>                   覆盖本次游戏最大堆，例如 2G、2048M；最小堆不超过最大堆
  --memory <最小值>:<最大值>          明确指定游戏堆范围，例如 500M:8G
  --min-memory <MB> --max-memory <MB>  分别指定本次游戏最小堆、最大堆
  --reduced-motion / --no-animation   本次关闭界面动效；不保存到设置

中文写法（与上面等效）：
  --帮助、--调试、--调试面板、--首页、--实例、--设置、--下载、--日志、--性能设置
  --启动 <实例名>、--打开 <页面名>、--内存 <最大值或范围>、--减少动画

原有启动方式（继续支持）：
  -r --账户名 <账户名> --实例名称 <实例名>  使用指定账户与实例启动游戏
  -gui <页面名>                           等同 --open <页面名>
  --d [--版本 <版本号>] [--加载器 <名称>]   打开下载中心；版本、加载器可选
  --list-instances / --list-accounts       查询实例 / 账户，不输出账户凭据
  --result-file <路径>                    将启动操作的实际进程结果写入 JSON
  -l                                      重启进入一次性访客会话

写法说明：
  参数名不区分大小写，中英文参数可自由组合；支持 --参数=值 和全角 --参数＝值。
  全角字母、数字、破折号仅在参数名与数值中自动兼容，名称和路径保持原样。
  单横线长参数同样支持（例如 -启动），旧 -r、-l、-gui 保持原意。
  可用 play、open、download、help 作为首个命令，例如 XCL2.exe play "我的 Fabric"。
  --open 可识别 settings、downloads、instances、accounts、logs 等英文页面名。
  支持中文成对引号：“我的 Fabric” 或 「我的 Fabric」。推荐仍使用英文双引号。
  版本或加载器筛选会打开下载中心；指定加载器时也需指定版本。
  一次只能选择启动、页面、下载或列表查询之一；避免组合动作被静默忽略。
  带空格的值需要由调用方加引号，例如 --play "My Fabric"。
  值本身以 - 开头时请用等号，例如 --jvm-args=-Dexample=true；不会把值当成启动器选项。
  窗口输入宽度 320–16384、高度 240–16384 像素，实际按界面最小尺寸与可用桌面调整。
  内存为正整数 M/MB 或 G/GB（1G=1024M）。
  单个内存值只设置最大堆；范围必须最小值不大于最大值。未知参数或无效值会说明错误并停止动作。

本次游戏启动选项（不保存到设置）：
  --java <路径>                       使用该 Java 文件并跳过自动替换；不存在时说明错误
  --jvm-args <参数>                   追加 JVM 参数；以 - 开头时请使用 --jvm-args=值
  --game-args <参数>                  追加游戏参数；请按目标游戏版本填写
  --jvm-arg=<单项> / --game-arg=<单项> 精确保留一个参数，可重复，不再拆分内部空格
  -- <原始游戏参数...>               --play 后将剩余参数原样交给游戏
  --server <地址>                     使用客户端清单声明的 Quick Play 进入服务器；不支持的版本会说明原因
  --fullscreen                        游戏全屏启动；位置身份参数的远古版本不支持时会说明原因
  --skip-update-check                 仅本次跳过启动器自动更新检查

示例：
  XCL2.exe --play "1.21.1-Fabric" --account Steve --memory 500M:4G
  XCL2.exe --settings --window-size 1280x800 --reduced-motion
  XCL2.exe --d --version 1.21.1 --loader Fabric
  XCL2.exe --debug --help
  XCL2.exe --调试面板 --首页
  XCL2.exe --性能设置
  XCL2.exe play "我的 Fabric" --账号 Steve --最大内存 ４Ｇ --全屏
  XCL2.exe --启动 "中文 English" --jvm-arg="-D说明=中文 English"
  XCL2.exe --play "My Fabric" -- --width 1280 --height 720
""";

    public static string DebugHelpText => """
XCL2 启动器 · 调试模式帮助

  XCL2.exe --debug        在本次启动启用调试功能，不修改长期设置，不额外弹出控制台。
  XCL2.exe --debug --help  显示本帮助并退出；查看普通参数请使用 --help。
  XCL2.exe --debug-panel  启用调试并在启动后直接打开信息面板。

F3 显示类似 Minecraft 调试信息的实时面板；显示的是当前启动器会话数据。
""" + "\n\n" + LauncherDebugShortcuts.HelpText + "\n\n" + """
调试参数：
  --debug -yrj  本次会话无视日期启用愚人节彩蛋，仍尊重 noyrj 禁用设置。

常用参数也可组合：
  XCL2.exe --debug --logs --window-size 1280x800
  XCL2.exe --debug --play "1.21.1-Fabric" --account Steve --memory 2G
""";

    public static string HelpFor(ParsedArgs args) => args.DebugMode ? DebugHelpText : HelpText;

    public static ParsedArgs Parse(string[]? args)
    {
        var result = new ParsedArgs();
        if (args == null || args.Length == 0) return result;
        bool aprilFools = false;
        for (int i = 0; i < args.Length; i++)
        {
            var raw = args[i] ?? "";
            if (raw.Length == 0) { result.Diagnostics.Add("出现了空的位置参数；请把值写在对应参数后。"); continue; }
            if (raw.IndexOfAny(new[] { '\0', '\r', '\n' }) >= 0)
            { result.Diagnostics.Add("启动参数包含换行或空字符，请修正后重试。"); continue; }
            var equal = raw.IndexOfAny(new[] { '=', '＝' });
            var name = NormalizeOptionName(equal >= 0 ? raw[..equal] : raw, i == 0);
            string? inlineValue = equal >= 0 ? raw[(equal + 1)..] : null;
            if (name == "--")
            {
                if (inlineValue != null) result.Diagnostics.Add("参数分隔符 -- 不接受值。");
                else if (!result.LaunchGame) result.Diagnostics.Add("-- 后的原始游戏参数需要与 --play / --启动一起使用。");
                else result.ExtraGameArgs = AppendRawArguments(result.ExtraGameArgs, args.Skip(i + 1));
                break;
            }

            bool Flag(Action set)
            {
                if (inlineValue != null)
                { result.Diagnostics.Add($"参数 {name} 不接受值；请直接使用 {name}。"); return false; }
                set(); return true;
            }
            string? Value(bool preserveRaw = false)
            {
                string? value = inlineValue;
                if (value == null)
                {
                    if (i + 1 >= args.Length || IsOptionToken(args[i + 1]))
                    { result.Diagnostics.Add($"参数 {name} 缺少值；以 - 开头的值请使用 {name}=值。"); return null; }
                    value = args[++i];
                }
                if (string.IsNullOrWhiteSpace(value))
                { result.Diagnostics.Add($"参数 {name} 缺少非空值。"); return null; }
                if (value.IndexOfAny(new[] { '\0', '\r', '\n' }) >= 0)
                { result.Diagnostics.Add($"参数 {name} 包含换行或空字符。"); return null; }
                if (preserveRaw) return value;
                // Windows shell does not group Chinese quotation marks. Join only an explicitly
                // opened typographic quote, and leave unquoted names/paths byte-for-byte intact.
                var closeQuote = value[0] switch { '“' => '”', '「' => '」', '＂' => '＂', _ => '\0' };
                if (closeQuote != '\0')
                {
                    while ((value.Length < 2 || value[^1] != closeQuote) && i + 1 < args.Length)
                        value += " " + args[++i];
                    if (value.Length < 2 || value[^1] != closeQuote)
                    { result.Diagnostics.Add($"参数 {name} 的引号未闭合。"); return null; }
                    value = value[1..^1];
                    if (value.IndexOfAny(new[] { '\0', '\r', '\n' }) >= 0)
                    { result.Diagnostics.Add($"参数 {name} 包含换行或空字符。"); return null; }
                    if (string.IsNullOrWhiteSpace(value))
                    { result.Diagnostics.Add($"参数 {name} 缺少非空值。"); return null; }
                }
                return value;
            }
            int? Number(int minimum, int maximum, string unit)
            {
                var value = Value();
                if (value == null) return null;
                if (TryPositiveInteger(value, minimum, maximum, out var number)) return number;
                result.Diagnostics.Add($"参数 {name} 需要 {minimum}–{maximum} 范围内的整数{unit}。"); return null;
            }

            switch (name)
            {
                case "-help": case "--help": case "-h": case "/?": case "--帮助": Flag(() => result.ShowHelp = true); break;
                case "--debug": case "--调试": Flag(() => result.DebugMode = true); break;
                case "--debug-panel": case "--调试面板": Flag(() => { result.DebugMode = true; result.ShowDebugPanel = true; }); break;
                case "--preview-holiday": case "--holiday-preview":
                    if (Value() is { } holiday)
                    {
                        var id = holiday.ToLowerInvariant();
                        if (id == "all" || HolidayCalendar.Entries.Any(entry => entry.Id == id)) result.HolidayPreview = id;
                        else result.Diagnostics.Add("可预览的节日：" + string.Join("、", HolidayCalendar.Entries.Select(entry => entry.Id)));
                    }
                    break;
                case "-yrj": Flag(() => aprilFools = true); break;
                case "-r": Flag(() => result.LaunchGame = true); break;
                case "--play": case "--启动":
                    var instance = Value();
                    if (instance != null) { result.LaunchGame = true; result.UseSelectedAccount = true; result.InstanceName = instance; }
                    break;
                case "--账户名": case "--account": result.AccountName = Value(); break;
                case "--实例名称": case "--instance": result.InstanceName = Value(); break;
                case "-gui": case "--open": case "--打开": result.GuiPage = NormalizePage(Value()); break;
                case "--settings": case "--设置": Flag(() => result.GuiPage = "设置"); break;
                case "--downloads": case "--下载": Flag(() => result.OpenDownload = true); break;
                case "--logs": case "--日志": Flag(() => result.GuiPage = "日志"); break;
                case "--home": case "--首页": Flag(() => result.GuiPage = "首页"); break;
                case "--instances": case "--实例": Flag(() => result.GuiPage = "版本管理"); break;
                case "--performance": case "--性能设置": Flag(() => result.GuiPage = "性能悬浮窗"); break;
                case "--d": Flag(() => result.OpenDownload = true); break;
                case "--accounts": Flag(() => result.GuiPage = "账户"); break;
                case "--mods": Flag(() => result.GuiPage = "Mod 管理"); break;
                case "--worlds": Flag(() => result.GuiPage = "存档"); break;
                case "--servers": Flag(() => result.GuiPage = "服务端管理"); break;
                case "--plugins": Flag(() => result.GuiPage = "插件管理"); break;
                case "--ai": Flag(() => result.GuiPage = "AI 助手"); break;
                case "--toolbox": Flag(() => result.GuiPage = "百宝箱"); break;
                case "--multiplayer": Flag(() => result.GuiPage = "联机"); break;
                case "--bedrock": Flag(() => result.GuiPage = "基岩版启动"); break;
                case "--about": Flag(() => result.GuiPage = "鸣谢与帮助"); break;
                case "--版本": case "--version": result.DownloadVersion = Value(); break;
                case "--加载器": case "--loader": result.DownloadLoader = Value(); break;
                case "--list-instances": Flag(() => result.ListInstances = true); break;
                case "--list-accounts": Flag(() => result.ListAccounts = true); break;
                case "--result-file": result.ResultFile = Value(); break;
                case "-l": Flag(() => result.GuestModeRelaunchRequested = true); break;
                case "--guest-session": Flag(() => result.EnterGuestMode = true); break;
                case "--preview-session": Flag(() => result.EnterPreviewMode = true); break;
                case "--autostart": Flag(() => result.StartedByAutoStart = true); break;
                case "--wait-pid": result.WaitForPid = Number(1, int.MaxValue, "") ?? 0; break;
                case "--just-updated": Flag(() => result.JustUpdated = true); break;
                case "--window-size":
                    var size = Value();
                    if (size != null)
                    {
                        var parts = size.Normalize(NormalizationForm.FormKC).Split(new[] { 'x', 'X', '×', '*' });
                        if (parts.Length == 2 && TryPositiveInteger(parts[0], 320, 16384, out var width)
                            && TryPositiveInteger(parts[1], 240, 16384, out var height))
                        { result.WindowWidth = width; result.WindowHeight = height; }
                        else result.Diagnostics.Add("参数 --window-size 需要 宽x高，例如 1280x800；宽 320–16384、高 240–16384 像素。");
                    }
                    break;
                case "--width": result.WindowWidth = Number(320, 16384, "像素"); break;
                case "--height": result.WindowHeight = Number(240, 16384, "像素"); break;
                case "--memory": case "--内存":
                    var memory = Value();
                    if (memory != null)
                    {
                        var parts = memory.Normalize(NormalizationForm.FormKC).Split(':');
                        if (parts.Length == 1 && TryMemory(parts[0], out var max)) result.MaxMemoryMb = max;
                        else if (parts.Length == 2 && TryMemory(parts[0], out var min) && TryMemory(parts[1], out max) && min <= max)
                        { result.MinMemoryMb = min; result.MaxMemoryMb = max; }
                        else result.Diagnostics.Add("参数 --memory 需要正整数内存值或 最小值:最大值，例如 2G、2048M、500M:8G；最小值不能大于最大值。");
                    }
                    break;
                case "--min-memory": case "--max-memory":
                    var heap = Value();
                    if (heap != null)
                    {
                        if (!TryMemory(heap, out var heapMb)) result.Diagnostics.Add($"参数 {name} 需要正整数内存值，例如 512M、2G。");
                        else if (name == "--min-memory") result.MinMemoryMb = heapMb;
                        else result.MaxMemoryMb = heapMb;
                    }
                    break;
                case "--reduced-motion": case "--no-animation": case "--no-animations": case "--减少动画": Flag(() => result.DisableAnimations = true); break;
                case "--skip-update-check": Flag(() => result.SkipUpdateCheck = true); break;
                case "--java": result.JavaPathOverride = Value(); break;
                case "--jvm-args": result.ExtraJvmArgs = AppendText(result.ExtraJvmArgs, Value(preserveRaw: true)); break;
                case "--game-args": result.ExtraGameArgs = AppendText(result.ExtraGameArgs, Value(preserveRaw: true)); break;
                case "--jvm-arg":
                    var jvmArgument = Value(preserveRaw: true);
                    if (jvmArgument != null) result.ExtraJvmArgs = AppendRawArguments(result.ExtraJvmArgs, new[] { jvmArgument });
                    break;
                case "--game-arg":
                    var gameArgument = Value(preserveRaw: true);
                    if (gameArgument != null) result.ExtraGameArgs = AppendRawArguments(result.ExtraGameArgs, new[] { gameArgument });
                    break;
                case "--server": result.AutoJoinServer = Value(); break;
                case "--fullscreen": Flag(() => result.LaunchFullscreen = true); break;
                case "--check-update-only": case "--offline": case "--portable": case "--no-tray":
                case "--minimized": case "--maximized": case "--reset-window": case "--safe-mode":
                case "--debug-console": case "--verbose": case "--clear-cache": case "--no-single-instance": case "--no-gpu-accel":
                    Flag(() => { });
                    result.Diagnostics.Add($"参数 {name} 尚未支持，未执行任何操作；请移除此参数后重试，使用 --help 查看当前支持项。");
                    break;
                case "--lang": case "--theme": case "--zoom": case "--config-path": case "--instance-dir": case "--export-logs":
                    _ = Value();
                    result.Diagnostics.Add($"参数 {name} 尚未支持，未执行任何操作；请移除此参数后重试，使用 --help 查看当前支持项。");
                    break;
                default:
                    result.Diagnostics.Add(IsOptionToken(raw) ? $"未知参数 {name}；使用 --help 查看支持的参数。"
                        : $"无法识别位置参数“{raw}”；请使用 --play、--open 等明确指定用途。");
                    break;
            }
        }
        result.DebugAprilFools = result.DebugMode && aprilFools;
        if (aprilFools && !result.DebugMode) result.Diagnostics.Add("参数 -yrj 需要和 --debug 一起使用。");
        foreach (var (option, text) in new[] { ("--jvm-args", result.ExtraJvmArgs), ("--game-args", result.ExtraGameArgs) })
        {
            if (text == null) continue;
            try { WindowsArgumentCodec.Split(text); }
            catch (FormatException ex) { result.Diagnostics.Add($"参数 {option} 无效：{ex.Message}"); }
        }
        if (result.DownloadVersion != null || result.DownloadLoader != null) result.OpenDownload = true;
        if (result.GuiPage == "下载中心" && result.OpenDownload) result.GuiPage = null;
        if (result.DownloadLoader != null && result.DownloadVersion == null)
            result.Diagnostics.Add("--loader / --加载器 需要同时指定 --version / --版本，以便准确筛选下载项目。");
        var primaryActions = (result.LaunchGame ? 1 : 0) + (result.GuiPage != null ? 1 : 0) +
            (result.OpenDownload ? 1 : 0) + (result.ListAccounts || result.ListInstances ? 1 : 0);
        if (primaryActions > 1)
            result.Diagnostics.Add("一次启动只能指定一种主要动作：启动游戏、打开页面、筛选下载或查询列表。请分开运行。");
        if (result.LaunchGame && (string.IsNullOrWhiteSpace(result.InstanceName) ||
            (!result.UseSelectedAccount && string.IsNullOrWhiteSpace(result.AccountName))))
            result.Diagnostics.Add("启动游戏需要实例名；--play <实例名> 使用当前账户，-r 需要同时指定 --account 与 --instance。");
        if (result.InstanceName != null && (result.InstanceName is "." or ".." ||
            result.InstanceName.IndexOfAny(new[] { '\\', '/', ':', '*', '?', '\"', '<', '>', '|' }) >= 0))
            result.Diagnostics.Add("实例名称必须是版本目录中的名称，不能是路径，也不能包含 Windows 文件名保留字符。");
        if (result.ResultFile != null && !result.LaunchGame && !result.ListAccounts && !result.ListInstances)
            result.Diagnostics.Add("--result-file 需要与启动游戏、--list-instances 或 --list-accounts 一起使用。");
        if (result.MinMemoryMb is int minimumMemory && result.MaxMemoryMb is int maximumMemory && minimumMemory > maximumMemory)
            result.Diagnostics.Add("最小堆内存不能大于最大堆内存；请检查 --memory、--min-memory 和 --max-memory。");
        return result;
    }

    private static bool IsOptionToken(string? text)
        => text != null && (NormalizeOptionName(text, false).StartsWith('-') || text is "/?" or "／？");

    private static string NormalizeOptionName(string text, bool allowCommand)
    {
        // Normalize syntax only. Never normalize Unicode in an instance name, path, JVM or game value.
        var value = text.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        value = value.Replace('−', '-').Replace('–', '-');
        if (value.StartsWith('—')) value = "--" + value[1..];
        if (value.StartsWith('-') && !value.StartsWith("--", StringComparison.Ordinal) &&
            value is not ("-h" or "-help" or "-r" or "-gui" or "-l" or "-yrj")) value = "-" + value;
        if (allowCommand)
            value = value switch
            {
                "help" or "帮助" => "--help", "play" or "launch" or "启动" => "--play",
                "open" or "打开" => "--open", "download" or "下载" => "--d", _ => value
            };
        return value switch
        {
            "--launch" or "--run" or "--启动游戏" => "--play",
            "--账户" or "--账号" or "--账号名" or "--用户名" or "--account-name" or "--账户name" => "--account",
            "--实例名" or "--版本名称" or "--instance-name" or "--instance名称" => "--instance",
            "--page" or "--页面" or "--gui" => "--open",
            "--download" or "--下载中心" => "--downloads",
            "--mc-version" or "--游戏版本" or "--下载版本" => "--version",
            "--mod-loader" or "--模组加载器" => "--loader",
            "--窗口大小" or "--窗口尺寸" => "--window-size",
            "--宽度" => "--width", "--高度" => "--height",
            "--最大内存" => "--max-memory", "--最小内存" => "--min-memory",
            "--java路径" or "--java-path" => "--java",
            "--jvm参数" or "--虚拟机参数" => "--jvm-args",
            "--游戏参数" => "--game-args", "--jvm参数项" => "--jvm-arg", "--游戏参数项" => "--game-arg",
            "--join" or "--服务器" or "--加入服务器" => "--server",
            "--全屏" => "--fullscreen", "--关闭动画" => "--reduced-motion",
            "--跳过更新" => "--skip-update-check", "--访客" or "--guest" => "-l",
            "--预览" or "--preview" => "--preview-session",
            "--列出实例" => "--list-instances", "--列出账户" => "--list-accounts", "--结果文件" => "--result-file",
            "--账户管理" => "--accounts", "--模组" => "--mods", "--存档" => "--worlds",
            "--服务端" => "--servers", "--插件" => "--plugins", "--ai助手" => "--ai",
            "--工具箱" => "--toolbox", "--联机" => "--multiplayer", "--基岩版" => "--bedrock", "--关于" => "--about",
            _ => value
        };
    }

    private static string? NormalizePage(string? page) => page?.Trim().ToLowerInvariant() switch
    {
        "home" or "主页" => "首页", "settings" or "preferences" => "设置",
        "downloads" or "download" => "下载中心", "instances" or "versions" => "版本管理",
        "accounts" or "account" => "账户", "logs" or "log" => "日志",
        "mods" => "Mod 管理", "worlds" => "存档", "servers" => "服务端管理",
        "plugins" => "插件管理", "ai" or "assistant" => "AI 助手", "toolbox" => "百宝箱",
        "multiplayer" => "联机", "bedrock" => "基岩版启动", "about" or "help" => "鸣谢与帮助",
        "performance" => "性能悬浮窗", "experimental" => "实验性功能", _ => page
    };

    private static string? AppendText(string? current, string? extra)
        => string.IsNullOrEmpty(extra) ? current : string.IsNullOrEmpty(current) ? extra : current + " " + extra;

    private static string? AppendRawArguments(string? current, IEnumerable<string> arguments)
        => AppendText(current, string.Join(" ", arguments.Select(WindowsArgumentCodec.Quote)));

    private static bool TryPositiveInteger(string text, int minimum, int maximum, out int number)
        => int.TryParse(text.Trim().Normalize(NormalizationForm.FormKC), NumberStyles.None, CultureInfo.InvariantCulture, out number) && number >= minimum && number <= maximum;

    private static bool TryMemory(string text, out int megabytes)
    {
        megabytes = 0;
        var value = text.Trim().Normalize(NormalizationForm.FormKC);
        long multiplier = 1;
        if (value.EndsWith("GB", StringComparison.OrdinalIgnoreCase)) { multiplier = 1024; value = value[..^2].TrimEnd(); }
        else if (value.EndsWith("G", StringComparison.OrdinalIgnoreCase)) { multiplier = 1024; value = value[..^1].TrimEnd(); }
        else if (value.EndsWith("MB", StringComparison.OrdinalIgnoreCase)) value = value[..^2].TrimEnd();
        else if (value.EndsWith("M", StringComparison.OrdinalIgnoreCase)) value = value[..^1].TrimEnd();
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number <= 0
            || number > 1_048_576 / multiplier) return false;
        megabytes = (int)(number * multiplier); return true;
    }
}
