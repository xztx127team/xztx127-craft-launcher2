using System.Collections.ObjectModel;
using System.ComponentModel;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public sealed class AiReplyTextVm : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Text { get; private set; } = "";
    public bool Streaming { get; private set; }

    internal void Set(ReadOnlySpan<char> text, bool streaming)
    {
        if (!text.SequenceEqual(Text.AsSpan()))
        {
            Text = text.ToString();
            PropertyChanged?.Invoke(this, new(nameof(Text)));
        }
        if (Streaming != streaming)
        {
            Streaming = streaming;
            PropertyChanged?.Invoke(this, new(nameof(Streaming)));
        }
    }
}

/// <summary>A disclosure for a contiguous run of activity cards; never contains answer text.</summary>
public sealed class AiExecutionGroupVm : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<AiActivityVm> Activities { get; } = new();
    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            PropertyChanged?.Invoke(this, new(nameof(IsExpanded)));
        }
    }
    public string Header { get; private set; } = "";

    internal void Refresh(IReadOnlyList<AiActivityVm> activities)
    {
        AiReplyTimeline.Sync(Activities, activities);
        var completed = activities.Where(a => a.Status == AiActivityStatus.Completed).ToArray();
        var labels = new List<string>();
        bool searched = completed.Any(a => a.IsSearchOperation);
        bool ranCommand = completed.Any(a => a.Kind == AiActivityKind.Command && !a.IsComputerOperation);
        if (searched) labels.Add(Loc.T("Str_AiGroup_Search", "搜索了信息"));
        if (completed.Any(a => a.Kind == AiActivityKind.Tool && !a.IsSearchOperation && !a.IsToolDocumentation))
            labels.Add(Loc.T("Str_AiGroup_Tool", "运行了工具"));
        if (completed.Any(a => a.IsFileModification)) labels.Add(Loc.T("Str_AiGroup_File", "修改了文件"));
        if (completed.Any(a => a.IsComputerOperation)) labels.Add(Loc.T("Str_AiGroup_Computer", "操作了电脑"));
        if (completed.Any(a => a.Kind == AiActivityKind.SubAgent)) labels.Add(Loc.T("Str_AiGroup_Agent", "调用了子智能体"));
        if (ranCommand) labels.Add(Loc.T("Str_AiGroup_Command", "执行了命令"));
        if (labels.Count == 0)
        {
            if (completed.Any(a => a.IsReasoning)) labels.Add(Loc.T("Str_AiGroup_Thought", "已思考"));
            else if (completed.Any(a => a.IsToolDocumentation)) labels.Add(Loc.T("Str_AiGroup_Docs", "读取了工具说明"));
            else if (completed.Any(a => a.Kind == AiActivityKind.ParameterCorrection)) labels.Add(Loc.T("Str_AiGroup_Correction", "修正了参数"));
            else if (completed.Any(a => a.Kind == AiActivityKind.RequestParameters)) labels.Add(Loc.T("Str_AiGroup_Request", "记录了请求参数"));
            else if (completed.Length > 0) labels.Add(Loc.T("Str_AiGroup_Done", "完成了操作"));
        }
        int active = activities.Count(a => a.Status is AiActivityStatus.Pending or AiActivityStatus.Running);
        int failed = activities.Count(a => a.Status == AiActivityStatus.Failed);
        int denied = activities.Count(a => a.Status == AiActivityStatus.Denied);
        int cancelled = activities.Count(a => a.Status == AiActivityStatus.Cancelled);
        // Only completed activities are described in the past tense. Denied, failed and
        // cancelled calls cannot turn into a misleading successful summary.
        string summary = labels.Count switch
        {
            0 => active > 0 ? Loc.T("Str_AiGroup_Active", "正在执行") : Loc.T("Str_AiGroup_Record", "执行记录"),
            1 => labels[0],
            2 when searched && ranCommand => Loc.T("Str_AiGroup_SearchCommand", "搜索并执行了命令"),
            _ => Loc.F("Str_AiGroup_Join", "{0}并{1}", string.Join(Loc.T("Str_AiGroup_Separator", "、"), labels.Take(labels.Count - 1)), labels[^1])
        };
        if (active > 0 && labels.Count > 0) summary += " · " + Loc.T("Str_AiGroup_Active", "正在执行");
        if (failed > 0) summary += " · " + Loc.F("Str_AiGroup_Failed", "{0} 项失败", failed);
        if (denied > 0) summary += " · " + Loc.F("Str_AiGroup_Denied", "{0} 项未获授权", denied);
        if (cancelled > 0) summary += " · " + Loc.F("Str_AiGroup_Cancelled", "{0} 项已停止", cancelled);
        summary += " · " + Loc.F("Str_AiGroup_Count", "{0} 项", activities.Count);
        if (Header != summary)
        {
            Header = summary;
            PropertyChanged?.Invoke(this, new(nameof(Header)));
        }
    }
}

