using System.Windows;

namespace XCL2.App.Services;

public static class Loc
{
    /// <summary>
    /// 取本地化字符串。key 查不到时返回 fallback（一般传中文原文）。
    ///
    /// 优先读取本地化服务的不可变快照，后台任务无需访问 WPF Dispatcher 对象。
    /// 仅在 UI 线程查询其它应用资源；缺失资源时使用明确的原文，不抛异常。
    /// </summary>
    public static string T(string key, string fallback)
    {
        if (LocalizationService.TryGetString(key, out var translated)) return translated;
        // Startup and application-specific resources are only consulted on the dispatcher thread.
        // Worker callbacks must not fall back to Chinese merely because WPF resource lookup is thread-bound.
        try
        {
            var app = Application.Current;
            if (app != null && app.Dispatcher.CheckAccess()
                && app.TryFindResource(key) is string value && !string.IsNullOrEmpty(value))
                return value;
        }
        catch { }
        return fallback;
    }

    /// <summary>
    /// 带格式化参数的版本，对应原来的 $"..." 插值字符串。
    ///
    /// 插值字符串没法直接做本地化（不同语言的语序不同，占位符位置会变），
    /// 所以抽 key 时要把 $"游戏已启动：{name}" 改写成
    /// Loc.F("Str_X", "游戏已启动：{0}", name)，让译文自己决定 {0} 放哪。
    /// 格式化失败（译文里占位符数量对不上）时回退用 fallback 再格式化一次，
    /// 再失败就直接返回 fallback 原文——宁可显示未替换的模板，也不要抛异常。
    /// </summary>
    public static string F(string key, string fallbackFormat, params object?[] args)
    {
        var fmt = T(key, fallbackFormat);
        try
        {
            return string.Format(fmt, args);
        }
        catch (FormatException)
        {
            try { return string.Format(fallbackFormat, args); }
            catch { return fallbackFormat; }
        }
    }
}
