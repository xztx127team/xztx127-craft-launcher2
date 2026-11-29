using System.IO;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal static class ModInstallConfirmation
{
    public static async Task<Dictionary<string, ModInstallPlan>?> PrepareAsync(IEnumerable<string> sources, string modsDir)
    {
        var files = sources.ToArray();
        var plans = await Task.Run(() => ModInstallService.PrepareBatch(files, modsDir));
        if (plans.Count == 0) return new(StringComparer.OrdinalIgnoreCase);
        var details = plans.Select(p => Path.GetFileName(p.Source) + (p.ReplacedFiles.Count == 0 ? "（新增）" :
            " → 替换 " + string.Join("、", p.ReplacedFiles.Select(Path.GetFileName))));
        var message = XCL2.App.Services.Loc.F("Str_Legacy_065fd8642fae91b7", "将安装 {0} 个模组到：\n{1}\n\n{2}\n\n同名或同模组 ID 的旧包将被替换，不创建编号副本；已禁用模组保持禁用。", (plans.Count), (modsDir), (string.Join("\n", details)));
        if (plans.Count < files.Length) message += XCL2.App.Services.Loc.T("Str_Legacy_1574908b12e4c279", "\n本批同一模组的多个版本仅安装最后一个。");
        if (await MessageBoxDialog.ShowConfirmAsync(message, XCL2.App.Services.Loc.T("Str_Legacy_d5bd79d9833328ec", "确认安装模组"), XCL2.App.Services.Loc.T("Str_Legacy_0454eebaab3b50b2", "安装并替换")) != true)
            return null;
        return plans.ToDictionary(p => p.Source, StringComparer.OrdinalIgnoreCase);
    }
}
