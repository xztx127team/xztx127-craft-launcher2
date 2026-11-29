using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using XCL2.App.Models;

namespace XCL2.App.Views;

public partial class BubbleVm
{
    private readonly List<AiAssistantActivity> _activitySnapshots = new();
    private readonly Dictionary<string, AiActivityVm> _activityViews = new(StringComparer.Ordinal);
    public ObservableCollection<AiActivityVm> ReasoningActivities { get; } = new();
    private bool _showThinking = true;
    public string ThinkingStatusText => ReasoningActivities.Count == 0 ? XCL2.App.Services.Loc.T("Str_Legacy_98cd514ce938855b", "等待接口返回公开思考内容…") : "";
    public Visibility ReasoningVisibility => ReasoningActivities.Count > 0 || IsGenerating && _showThinking ? Visibility.Visible : Visibility.Collapsed;
    public ObservableCollection<AiActivityVm> VisibleActivities { get; } = new();
    public Visibility ActivitiesVisibility => VisibleActivities.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string ActivitiesHeader => XCL2.App.Services.Loc.F("Str_Legacy_e17d6eb90f2a7347", "执行过程 · {0} 项", (VisibleActivities.Count));
    public string ReasoningAvailabilityHint { get; private set; } = "";
    public Visibility ReasoningAvailabilityVisibility => string.IsNullOrEmpty(ReasoningAvailabilityHint)
        ? Visibility.Collapsed : Visibility.Visible;

    public void LoadActivities(IEnumerable<AiAssistantActivity>? activities, AiAssistantConfig config, bool keepViews = false)
    {
        _activitySnapshots.Clear();
        if (!keepViews)
        {
            _activityViews.Clear();
            VisibleActivities.Clear();
            ReasoningActivities.Clear();
        }
        if (activities != null)
            _activitySnapshots.AddRange(activities.Select(activity => activity.Clone()));
        RefreshActivities(config);
    }

    public void UpdateActivity(AiAssistantActivity activity, AiAssistantConfig config, bool refresh)
    {
        var snapshot = activity.Clone();
        int index = _activitySnapshots.FindIndex(existing => existing.Id == snapshot.Id);
        if (index < 0) _activitySnapshots.Add(snapshot);
        else _activitySnapshots[index] = snapshot;
        if (refresh) RefreshActivities(config);
    }

    public void RefreshActivities(AiAssistantConfig config)
    {
        _showThinking = config.ShowReasoning || config.ShowReasoningSummary;
        var thoughts = _activitySnapshots.Where(activity => activity.IsVisible(config) && activity.Kind is AiActivityKind.Reasoning or AiActivityKind.ReasoningSummary).ToList();
        var thoughtIds = thoughts.Select(a => a.Id).ToHashSet();
        for (int i = ReasoningActivities.Count - 1; i >= 0; i--) if (!thoughtIds.Contains(ReasoningActivities[i].Id)) ReasoningActivities.RemoveAt(i);
        foreach (var snapshot in thoughts)
        {
            if (!_activityViews.TryGetValue(snapshot.Id, out var view)) { view = new AiActivityVm(snapshot); _activityViews[snapshot.Id] = view; }
            else view.Update(snapshot);
            if (!ReasoningActivities.Contains(view)) ReasoningActivities.Add(view);
        }
        Raise(nameof(ReasoningVisibility));
        Raise(nameof(ThinkingStatusText));
        var visible = _activitySnapshots.Where(activity => activity.IsVisible(config)).ToList();
        var visibleIds = new HashSet<string>(visible.Select(activity => activity.Id), StringComparer.Ordinal);
        for (int index = VisibleActivities.Count - 1; index >= 0; index--)
            if (!visibleIds.Contains(VisibleActivities[index].Id)) VisibleActivities.RemoveAt(index);

        for (int index = 0; index < visible.Count; index++)
        {
            var snapshot = visible[index];
            if (!_activityViews.TryGetValue(snapshot.Id, out var view))
            {
                view = new AiActivityVm(snapshot);
                _activityViews[snapshot.Id] = view;
            }
            else view.Update(snapshot);
            int existingIndex = VisibleActivities.IndexOf(view);
            if (existingIndex < 0) VisibleActivities.Insert(index, view);
            else if (existingIndex != index) VisibleActivities.Move(existingIndex, index);
        }
        RefreshReplyParts();
        Raise(nameof(ActivitiesVisibility));
        Raise(nameof(ActivitiesHeader));
        var missing = new List<string>();
        if (IsAssistantMessage && OriginalMessage != null && !string.IsNullOrWhiteSpace(OriginalMessage.ModelUsed))
        {
            if (config.ShowReasoningSummary && !_activitySnapshots.Any(activity => activity.Kind == AiActivityKind.ReasoningSummary))
                missing.Add("思考过程摘要");
            if (config.ShowReasoning && !_activitySnapshots.Any(activity => activity.Kind == AiActivityKind.Reasoning))
                missing.Add("思考过程");
        }
        ReasoningAvailabilityHint = missing.Count > 0 ? $"本次接口未返回{string.Join(" / ", missing)}。" : "";
        Raise(nameof(ReasoningAvailabilityHint));
        Raise(nameof(ReasoningAvailabilityVisibility));
    }
}
