using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace XCL2.App.Services;

public sealed record HardwareCrashIssue(string Code, string Summary, string Evidence, string Repair)
{
    public string Text => Summary + "\n证据：" + Evidence + "\n恢复建议：" + Repair;
}

/// <summary>Match error evidence, never the presence of a driver/library in the environment inventory.</summary>
public static class HardwareCrashDiagnostics
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline;
    public const string DriverRepair = "打开「设备与游戏兼容性报告」中的显卡厂商页面，按实际显卡型号、Windows 版本和系统位数安装匹配的驱动；" +
        "若问题始于驱动更新，先回退到此前可用的厂商版本并重启。笔记本可先用整机厂商提供的驱动，仍无法解决请联系售后。不要覆盖系统目录的 DLL。";
    private const string NativeRepair = "在实例的「版本与组件」中执行补全文件，确认 Java 与本机库的 x86/x64/ARM64 架构一致；" +
        "撤销该实例手动指定的 OpenGL/Vulkan 库路径后重试，不要从 DLL 下载站替换系统文件。";
    // All keys are fixed rule literals, never user-controlled; share parsing across per-line log advice.
    private static readonly ConcurrentDictionary<string, Regex> Patterns = new(StringComparer.Ordinal);
    private static readonly Regex GlContext = Rx(@"\bGLFW error\s+6554[23]\b|WGL:\s*The driver does not appear to support OpenGL|" +
        @"(?:Failed|Unable) to create (?:OpenGL|GL|GLFW) context|The requested OpenGL version is not available|" +
        @"Pixel format not accelerated|Bad video card drivers|does not support OpenGL|" +
        @"No OpenGL context found in (?:the )?current thread|Failed to (?:create|initialize) (?:a )?GL capabilities|" +
        @"(?:WGL|GLX|EGL):[^\r\n]{0,100}(?:[Ff]ailed to create (?:dummy |helper )?context|[Nn]o (?:suitable )?pixel format)|" +
        @"Could not initialize class org\.lwjgl\.opengl\.(?:GL|Display)|" +
        @"OpenGL(?:\s+version)?\s+\d+(?:\.\d+){0,2}\s+(?:or\s+(?:higher|later)\s+)?(?:is\s+)?(?:required|not supported)|" +
        @"OpenGL[^\r\n]{0,80}(?:version|版本)[^\r\n]{0,40}(?:too low|过低|不支持)");
    private static Regex Rx(string pattern) => Patterns.GetOrAdd(pattern,
        value => new Regex(value, Options, TimeSpan.FromMilliseconds(250)));
    private static string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        // Preserve complete lines at both ends; avoid treating multiplayer chat as engine evidence.
        if (text.Length > 2 * 1024 * 1024)
        {
            var first = text.LastIndexOf('\n', 512 * 1024);
            var last = text.IndexOf('\n', text.Length - 1536 * 1024);
            text = (first < 0 ? "" : text[..first]) + "\n" + (last < 0 ? "" : text[(last + 1)..]);
        }
        return string.Join("\n", text.Split('\n').Where(line => !line.Contains("[CHAT]", StringComparison.OrdinalIgnoreCase)));
    }
    public static bool IsOpenGlContextFailure(string? text)
        => FindOpenGlFailure(Clean(text)).Success;

    /// <summary>Recognize GL context/load failures and the actual native fault frame, never a loaded-module list.</summary>
    public static bool IsOpenGlFailure(string? text) => MatchOpenGlIncident(Clean(text)).Success;

    internal static string? OpenGlEvidenceExcerpt(string? original)
    {
        var text = Clean(original);
        var match = MatchOpenGlIncident(text);
        if (!match.Success) return null;
        var start = match.Index > 0 ? text.LastIndexOf('\n', match.Index - 1) + 1 : 0;
        var end = text.IndexOf('\n', match.Index + match.Length);
        var excerpt = text[start..(end < 0 ? text.Length : end)];
        // If a single giant line cannot be shown intact, preserve the matched signature.
        excerpt = DiagnosticRedactionService.Sanitize(excerpt.Length > 2048 ? match.Value : excerpt, 2048);
        return excerpt.Length <= 420 ? excerpt : excerpt[..420] + "…";
    }

    private static Match MatchOpenGlIncident(string text)
    {
        var context = FindOpenGlFailure(text);
        if (context.Success) return context;
        try
        {
            const string glModule = @"(?:opengl32|opengl|libgallium_wgl|lwjgl_opengl|nvoglv\w*|atio\w*|atiogl\w*|ig\w*icd\w*)\.dll";
            var frame = Rx(@"Problematic frame:[ \t]*\r?\n(?:[ \t]*#[ \t]*\r?\n)?[ \t]*#?[ \t]*C[ \t]+\[(?:[^\]\r\n]*[/\\])?" + glModule + @"(?:\+|\])").Match(text);
            if (frame.Success) return frame;
            return Rx(@"(?:UnsatisfiedLinkError|Failed to (?:load|locate) library|Can't load library|Unable to load)[^\r\n]{0,180}\b(?:opengl32|opengl|libgallium_wgl)\.dll\b").Match(text);
        }
        catch (RegexMatchTimeoutException) { return Match.Empty; }
    }

    private static Match FindOpenGlFailure(string text)
    {
        try
        {
            foreach (Match candidate in GlContext.Matches(text))
            {
                var contextStart = text.LastIndexOf('\n', Math.Max(0, candidate.Index - 1)) + 1;
                var contextEnd = text.IndexOf('\n', candidate.Index);
                var contextLine = text[contextStart..(contextEnd < 0 ? text.Length : contextEnd)];
                // GLFW API/version unavailable can refer to a Vulkan request; the
                // numeric code alone must not send the user to an OpenGL DLL fix.
                if (candidate.Value.StartsWith("GLFW error", StringComparison.OrdinalIgnoreCase) &&
                    contextLine.Contains("Vulkan", StringComparison.OrdinalIgnoreCase) &&
                    !contextLine.Contains("OpenGL", StringComparison.OrdinalIgnoreCase)) continue;
                // A minimum-requirement banner can explicitly report a sufficient detected
                // version. Suppress only that requirement match, not other errors on the line.
                if (candidate.Value.Contains("required", StringComparison.OrdinalIgnoreCase))
                {
                    var lineStart = text.LastIndexOf('\n', Math.Max(0, candidate.Index - 1)) + 1;
                    var lineEnd = text.IndexOf('\n', candidate.Index);
                    var line = text[lineStart..(lineEnd < 0 ? text.Length : lineEnd)];
                    var required = Rx(@"OpenGL(?:\s+version)?\s+(?<major>\d{1,3})\.(?<minor>\d{1,3})\b").Match(candidate.Value);
                    var detected = Rx(@"(?:detected|current|available|found|using)\s+OpenGL(?:\s+version)?\s*[:=]?\s*(?<major>\d{1,3})\.(?<minor>\d{1,3})\b").Match(line);
                    if (required.Success && detected.Success &&
                        int.TryParse(required.Groups["major"].Value, out var requiredMajor) && int.TryParse(required.Groups["minor"].Value, out var requiredMinor) &&
                        int.TryParse(detected.Groups["major"].Value, out var detectedMajor) && int.TryParse(detected.Groups["minor"].Value, out var detectedMinor) &&
                        new Version(detectedMajor, detectedMinor) >= new Version(requiredMajor, requiredMinor)) continue;
                }
                return candidate;
            }
        }
        catch (RegexMatchTimeoutException) { }
        return System.Text.RegularExpressions.Match.Empty;
    }
    public static IReadOnlyList<HardwareCrashIssue> Detect(string? text)
    {
        text = Clean(text);
        var result = new List<HardwareCrashIssue>();
        if (text.Length == 0) return result;
        void Add(string code, string summary, string evidence, string repair)
        {
            if (!result.Any(item => item.Code == code))
                result.Add(new(code, summary, evidence.Trim().Length <= 240 ? evidence.Trim() : evidence.Trim()[..240] + "…", repair));
        }
        bool Match(string code, string pattern, string summary, string repair)
        {
            Match found;
            try { found = Rx(pattern).Match(text); }
            catch (RegexMatchTimeoutException) { return false; }
            if (!found.Success) return false;
            Add(code, summary, found.Value, repair); return true;
        }
        // Specific load failures precede generic LWJGL/native mentions.
        var architecture = Match("native-architecture", @"Can't load (?:AMD 64|IA 32|AARCH64)[^\r\n]{0,120}|wrong ELF class[^\r\n]*|" +
            @"(?:UnsatisfiedLinkError|LoadLibrary)[^\r\n]{0,160}(?:not a valid Win32 application|wrong architecture|错误的格式)|%1 is not a valid Win32 application",
            "Java 与本机库的架构或二进制格式不匹配。", NativeRepair);
        var nativeMismatch = Match("lwjgl-version-mismatch", @"Incompatible Java and native library versions detected|" +
            @"(?:LWJGL|GLFW)[^\r\n]{0,80}(?:native[^\r\n]{0,50})?version mismatch",
            "LWJGL 的 Java 库与本机库版本不一致。", "先撤销实例自定义本机库路径，再补全该版本依赖；保留一套与游戏和加载器相匹配的 LWJGL 文件。不要混用其他实例的 natives。");
        Match("file-permission", @"AccessDeniedException[^\r\n]*|Access is denied[^\r\n]*|Permission denied[^\r\n]*|being used by another process[^\r\n]*",
            "文件被占用或访问权限不足。", "关闭占用相同实例的游戏、同步和备份程序，检查安全软件的隔离记录与目录写入权限；先备份，再将实例放到本机可写目录。不要关闭全部安全防护。");
        Match("disk-space", @"No space left on device|There is not enough space on the disk|磁盘空间不足",
            "磁盘可用空间不足。", "检查游戏盘和系统临时目录所在盘，清理可删除缓存并留出解压与保存空间，再补全失败的下载；不要删除存档。");
        Match("java-version", @"UnsupportedClassVersionError[^\r\n]*|class file version\s+\d+(?:\.\d+)?[^\r\n]{0,180}only recognizes[^\r\n]*",
            "当前 Java 无法读取游戏或模组的字节码版本。", "查看错误中的 class file version 和加载器要求，在实例设置里选择匹配的 Java；保留原配置以便回退。较新 Java 并非适用于所有旧模组。");
        Match("vulkan-device-memory", @"VK_ERROR_OUT_OF_DEVICE_MEMORY\b|\bGL_OUT_OF_MEMORY\b|OpenGL error\s*1285\b|out of video memory",
            "图形设备内存分配失败，可能涉及显存预算。", "先关闭光影、高分辨率材质和其他占用显卡的程序，降低分辨率与渲染距离后重试。增加 Java 的 -Xmx 不会增加显存；若低负载仍复现，再检查驱动和渲染模组。");
        Match("native-memory", @"VK_ERROR_OUT_OF_HOST_MEMORY\b|Native memory allocation[^\r\n]{0,120}failed|" +
            @"OutOfMemoryError:\s*Direct buffer memory|unable to create (?:new )?native thread|Failed to commit metaspace|" +
            @"There is insufficient memory for the Java Runtime Environment|Out of Memory Error \([^\r\n]{0,120}(?:os_windows|allocation|arena)",
            "系统或 Java 本地内存分配失败。", "关闭其他高内存程序，为系统和本地库留出内存，适当降低 Java 最大堆并检查页面文件设置；若持续增长，逐项排查相关模组。不要继续无条件增大 -Xmx。");
        Match("java-heap", @"OutOfMemoryError:\s*Java heap space|GC overhead limit exceeded",
            "Java 堆内存不足。", "在系统仍有余量时适当增加该实例最大内存，减少模组、材质或视距；不要把全部内存分给 Java。若内存不断增长，检查最近增加的模组。");
        Match("java-metaspace", @"OutOfMemoryError:\s*Metaspace\b",
            "Java 类元空间不足。", "检查是否手动设置了过低的 MaxMetaspaceSize，减少动态生成类或大量加载的模组；在保留系统内存的前提下撤销不合理限制，单纯增大 -Xmx 不会直接扩大元空间限制。");
        Match("driver-version", @"(?:graphics|video|OpenGL|Vulkan) drivers?[^\r\n]{0,100}(?:too old|out of date|do(?:es)? not meet the minimum|is not supported|is incompatible)|" +
            @"(?:installed|detected) driver version[^\r\n]{0,100}(?:not supported|too old|below the minimum)",
            "日志明确报告显示驱动版本不满足当前组件要求。", DriverRepair + " 核对报错组件是否为光影/渲染模组；无法获得匹配驱动时，先回退该组件或游戏到硬件支持的版本。");
        Match("vulkan-driver", @"VK_ERROR_INCOMPATIBLE_DRIVER\b",
            "当前 Vulkan 实现不兼容游戏请求的版本或初始化条件。", DriverRepair + " 确认游戏实际选择的 GPU。仅当该游戏/渲染模组确实支持时，在实例设置中切回 OpenGL 兼容模式。");
        Match("vulkan-feature", @"VK_ERROR_(?:FEATURE|EXTENSION)_NOT_PRESENT\b|Missing[^\r\n]{0,80}Vulkan (?:extension|feature)[^\r\n]*|Vulkan (?:extension|feature)[^\r\n]{0,80}(?:not supported|not present|not available)",
            "Vulkan 缺少所需功能或扩展。", "核对日志指明的功能/扩展与实际 GPU；API 版本号达标不代表扩展完整。" + DriverRepair + " 如果硬件不具备该功能，选择支持的渲染后端或游戏版本。");
        Match("vulkan-device-lost", @"VK_ERROR_DEVICE_LOST\b",
            "Vulkan 设备已丢失，日志尚不能确定是驱动、渲染代码还是硬件稳定性问题。", "保存日志，撤销 GPU 超频/降压，关闭光影和渲染模组后复测；检查是否同时发生驱动重启。" + DriverRepair);
        Match("vulkan-initialization", @"VK_ERROR_INITIALIZATION_FAILED\b|Failed to create Vulkan (?:instance|device)|No suitable Vulkan (?:device|GPU)",
            "Vulkan 初始化失败，需要结合后续错误判断。", "核对实例选择的后端、实际 GPU 与所需 Vulkan 功能；撤销自定义 Vulkan 库。仅在版本支持时尝试 OpenGL，保留完整日志检查具体缺失项。");
        Match("vulkan-surface", @"VK_ERROR_(?:OUT_OF_DATE_KHR|SURFACE_LOST_KHR)\b",
            "Vulkan 窗口或交换链已失效。", "先退出全屏并重新打开游戏，停用窗口/渲染修改模组后复测；调整窗口大小可能触发该日志，单条记录不能认定驱动过旧或游戏已崩溃。");
        var glFailure = FindOpenGlFailure(text);
        if (glFailure.Success) Add("opengl-context", "OpenGL 图形上下文创建失败或所需版本不可用。", glFailure.Value,
            "先使用本机桌面测试，远程桌面或虚拟机检查 3D 加速；在实例设置中撤销自定义图形库。" + DriverRepair + " 驱动无法突破硬件能力上限，可选择兼容游戏版本或实例级 Mesa 软件渲染进行诊断。");
        Match("glfw-window", @"GLFW error\s+(?:65537|65544|65545)\b[^\r\n]*",
            "GLFW 的初始化、窗口平台或像素格式请求失败。", "查看同一行的具体 WGL/窗口错误，先退出全屏、撤销自定义分辨率和窗口模组，并在本机桌面重试；这些错误码本身不能证明缺 DirectX 或显卡驱动过旧。");
        Match("opengl-extension", @"(?:GL_[A-Z0-9_]+)[^\r\n]{0,50}(?:is not supported|not available|is required but missing)|Missing OpenGL extension[^\r\n]*",
            "缺少所需 OpenGL 扩展。", "核对错误点名的扩展与游戏/渲染模组要求，先恢复默认渲染设置；OpenGL 版本号达标不代表所有扩展可用。" + DriverRepair);
        Match("shader-compile", @"Failed to (?:compile|link) (?:shader|program)|ShaderCompileException|ShaderLinkException|Error compiling shader|Shader compilation failed",
            "着色器编译或链接失败。", "先在副本实例关闭光影并切回默认资源包，核对光影、Iris/OptiFine 与游戏版本；备份后重置相关配置。若日志明确缺少某个 GL 扩展，再检查 GPU/驱动能力。");
        Match("opengl-call", @"\bGL_INVALID_(?:OPERATION|ENUM|VALUE|FRAMEBUFFER_OPERATION)\b|OpenGL error\s*(?:1280|1281|1282|1286)\b",
            "检测到 OpenGL 调用错误，不能仅凭该错误认定显卡驱动过旧。", "记录错误附近的渲染模组/着色器信息，先关闭光影和渲染修改模组，在副本实例恢复默认配置后复测；游戏仍正常时先观察发生条件。");
        if (!architecture && !nativeMismatch)
            Match("native-library", @"UnsatisfiedLinkError[^\r\n]*|Failed to locate library[^\r\n]*|no (?:lwjgl|jinput|glfw)[\w-]* in java\.library\.path|(?:Failed|Unable) to load (?:a )?(?:native library|library:?\s*(?:lwjgl|glfw|OpenAL|vulkan))[^\r\n]*",
                "本机库加载或符号解析失败。", NativeRepair + " 若日志点名 msvcp/vcruntime 或 DirectX 组件，再从微软官方安装与 Java 位数相符的对应运行库。");
        // A DLL name in the loaded-module inventory is not evidence that it is missing.
        const string missing = @"(?:not found|cannot find|can't find|missing|Unable to load|Can't load|Failed to load|找不到|无法加载|UnsatisfiedLinkError)";
        const string vc = @"(?:msvcp\d+(?:_\d)?|vcruntime\d+(?:_\d)?|msvcr\d+|concrt\d+|api-ms-win-crt-[\w-]+)\.dll";
        const string dx = @"(?:d3dx\d*_\d+|d3dcompiler_\d+|xinput\d_\d|xaudio\d_\d|x3daudio\d_\d)\.dll";
        Match("visual-c-runtime", missing + @"[^\r\n]{0,180}" + vc + "|" + vc + @"[^\r\n]{0,120}" + missing,
            "日志明确指出 Visual C++ 运行库 DLL 加载失败。", "按日志中的 DLL 所属版本，从微软官方安装与 Java 架构及 Windows 版本兼容的运行库；旧版 msvcr100/110/120 不能只靠安装新版 14.x 替代。若文件被隔离，先核对来源与安全软件记录。");
        Match("directx-runtime", missing + @"[^\r\n]{0,180}" + dx + "|" + dx + @"[^\r\n]{0,120}" + missing,
            "日志明确指出 DirectX 附加运行库 DLL 加载失败。", "可使用崩溃窗口的「补全 DirectX」打开微软官方运行库安装流程；这不会升级显卡硬件能力。核对操作系统支持范围，不要手动复制来源不明的 DLL。");
        Match("native-stack", @"EXCEPTION_STACK_OVERFLOW\b|StackOverflowError\b",
            "发生线程栈溢出。", "检查异常栈或 hs_err 中重复调用的模块，在副本实例更新或停用相关组件；先恢复默认 JVM 参数，不要盲目增加线程栈以掩盖无限递归。");
        Match("mapped-file-io", @"EXCEPTION_IN_PAGE_ERROR\b",
            "访问映射页时发生底层读取错误。", "保留报告中的状态码，检查游戏所在磁盘及系统事件记录；先备份重要存档，在本机可靠磁盘复测，不要直接覆盖损坏的唯一存档副本。");
        Match("cpu-instruction", @"EXCEPTION_ILLEGAL_INSTRUCTION\b|\bSIGILL\b|(?:unsupported|does not support|missing)[^\r\n]{0,50}\b(?:AVX2?|SSE[234](?:\.\d)?)\b",
            "检测到非法指令或明确的 CPU 指令集要求。", "从 hs_err 的 Problematic frame 确认执行模块；恢复 CPU/内存默认频率，选择支持本机指令集的 Java 或原生模组构建。非法指令也可能来自软件错误，不能只凭 CPU 年代决定原因。");
        // Only the failing frame can attribute a native crash; loaded DLL inventory is not causal evidence.
        Match frame;
        try { frame = Rx(@"Problematic frame:[ \t]*\r?\n(?:[ \t]*#[ \t]*\r?\n)?[ \t]*#?[ \t]*[CVv][ \t]+\[(?<module>[^\]\r\n+]{1,180})(?:\+|\])").Match(text); }
        catch (RegexMatchTimeoutException) { frame = System.Text.RegularExpressions.Match.Empty; }
        if (frame.Success)
        {
            var module = frame.Groups["module"].Value.Trim().Replace('\\', '/').Split('/').Last();
            string? vendor = Rx(@"^(?:nvoglv\w*|nvwgf2um\w*|nv-vk\w*)\.dll$").IsMatch(module) ? "NVIDIA" :
                Rx(@"^(?:atio\w*|atiogl\w*|amdvlk\w*|amdxx\w*)\.dll$").IsMatch(module) ? "AMD" :
                Rx(@"^(?:ig\w*icd\w*|igvk\w*|igxelpicd\w*)\.dll$").IsMatch(module) ? "Intel" : null;
            if (vendor != null) Add("driver-frame", $"故障指令位于 {vendor} 图形驱动模块「{module}」，这是定位线索，尚不能证明驱动版本过旧。", frame.Value,
                DriverRepair + " 同时在副本实例停用光影、渲染模组和叠加层，以排除调用错误。");
            else if (Rx(@"^(?:jvm|libjvm)\.").IsMatch(module)) Add("jvm-frame", "故障指令位于 Java 虚拟机模块，原因仍需结合线程和原生调用栈判断。", frame.Value,
                "在该游戏支持的 Java 主版本内更新补丁或更换发行版，撤销实验性 JVM 参数和超频；同时排查 JNI 模组。先保存完整 hs_err，不能据此认定 Java 自身有缺陷。");
            else Add("native-frame", $"故障指令位于本机模块「{module}」。", frame.Value,
                "根据模块来源排查 Java、原生模组或录屏/悬浮窗组件，备份后逐项停用或更新；保留 hs_err 的线程栈。仅出现在已加载 DLL 列表中的显卡模块不能作为驱动归因依据。");
        }
        else Match("native-access", @"EXCEPTION_ACCESS_VIOLATION\b|\bSIGSEGV\b",
            "发生本地内存访问异常，目前没有可定位的故障模块。", "保存本次 hs_err_pid 日志与游戏日志，查看 Problematic frame；在副本实例撤销自定义本机库、实验 JVM 参数和最近新增的原生模组。退出码本身不能判断是显卡驱动问题。");
        return result;
    }
}
