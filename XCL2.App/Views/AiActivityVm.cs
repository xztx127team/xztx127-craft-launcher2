using System.ComponentModel;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>只呈现服务上报的真实快照；公开思考内容完整保留，使用可滚动抽屉展示。</summary>
public sealed class AiActivityVm : INotifyPropertyChanged
{
    private AiAssistantActivity _snapshot;
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Id => _snapshot.Id;
    public int? ReplyTextOffset => _snapshot.ReplyTextOffset;
    public AiActivityKind Kind => _snapshot.Kind;
    public AiActivityStatus Status => _snapshot.Status;
    // Classify from actual activity metadata, not from visible prose or command arguments.
    internal bool IsSearchOperation => Kind == AiActivityKind.Tool && !IsToolDocumentation &&
        (Title.StartsWith("查找 AI 工具", StringComparison.Ordinal) ||
         Title.Contains("搜索", StringComparison.Ordinal) ||
         Title.Split('·').Last().Trim().Split('_').Contains("search", StringComparer.OrdinalIgnoreCase));
    internal bool IsToolDocumentation => Kind == AiActivityKind.Tool && Title.StartsWith("读取工具说明", StringComparison.Ordinal);
    internal bool IsComputerOperation => Kind == AiActivityKind.Command && Title == "操作电脑";
    internal bool IsFileModification => Kind == AiActivityKind.CodeChange || Kind == AiActivityKind.FileEdit && HasFilePath;
    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set { if (_isExpanded == value) return; _isExpanded = value; PropertyChanged?.Invoke(this, new(nameof(IsExpanded))); PropertyChanged?.Invoke(this, new(nameof(DisclosureHint))); }
    }
    public bool IsReasoning => _snapshot.Kind is AiActivityKind.Reasoning or AiActivityKind.ReasoningSummary;
    public bool IsOperation => !IsReasoning;
    public bool IsThinking => IsReasoning && IsRunning;
    public string HeaderLabel => IsReasoning ? _snapshot.Status switch
    {
        AiActivityStatus.Pending or AiActivityStatus.Running => "正在思考",
        AiActivityStatus.Completed => "已思考",
        AiActivityStatus.Cancelled => "思考已停止",
        _ => "思考已中断"
    } : KindLabel;
    public string HeaderStatusLabel => IsReasoning ? "" : StatusLabel;
    public string DisclosureHint => IsExpanded ? "点击收起" : "点击查看过程";
    public string Title => string.IsNullOrWhiteSpace(_snapshot.Title) ? KindLabel : _snapshot.Title;
    public string KindLabel => _snapshot.Kind switch
    {
        AiActivityKind.SubAgent => XCL2.App.Services.Loc.T("Str_Legacy_db74ee3d556bf900", "子智能体"),
        AiActivityKind.CodeChange => XCL2.App.Services.Loc.T("Str_Legacy_40d044d6a079f662", "代码修改"),
        AiActivityKind.FileEdit => XCL2.App.Services.Loc.T("Str_Legacy_df650b70dc1bccea", "修改文件"),
        AiActivityKind.Tool => Loc.T("Str_AiChat_ToolCall", "工具调用"),
        AiActivityKind.Command => XCL2.App.Services.Loc.T("Str_Legacy_6d590f88fbfc1934", "执行命令"),
        AiActivityKind.ReasoningSummary => XCL2.App.Services.Loc.T("Str_Legacy_3fb7d3e359a985eb", "思考过程摘要 · 供应商公开内容"),
        AiActivityKind.Reasoning => XCL2.App.Services.Loc.T("Str_Legacy_5cd35d9a1213a747", "思考过程 · 供应商公开内容"),
        AiActivityKind.RequestParameters => XCL2.App.Services.Loc.T("Str_Legacy_c479c4650437eeea", "实际请求参数"),
        AiActivityKind.ParameterCorrection => "自动参数修正",
        _ => XCL2.App.Services.Loc.T("Str_Legacy_b32c2fb924349ca3", "执行记录")
    };
    public bool IsRunning => _snapshot.Status == AiActivityStatus.Running;
    public string StatusLabel => _snapshot.Status switch
    {
        AiActivityStatus.Pending => XCL2.App.Services.Loc.T("Str_Legacy_d37bd9fbc78e5bbd", "等待中"),
        AiActivityStatus.Running => XCL2.App.Services.Loc.T("Str_Legacy_6e0d701210f982fc", "进行中"),
        AiActivityStatus.Completed => XCL2.App.Services.Loc.T("Str_Legacy_aeeb902fd37a5a0c", "已完成"),
        AiActivityStatus.Failed => XCL2.App.Services.Loc.T("Str_Status_Failed", "失败"),
        AiActivityStatus.Denied => XCL2.App.Services.Loc.T("Str_Legacy_ae3c676952e0be58", "未获授权"),
        AiActivityStatus.Cancelled => XCL2.App.Services.Loc.T("Str_Legacy_f2a9a78f242877de", "已停止"),
        _ => ""
    };
    public string Details => _snapshot.Kind is AiActivityKind.Reasoning or AiActivityKind.ReasoningSummary
        ? _snapshot.Details ?? "" : Limit(_snapshot.Details, 16000);
    public string FilePath => _snapshot.FilePath ?? "";
    public string Command => Limit(string.IsNullOrEmpty(_snapshot.CommandConversion) ? _snapshot.Command
        : XCL2.App.Services.Loc.F("Str_Legacy_233eca27f5a07040", "{0}\n\n原命令：\n{1}\n\nWindows 命令：\n{2}", (_snapshot.CommandConversion), (_snapshot.OriginalCommand), (_snapshot.Command)), 16000);
    public string BeforeCode => Limit(_snapshot.BeforeCode, 24000);
    public string AfterCode => Limit(_snapshot.AfterCode, 24000);
    public bool HasFileDiff => _snapshot.FileDiff != null;
    public AiFileDiff? FileDiff => _snapshot.FileDiff;
    public string FileDiffHeader => _snapshot.FileDiff == null ? XCL2.App.Services.Loc.T("Str_Legacy_7b0a38f192498965", "文件变更") :
        XCL2.App.Services.Loc.F("Str_Legacy_9c140b2079852b4e", "{0} · {1} 修改 / +{2} / −{3}", ((_snapshot.FileDiff.ChangeKind == AiFileChangeKind.Created ? "创建文件" : _snapshot.FileDiff.ChangeKind == AiFileChangeKind.Deleted ? "删除文件" : "文件差异")), (_snapshot.FileDiff.ModifiedLines), (_snapshot.FileDiff.AddedLines), (_snapshot.FileDiff.DeletedLines));
    public bool HasFileDiffNotice => !string.IsNullOrWhiteSpace(_snapshot.FileDiff?.Notice);
    public string ModelLabel => XCL2.App.Services.Loc.F("Str_Legacy_6658491ae0e5853a", "模型：{0}", ((_snapshot.Model ?? "")));
    public bool HasDetails => !string.IsNullOrWhiteSpace(_snapshot.Details);
    public bool HasFilePath => !string.IsNullOrWhiteSpace(_snapshot.FilePath);
    public bool HasCommand => !string.IsNullOrWhiteSpace(_snapshot.Command);
    public bool HasBeforeCode => _snapshot.BeforeCode != null && !HasFileDiff;
    public bool HasAfterCode => _snapshot.AfterCode != null && !HasFileDiff;
    public bool HasModel => !string.IsNullOrWhiteSpace(_snapshot.Model);
    public string BeforeLabel => _snapshot.BeforeCode?.Length == 0 ? XCL2.App.Services.Loc.T("Str_Legacy_6e12391f785149d5", "修改前（空文件 / 新文件）") : XCL2.App.Services.Loc.T("Str_Legacy_5ae1f891c2b9cced", "修改前");
    public string AfterLabel => _snapshot.AfterCode?.Length == 0 ? XCL2.App.Services.Loc.T("Str_Legacy_d971dadc71f7d0fb", "修改后（空文件）") : XCL2.App.Services.Loc.T("Str_Legacy_de6ec618d2e97151", "修改后");

    public AiActivityVm(AiAssistantActivity snapshot)
    {
        _snapshot = snapshot;
        IsExpanded = false;
    }

    public void Update(AiAssistantActivity snapshot)
    {
        if (ReferenceEquals(_snapshot, snapshot)) return;
        _snapshot = snapshot;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    private static string Limit(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return text.Length <= maxLength ? text : text[..maxLength] + "\n…内容较长，此处仅显示前半部分。";
    }
}
