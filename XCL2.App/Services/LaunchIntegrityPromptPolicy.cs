namespace XCL2.App.Services;

/// <summary>Keeps confirmed file failures separate from checks that could not establish a result.</summary>
internal static class LaunchIntegrityPromptPolicy
{
    internal sealed record Notice(IReadOnlyList<string> MissingFiles, IReadOnlyList<string> BlockingErrors,
        IReadOnlyList<string> Warnings)
    {
        internal bool ShouldPrompt => MissingFiles.Count > 0 || BlockingErrors.Count > 0;
        internal bool CanContinue => BlockingErrors.Count == 0;
        internal string Title => CanContinue ? "启动文件检查发现问题" : "暂时无法构造启动命令";
        internal string Summary => CanContinue
            ? $"发现 {MissingFiles.Count} 项文件问题。可以下载补全，也可以继续使用现有文件；只有选择取消才会放弃本次启动。"
            : "启动入口或路径存在明确错误，请先修正这些问题。此类错误与普通依赖缺失不同，当前无法构造可执行的启动命令。";
        internal IReadOnlyList<string> Details => BlockingErrors.Concat(MissingFiles)
            .Concat(Warnings.Select(warning => "未能确认：" + warning)).ToArray();
    }

    internal static Notice Create(IEnumerable<string> missingFiles, IEnumerable<string> blockingErrors,
        IEnumerable<string> warnings)
    {
        static string[] Clean(IEnumerable<string> values) => values.Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        return new(Clean(missingFiles), Clean(blockingErrors), Clean(warnings));
    }
}