internal sealed class AiReplyTimeline
{
    internal ObservableCollection<object> ReplyParts { get; } = new();
    private readonly Dictionary<string, AiReplyTextVm> _textAfterActivity = new(StringComparer.Ordinal);

    // Activity and group VMs stay stable as streaming snapshots arrive. Text is always
    // an independent top-level part, including whitespace and partial streaming text.
    internal void Refresh(string displayContent, IReadOnlyList<AiActivityVm> visibleActivities, bool isGenerating)
    {
        var expected = new List<object>();
        var previousGroups = new Dictionary<string, AiExecutionGroupVm>(StringComparer.Ordinal);
        foreach (var group in ReplyParts.OfType<AiExecutionGroupVm>())
            foreach (var activity in group.Activities) previousGroups[activity.Id] = group;
        var reused = new HashSet<AiExecutionGroupVm>();
        var run = new List<AiActivityVm>();
        int start = 0;
        string precedingId = "";
        void FlushGroup()
        {
            if (run.Count == 0) return;
            // Reuse a group if any original card is still in it, even when a late
            // earlier card appears. If a stream splits a group, reuse at most once.
            AiExecutionGroupVm? group = null;
            foreach (var activity in run)
                if (previousGroups.TryGetValue(activity.Id, out var existing) && reused.Add(existing))
                { group = existing; break; }
            group ??= new AiExecutionGroupVm();
            group.Refresh(run);
            expected.Add(group);
            run.Clear();
        }
        void AddText(int end, bool streaming)
        {
            if (end <= start) return;
            FlushGroup();
            if (!_textAfterActivity.TryGetValue(precedingId, out var part))
                _textAfterActivity[precedingId] = part = new AiReplyTextVm();
            part.Set(displayContent.AsSpan(start, end - start), streaming);
            expected.Add(part);
            start = end;
        }
        // Each distinct visible text boundary begins a new execution group. A legacy
        // activity with no offset remains AFTER the visible answer, never before it.
        foreach (var activity in visibleActivities.Select((view, index) => (view, index))
                     .OrderBy(item => item.view.ReplyTextOffset ?? displayContent.Length)
                     .ThenBy(item => item.index).Select(item => item.view))
        {
            int boundary = Math.Clamp(activity.ReplyTextOffset ?? displayContent.Length, start, displayContent.Length);
            AddText(boundary, false);
            run.Add(activity);
            precedingId = activity.Id;
        }
        AddText(displayContent.Length, isGenerating);
        FlushGroup();
        Sync(ReplyParts, expected);
    }

    internal static void Sync<T>(ObservableCollection<T> target, IReadOnlyList<T> expected) where T : class
    {
        for (int i = 0; i < expected.Count; i++)
        {
            if (i < target.Count && ReferenceEquals(expected[i], target[i])) continue;
            int oldIndex = target.IndexOf(expected[i]);
            if (oldIndex < 0) target.Insert(i, expected[i]);
            else target.Move(oldIndex, i);
        }
        while (target.Count > expected.Count) target.RemoveAt(target.Count - 1);
    }
}
