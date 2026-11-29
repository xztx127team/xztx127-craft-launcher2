namespace XCL2.App.Views;

/// <summary>聊天页、崩溃分析浮层和 AI 设置共用的联网搜索开启确认。</summary>
internal static class AiWebSearchConfirmation
{
    internal const string Notice = "部分模型供应商不支持联网搜索，这里建议不要打开。";

    internal static bool ConfirmEnable()
    {
        // 默认保留“否”；只有明确选择“确认打开”才启用联网搜索。
        return MessageBoxDialog.ShowCustomYesNo(Notice, XCL2.App.Services.Loc.T("Str_Legacy_c41b7d7063d304ea", "确认打开联网搜索"), XCL2.App.Services.Loc.T("Str_Common_No", "否"), XCL2.App.Services.Loc.T("Str_Legacy_af1857f412af6d23", "确认打开"),
            rightIsPrimary: false);
    }
}
