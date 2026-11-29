using System;
using System.Collections.Generic;
using System.Linq;

namespace XCL2.App.Services;

/// <summary>
/// 省 Token 模式的一部分：一些问法固定、答案就是"一个链接/一个专有名词"的极简单问题，
/// 命中就直接本地答，不请求 API——这类问题模型答对也不会比查表更好，纯粹是白花 token。
/// 只在 AiAssistantConfig.EffectiveTokenSaverMode 为 true 时才会被
/// <see cref="AiAssistantService.SendMessageAsync"/> 拿来匹配，不影响没开该模式的用户。
///
/// 匹配策略：每个条目登记若干"触发词"，用户消息里包含任意一个触发词、且消息本身足够短
/// （不超过 MaxTriggerMessageLength）才算命中——该长度限制是为了避免"我朋友让我把 MC 官网
/// 分享给他，另外我这边启动器提示 xxx 错误，帮我看看"这种长消息被误判成简单问题。
/// </summary>
public static class AiQuickAnswers
{
    private const int MaxTriggerMessageLength = 80;

    private sealed record Entry(string[] Triggers, string Answer);

    // 链接来源：作者本人在设置对话里提供的原始列表。
    // “作者捐助链接” 这一项作者还没给具体 URL，先不登记，避免瞎编一个假链接。
    private static readonly List<Entry> Entries = new()
    {
        new(new[] { "mc官网", "minecraft官网", "我的世界官网", "minecraft official website", "mc官方网站" }, "Minecraft 官网：https://minecraft.net"),
        new(new[] { "捐助", "赞助", "爱发电", "支持作者" }, "作者爱发电（捐助/赞助）：https://ifdian.net/a/xztx127"),
        new(new[] { "mc百科", "mc百科官网", "mcmod" }, "MC 百科（MCMOD）：https://mcmod.cn"),
        new(new[] { "mc中文wiki", "mc中文百科", "minecraft wiki", "mc wiki" }, "Minecraft 中文 Wiki：https://zh.minecraft.wiki"),
        new(new[] { "下载地址", "启动器下载", "xcl2下载", "在哪下载" }, "XCL2 启动器下载地址：https://xcl.xztx127.dpdns.org"),
        new(new[] { "作者mc服务器官网", "服务器官网" }, "作者 Minecraft 服务器官网：https://www.xztx127mc.dpdns.org"),
        new(new[] { "作者mc服务器", "作者的服务器", "作者服务器地址" }, "作者的 Minecraft 服务器：xztx127mc.dpdns.org"),
        new(new[] { "作者b站", "up主b站", "作者哔哩哔哩" }, "作者 B 站：https://space.bilibili.com/3546834976902089"),
        new(new[] { "github", "开源地址", "源码地址" }, "开源仓库：https://github.com/adorable0127/xztx127-craft-launcher2"),
        new(new[] { "其他发布页面", "别的发布渠道", "还有哪里能下载" }, "其他发布页面：https://xztx127.dpdns.org"),
        new(new[] { "jdk和jre区别", "jre和jdk区别", "jdk与jre", "jdk是什么", "jre是什么" }, "JRE 提供 Java 运行环境；JDK 还包含编译与开发工具。游戏和模组要求优先，有模组明确依赖 JDK 时请选择 JDK。"),
        new(new[] { "java在哪里设置", "怎么选择java", "切换java", "java路径" }, "打开实例设置选择 Java 路径；先扫描已安装的 Java，再按该实例游戏版本和模组要求选择。未安装时可使用 Java 下载入口。"),
        new(new[] { "模组依赖是什么", "缺少模组依赖", "mod依赖是什么" }, "模组依赖是运行该模组还需要的其他模组或运行库。核对游戏版本与加载器，补齐报错中列出的依赖及版本；不要直接混装其他加载器的文件。"),
        new(new[] { "forge和fabric", "fabric和forge", "加载器区别" }, "Forge、NeoForge 与 Fabric 是不同的模组加载器。下载模组时必须同时匹配游戏版本和加载器，通常不能直接混装。"),
        new(new[] { "怎么备份存档", "如何备份世界", "存档怎么备份" }, "正常退出游戏后，在存档管理中备份世界。升级游戏或更换模组前保留独立副本，备份完成后检查文件存在并确认可恢复。"),
        new(new[] { "opengl是什么", "vulkan是什么", "opengl和vulkan" }, "OpenGL 和 Vulkan 是图形接口。实际能力由显卡及驱动决定，切换还需要游戏或渲染模组支持；兼容设置不能给硬件增加新功能。"),
        new(new[] { "怎么打开日志", "在哪里看日志", "日志在哪", "崩溃报告在哪" }, "从启动器的日志页面查看启动和游戏日志；崩溃时也可从报告窗口查看或上传。日志中的账号令牌等敏感内容应在分享前检查。"),
        new(new[] { "省token是什么", "省token模式", "怎么节省token" }, "省 Token 模式在所有供应商、路由和工作模式下都能开启：固定短问答优先本地回答，未命中时再请求模型，并减少较早上下文。其下的伪 AI 是完全离线的娱乐规则问答。"),
        new(new[] { "伪ai是什么", "什么是伪ai", "伪ai模式" }, "伪 AI 是本地关键词题库，不调用大模型，也不读取附件或执行命令。置信度仅表示规则匹配程度，不保证答案正确；关闭省 Token 模式时自动停用。"),
        new(new[] { "怎么关闭悬浮球", "悬浮球怎么关闭", "bate版怎么开" }, "右键 AI 悬浮球可打开设置或关闭入口；AI 设置中开启悬浮球后，两项 BATE 试用选项同时勾选才启用独立聊天窗口。"),
        new(new[] { "申请永久密钥", "永久密钥邮箱", "联系作者邮箱" }, "可通过作者私信或邮箱 xztx127@gmail.com 申请永久密钥。实验性工具箱提供邮件草稿入口与可复制示例，需要由你自行确认发送。"),
    };

    /// <summary>命中就返回答案文本；没命中返回 null（调用方应继续走正常的 API 请求流程）。</summary>
    public static string? TryAnswer(string userText)
    {
        if (string.IsNullOrWhiteSpace(userText)) return null;
        if (userText.Length > MaxTriggerMessageLength) return null;

        var normalized = userText.Trim().ToLowerInvariant();
        // A short message can still contain several requests or an incident. In those
        // cases do not let a generic link or definition suppress the actual question.
        if (normalized.IndexOfAny(new[] { '\n', '\r', ';', '；' }) >= 0 ||
            new[] { "另外", "以及", "顺便", "同时", "但是", "报错", "exception", "caused by", "帮我分析", "帮我修复" }
                .Any(normalized.Contains)) return null;
        foreach (var entry in Entries)
        {
            if (entry.Triggers.Any(t => normalized.Contains(t.ToLowerInvariant())))
                return entry.Answer;
        }
        return null;
    }
}
