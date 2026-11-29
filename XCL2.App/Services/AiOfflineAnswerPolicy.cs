namespace XCL2.App.Services;

/// <summary>Local entertainment only. Scores describe keyword matches, never correctness.</summary>
public static class AiOfflineAnswerPolicy
{
    public const string LocalModelName = "伪 AI · 本地规则（离线娱乐）";
    public static bool PseudoEnabled(bool tokenSaver, bool pseudoMode) => tokenSaver && pseudoMode;
    public static bool BetaEnabled(bool showBall, bool tryBeta, bool acceptPreview) => showBall && tryBeta && acceptPreview;

    public sealed record Reply(string Category, int MatchConfidence, string Text)
    {
        public string DisplayText => $"【伪 AI · 本地规则 · 离线娱乐】\n规则匹配置信度：{MatchConfidence}%（仅表示关键词匹配程度，不是答案正确率）\n\n{Text}";
    }

    private sealed record Rule(string Category, string[] Keywords, string[] Answers);
    private static readonly Rule[] Rules =
    {
        new("story", new[] { "小说", "故事", "story", "novel", "巨亏" }, new[]
        {
            "《方块银行》：村民把全部绿宝石投进‘自动增值机’。第二天，机器吐出一张纸：恭喜，你拥有了全村最昂贵的漏斗。村民巨亏，漏斗正常营业。",
            "《电梯里的末影人》：电梯门开了，末影人抱着一块草方块。‘几楼？’‘我只想去有阳光的地方。’管理员按下屋顶，第一次没有人传送逃票。",
            "《下界合伙人》：两位猪灵合开金店，一位负责收金，一位负责把金换成砂砾。清算时他们终于明白：销量很好，利润去了下界。",
            "《红石创业记》：史蒂夫做了全自动烤马铃薯机，耗资三组钻石。第一天卖出两颗。朋友问赚了吗，他回答：技术上，它已经会烤了。",
            "《服务器的雨》：停服前最后一场雨落下，小屋门口还亮着灯。管理员保存了世界。第二天大家回来，发现雨还在，而昨天没说完的故事也在。",
            "《勇者与账本》：勇者击败末影龙后收到铁匠账单：剑、盔甲、修理费。他卖掉战利品仍然巨亏，于是决定下一次先学习附魔，再学习记账。",
            "《最后一格背包》：探险家带回了金锭、钻石与远方的风。背包最后一格只留给一朵小花。村民问它值多少，他说：这是回家的理由，暂不出售。"
        }),
        new("greeting", new[] { "你好", "您好", "hello", "hi", "在吗", "早上好" }, new[]
        {
            "在的！红石脑袋已接通，但这里只会按本地题库回答。",
            "你好，今天的方块也很方。可以让我讲故事，或试试 Java、模组和存档等关键词。",
            "村民助手报道：哼——翻译一下就是‘你好’。",
            "你好！本地规则引擎刚从箱子里探出头。",
            "欢迎回来，今日库存：七份故事和一背包冷笑话。",
            "早安午安晚安，按你当地时间选一份。",
            "收到！这次回答没叫醒任何远程模型。"
        }),
        new("java", new[] { "java", "jdk", "jre", "虚拟机" }, new[]
        {
            "Java 是运行环境；JDK 还包含开发工具。有模组要求 JDK 时，先看该模组的说明和实例的 Java 版本要求。先核对版本要求，再下载安装。",
            "先给游戏挑合适的 Java 版本，再讨论 JVM 参数。把参数堆成高塔不一定更快，可能只是更高。",
            "JRE 适合运行，JDK 多了开发工具。选哪个要看游戏与模组的实际要求，不能靠名字长短决定。",
            "Java 不是咖啡补丁；安装后在启动器里重新扫描，再确认实例选中的路径。",
            "遇到 Java 启动失败，先看最早的错误行。最下面一句‘失败了’通常只是总结发言。",
            "多套 Java 可以共存。给实例单独选版本，比让它们抢同一个默认位置更省心。",
            "暂时移除自行添加的 JVM 参数再复测，能帮助确定是参数问题还是运行环境问题。记得先保留原设置。"
        }),
        new("mods", new[] { "模组", "mod", "forge", "fabric", "neoforge", "加载器" }, new[]
        {
            "先匹配游戏版本、加载器与依赖，再装模组。不能只看图标都像方块就当一家人。",
            "模组数量不是性能单位：一个大型模组可能比几十个小模组更吃资源。",
            "新增模组后出错，可以先禁用刚新增的模组，再逐批排查。先备份存档，侦探也需要存档点。",
            "同名模组的 Fabric 与 Forge 文件通常不能直接互换，下载前看清加载器标记。",
            "缺依赖时补齐对应版本；不要把所有最新版一股脑塞进 mods 文件夹。",
            "整合包里的配置也是内容的一部分。直接只复制 mods 目录，可能把说明书落在原地。",
            "多人游戏先核对客户端与服务器所需模组。红石信号一致，队伍才好出发。"
        }),
        new("backup", new[] { "存档", "备份", "世界", "save", "backup" }, new[]
        {
            "大改版本或模组前先备份存档，并验证能恢复。存档点不是胆小，是冒险家的职业素养。",
            "备份最好保留多个日期版本，别让一次坏存档把唯一备份也覆盖了。",
            "复制世界文件前先正常关闭游戏，避免复制到还在写入的文件。",
            "给备份写上日期、游戏版本和模组列表，未来的你会感谢现在的你。",
            "云同步不能代替独立备份：误删也可能被同步。让重要世界多一个落脚点。",
            "升级世界前留一份原版副本；已经升级的世界不保证能安全降级。",
            "本地小助手不会替你移动文件。到存档管理页手动备份，完成后再检查文件是否存在。"
        }),
        new("graphics", new[] { "opengl", "vulkan", "显卡", "驱动", "贴图", "帧率" }, new[]
        {
            "先看实例检测报告与显卡厂商驱动页面。OpenGL/Vulkan 是图形接口，不能把任意 DLL 当成通用驱动。",
            "降低渲染距离和关闭光影可以帮助定位性能瓶颈；它们不能修复缺失的显卡驱动。",
            "Vulkan 模式需要游戏或对应模组实际支持；一个下拉框不会给显卡长出新功能。",
            "笔记本可检查游戏使用的是哪块显卡，再核对厂商提供的适配驱动。",
            "旧硬件不一定能运行所有新版本。以检测结果和游戏实际要求为准，别让版本号互相卷。",
            "软件渲染可作兼容排查，速度常常低于显卡渲染。它更像救生艇，不是竞速快艇。",
            "驱动错误需要日志证据；看到一次卡顿不能直接判定‘显卡坏了’。"
        })
    };

