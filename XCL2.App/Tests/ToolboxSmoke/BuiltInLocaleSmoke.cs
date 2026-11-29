using System.Runtime.ExceptionServices;
using System.Threading;
using XCL2.App.Services;

internal static class BuiltInLocaleSmoke
{
    internal static void Run()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var baseline = LocalizationJsonCatalog.ReadBuiltIn("zh-Hans");
                var expected = new Dictionary<string, string>
                {
                    ["Str_Legacy_86c8c979b85c5ff6"] = "启动",
                    ["Str_Legacy_49299df8095595a9"] = "工具",
                    ["Str_Legacy_53c303af1404da92"] = "新界面预览",
                    ["Str_Legacy_e2934ecffdfad9b3"] = "简洁模式",
                    ["Str_Legacy_9a2e4daf9a5c0bc1"] = "搜索功能",
                    ["Str_Legacy_6fc9ab6212a4f4d5"] = "页面颜色",
                    ["Str_Preview_OpenLibrary"] = "打开实例库"
                };
                if (baseline.Count < 7797 || expected.Any(p => baseline.GetValueOrDefault(p.Key) != p.Value))
                    throw new InvalidOperationException("Compiled Chinese interface catalogue is incomplete.");
                var bundled = LocalizationService.SupportedLanguages.Where(l => !l.Downloadable && !l.IsOnlineBeta).ToArray();
                if (bundled.Length != 54) throw new InvalidOperationException("Built-in locale count changed.");
                foreach (var locale in bundled)
                {
                    var strings = LocalizationJsonCatalog.ReadBuiltIn(locale.Code);
                    if (strings.Count < 1000 || strings.Any(p => string.IsNullOrWhiteSpace(p.Value)))
                        throw new InvalidOperationException("Incomplete compiled catalogue: " + locale.Code);
                }
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
    }
}