    public static Reply Answer(string? input, int turn, bool attachmentsPresent = false, bool crashContext = false)
    {
        if (attachmentsPresent || crashContext)
            return new("unsupported", 0, "伪 AI 无法读取附件、执行操作或诊断崩溃。本次没有调用网络，也没有读取附件内容。请关闭伪 AI 后使用日志页的规则分析或 AI 分析。");
        var text = (input ?? "").Trim();
        var ranked = Rules.Select(rule => (rule, matches: rule.Keywords.Count(word => text.Contains(word, StringComparison.OrdinalIgnoreCase))))
            .OrderByDescending(item => item.matches).First();
        if (ranked.matches == 0)
            return new("unknown", 0, "我的本地题库暂时没匹配上。可以试试‘讲三个故事’、‘Java 怎么选’、‘模组依赖’或‘备份存档’。这条回答没有调用远程模型，也没有执行任何操作。");
        var index = (int)((uint)turn % (uint)ranked.rule.Answers.Length);
        var answer = ranked.rule.Answers[index];
        if (ranked.rule.Category == "story" && (text.Contains("三") || text.Contains("3")))
            answer = string.Join("\n\n", Enumerable.Range(0, 3).Select(offset => ranked.rule.Answers[(index + offset) % ranked.rule.Answers.Length]));
        return new(ranked.rule.Category, Math.Min(95, 60 + ranked.matches * 10), answer);
    }

}
