using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>主内容区 AI 助手：左侧本地会话历史，右侧聊天；模型路由固定在顶部。</summary>
public partial class AiAssistantPanel : UserControl
{
    public event EventHandler? CloseRequested;
    public event EventHandler? SettingsRequested;

    private AiAssistantService? _service;
    private AiAssistantConfig _config = new();
    private AiChatSession _session = new();
    private readonly ObservableCollection<BubbleVm> _bubbles = new();
    private bool _sending;
    private readonly SearchCompositionGate _inputComposition;
    private bool _overlayClosed;
    private readonly CancellationTokenSource _prewarmCancellation = new();
    private Task _prewarmTask = Task.CompletedTask;
    internal bool RequireCrashLogPermission { get; set; }
    internal bool SuppressPrewarm { get; set; }
    internal bool AnalysisOnly { get; set; }
    private bool _suppressRoutingSelection;
    private bool _suppressModelSelection;
    private bool _suppressReasoningSelection;
    private bool _suppressWorkModeSelection;
    private bool _suppressHistorySelection;
    private bool _confirmingWebSearch;
    private MainWindow? _owner;
    private readonly System.Windows.Threading.DispatcherTimer _waitTimer = new() { Interval = TimeSpan.FromSeconds(1) };


    public AiAssistantPanel()
    {
        InitializeComponent();
        RoundedWindowService.ClipContent(this);
        MessagesItemsControl.ApplyTemplate();
        MessagesScroll = (ScrollViewer)MessagesItemsControl.Template.FindName("PART_TranscriptScroll", MessagesItemsControl);
        InitializeTranscriptScroll();
        Unloaded += (_, _) => CloseToolSettings();
        MessagesItemsControl.ItemsSource = _bubbles;
        PendingAttachmentsItemsControl.ItemsSource = PendingAttachments;
        _inputComposition = new SearchCompositionGate(InputTextBox, () => true, UpdateSendAvailability, UpdateSendAvailability);
        InputTextBox.TextChanged += (_, _) => UpdateSendAvailability();
        PendingAttachments.CollectionChanged += (_, _) => UpdateSendAvailability();
        UpdateSendAvailability();
        _waitTimer.Tick += (_, _) => UpdateWaitHint();
    }

    private void UserControl_Loaded(object sender, RoutedEventArgs e)
    {
        _owner = Window.GetWindow(this) as MainWindow;
        InitializeWorkspace();
        if (!IsSideDrawerView) _owner?.UpdateAiFloatingButtonVisibility(false);
        RememberCurrentSession();
        if (_sending && CurrentRun?.Cancellation.IsCancellationRequested == false) { _waitTimer.Start(); UpdateWaitHint(); }
        RefreshActivityVisibility();
        FollowLatest();

        // 打开 AI 助手页面时预拉一次内置公共密钥并落盘缓存（已有缓存时内部会直接跳过），
        // 避免后续每次发消息都现拉一次。失败不影响页面正常打开，发消息时会自动兜底重拉。
        if (AiModelIds.GetCatalog(_config).Any(model => model.ProviderId == "builtin"))
            _ = BuiltInAiDefaults.PrefetchAsync();
    }

    private void UserControl_Unloaded(object sender, RoutedEventArgs e)
    {

        _waitTimer.Stop();
        if (!IsSideDrawerView) _owner?.UpdateAiFloatingButtonVisibility(true);
    }

    /// <summary>首次接入服务；优先恢复上次真正打开的会话，而不是简单取“最近修改的一条”。</summary>
    public void Attach(AiAssistantService service, AiAssistantConfig config)
    {
        _service = service;
        _service.ConfirmAccessRequest = ConfirmAiAccessRequest;
        _service.ReviewFileChange = (change, diff) => AiWorkbenchDialogs.Review(Window.GetWindow(this), change, diff);
        // 模型发起 XCL2_ASK 时，在输入框位置弹出提问卡片，等用户作答后再继续。
        _service.AskQuestionAsync = ShowQuestionAsync;
        ApplyConfig(config);

        AiChatSession? saved = null;
        if (!string.IsNullOrWhiteSpace(_config.LastSessionId))
            saved = _service.LoadSession(_config.LastSessionId!);
        _session = saved ?? _service.ListSessions().FirstOrDefault() ?? _service.CreateNewSession();
        _config.LastSessionId = _session.Id;
        RebuildBubbles();
        RefreshHistory();

        // 设置里的"打开 AI 助手时预热系统提示词"开关：每次真正打开该页面（Attach 只在
        // 页面被导航/创建时调用一次，不含设置保存后的 ApplyConfig 热更新）就在后台悄悄发
        // 一次预热请求，不等待、不展示、不影响页面其它初始化。fire-and-forget 用 _ = 忽略
        // 返回的 Task——WarmUpAsync 内部已经吞掉了所有异常，这里不需要再 catch 一次。
        if (!SuppressPrewarm && !_config.EffectiveTokenSaverMode && _config.PrewarmSystemPromptOnOpen)
            _prewarmTask = _service.WarmUpAsync(_prewarmCancellation.Token);
    }

    /// <summary>
    /// 显示 AI 提问卡片（覆盖输入框）并等待作答。作答期间禁用输入区，避免用户同时在底下打字发送。
    /// 返回 null = 用户点了“忽略”；用户点“停止”会让 ct 取消 → 抛 OperationCanceledException，
    /// 由 GenerateAsync 现有的取消分支处理。
    /// </summary>
    private async Task<AiQuestionAnswer?> ShowQuestionAsync(AiQuestionSet set, CancellationToken ct)
    {
        InputArea.IsEnabled = false;
        try
        {
            ScrollToBottom();
            using var notice = AiAttentionService.Track(() => AiInteractionWindow,
                () => IsLoaded && IsVisible, XCL2.App.Services.Loc.T("Str_Legacy_920e59de30225069", "AI 助手正在询问"),
                string.Join("\n", set.Questions.Select(q => q.Text)), () => ActivateAiInteraction(null));
            return await QuestionCard.AskAsync(set, ct);
        }
        finally
        {
            InputArea.IsEnabled = true;
        }
    }

    /// <summary>热更新设置，不重建/切换当前 Session。</summary>
    public void ApplyConfig(AiAssistantConfig config)
    {
        // 设置面板返回的是新对象；如果它来自旧版本没有带 LastSessionId，保住当前会话。
        if (string.IsNullOrWhiteSpace(config.LastSessionId) && !string.IsNullOrWhiteSpace(_session.Id))
            config.LastSessionId = _session.Id;

        var enteringOfflineMode = !_config.EffectivePseudoAiMode && config.EffectivePseudoAiMode;
        // Attach applies config before a real session is restored. Do not manufacture a
        // transition notice for the temporary placeholder session at initial attach.
        if (_session.Messages.Count > 0)
            QueueModeSwitchNotice(_config.WorkMode, config.WorkMode);
        _config = config;
        if (enteringOfflineMode)
        {
            _uploadCts?.Cancel();
            foreach (var activeRun in _runningSessions.Values.Where(item => !item.Completed).ToList())
                activeRun.Cancellation.Cancel();
        }
        if (config.EffectiveTokenSaverMode && !_prewarmTask.IsCompleted) _prewarmCancellation.Cancel();
        if (CurrentRun is { } run) run.SetWorkMode(config.WorkMode);
        _sessionWorkModes[_session.Id] = AiWorkModePolicy.Normalize(config.WorkMode);
        NormalizeConfigModels();
        _service?.UpdateConfig(_config);

        ComposerShortcutText.SetResourceReference(TextBlock.TextProperty, config.SendWithCtrlEnter ? "Str_AiSettings_CtrlEnter" : "Str_Legacy_15bbe5c7caa96d58");
        InputTextBox.SetResourceReference(ToolTipProperty, config.SendWithCtrlEnter ? "Str_AiSettings_CtrlEnter" : "Str_Legacy_0fdf474aef160370");
        SendButton.SetResourceReference(ToolTipProperty, config.SendWithCtrlEnter ? "Str_AiSettings_CtrlEnter" : "Str_Legacy_b450283191e61a04");
        WebSearchCheck.IsChecked = _config.EnableWebSearch;
        RefreshRoutingUi();
        RefreshModelCatalog();
        RefreshReasoningUi();
        RefreshWorkModeUi();
        UpdateRoutingText();
        UpdateConfigHint();
        if (_config.EffectivePseudoAiMode) RouteStatusText.Text = AiOfflineAnswerPolicy.LocalModelName;
        RefreshUploadState();
        UpdateTokenBadge();
        RefreshActivityVisibility();
        RefreshTaskSelection();
        RefreshTaskUi();
    }

    public async Task SubmitExternalPromptAsync(string text, string sessionTitle = "日志分析", bool isCrashLogContext = false)
    {
        if (_service == null || _sending || string.IsNullOrWhiteSpace(text)) return;
        SwitchToSession(_service.CreateNewSession(string.IsNullOrWhiteSpace(sessionTitle) ? "日志分析" : sessionTitle));
        RememberCurrentSession();
        RebuildBubbles();
        RefreshHistory();
        InputTextBox.Text = text;
        await SendCurrentInputAsync(isCrashLogContext);
    }

    /// <summary>独立分析浮层真正关闭时取消它自己的请求；普通页面切换仍保持原有后台生成行为。</summary>
    internal async Task StopForOverlayCloseAsync()
    {
        _overlayClosed = true;
        _prewarmCancellation.Cancel();
        _elevationSessions.Clear();
        _uploadCts?.Cancel();
        DiscardAllAttachmentDrafts();
        _waitTimer.Stop();
        var runs = _runningSessions.Values.ToArray();
        foreach (var run in runs) run.Cancellation.Cancel();
        await Task.WhenAll(runs.Select(run => run.Completion.Task).Append(_prewarmTask));
    }

    private string ModelDisplayName(string? modelKey)
    {
        var model = AiModelIds.FindInCatalog(_config, modelKey);
        return model == null ? AiModelIds.GetDisplayName(_config, modelKey)
            : string.IsNullOrWhiteSpace(model.ProviderName) ? model.DisplayName : model.ProviderName + " · " + model.DisplayName;
    }

    private void NormalizeConfigModels()
    {
        _config.CustomModels ??= new List<AiModelDefinition>();
        var catalog = AiModelIds.GetCatalog(_config);
        if (catalog.Count == 0) return;

        string Pick(string? value, string builtInFallback)
        {
            var match = AiModelIds.FindInCatalog(_config, value);
            if (match != null) return match.ModelKey;
            var fallback = catalog.FirstOrDefault(m => m.ProviderId == "builtin" && string.Equals(m.Id, builtInFallback, StringComparison.OrdinalIgnoreCase));
            return fallback?.ModelKey ?? catalog[0].ModelKey;
        }

        _config.NormalModelId = Pick(_config.NormalModelId, AiModelIds.Nemotron35Lightning);
        _config.ExpertModelId = Pick(_config.ExpertModelId, AiModelIds.MimoV25);
        _config.SelectedModel = Pick(_config.SelectedModel, AiModelIds.Nemotron35Lightning);
        _config.AutoModelRouting = _config.RoutingMode == AiRoutingMode.Auto;
    }

    private void RefreshRoutingUi()
    {
        _suppressRoutingSelection = true;
        try
        {
            foreach (ComboBoxItem item in RoutingModeCombo.Items)
            {
                if (item.Tag is string tag && Enum.TryParse<AiRoutingMode>(tag, out var mode) && mode == _config.RoutingMode)
                {
                    RoutingModeCombo.SelectedItem = item;
                    return;
                }
            }
            RoutingModeCombo.SelectedIndex = 0;
        }
        finally { _suppressRoutingSelection = false; }
    }

    private void RefreshModelCatalog()
    {
        var catalog = AiModelIds.GetCatalog(_config);
        _suppressModelSelection = true;
        try
        {
            ModelCombo.ItemsSource = catalog.Where(ModelMatchesSearch).ToList();
            ModelCombo.SelectedValue = catalog.Any(m => string.Equals(m.ModelKey, _config.SelectedModel, StringComparison.OrdinalIgnoreCase))
                ? _config.SelectedModel
                : catalog.FirstOrDefault()?.ModelKey;
        }
        finally { _suppressModelSelection = false; }
        UpdateModelSelectionState();
    }

    /// <summary>只有“指定模型”模式允许在聊天页改模型；自动/普通/专家完全由设置页的默认模型决定。</summary>
    private void UpdateModelSelectionState()
    {
        bool manual = _config.RoutingMode == AiRoutingMode.SpecificModel || IsFloatingBetaView;
        ModelCombo.Visibility = manual ? Visibility.Visible : Visibility.Collapsed;
        ResolvedModelBorder.Visibility = manual ? Visibility.Collapsed : Visibility.Visible;
        ModelCombo.IsEnabled = manual && !_sending;
        if (!ModelCombo.IsEnabled) ModelCombo.IsDropDownOpen = false;

        var normal = ModelDisplayName(_config.NormalModelId);
        var expert = ModelDisplayName(_config.ExpertModelId);
        ResolvedModelText.Text = _config.RoutingMode switch
        {
            AiRoutingMode.Normal => XCL2.App.Services.Loc.F("Str_Legacy_b4f7e752b33538ca", "由设置决定：{0}", (normal)),
            AiRoutingMode.Expert => XCL2.App.Services.Loc.F("Str_Legacy_b4f7e752b33538ca", "由设置决定：{0}", (expert)),
            _ => XCL2.App.Services.Loc.F("Str_Legacy_afdeb53e2b0f8f46", "自动：普通 {0} / 专家 {1}", (normal), (expert))
        };
    }

    private void RefreshHistory()
    {
        if (_service == null) return;
        List<AiChatSession> sessions;
        try { sessions = _service.ListSessions(); }
        catch (Exception ex)
        {
            ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_ed461531bcacfb60", "读取会话历史失败：{0}", (ex.Message)));
            sessions = new List<AiChatSession>();
        }
        var items = sessions.Where(s => !_unsavedSessions.ContainsKey(s.Id)).Concat(_unsavedSessions.Values)
            .OrderByDescending(s => s.UpdatedUtc)
            .Select(s => new AiSessionListItemVm(s, _runningSessions.ContainsKey(s.Id)))
            .ToList();

        _suppressHistorySelection = true;
        try
        {
            HistoryListBox.ItemsSource = items;
            HistoryListBox.SelectedItem = items.FirstOrDefault(x => x.Session.Id == _session.Id);
        }
        finally { _suppressHistorySelection = false; }
    }

    private void RebuildBubbles()
    {
        RefreshTaskUi();
        _bubbles.Clear();
        foreach (var m in _session.Messages.Where(m => m.Role != AiMessageRole.System))
            _bubbles.Add(BubbleVm.From(m, _config));
        if (CurrentRun is { } run)
        {
            run.Pending.RefreshActivities(_config);
            _bubbles.Add(run.Pending);
        }
        UpdateTokenBadge();
        FollowLatest();
    }

    private void UpdateWaitHint()
    {
        var elapsed = CurrentRun is { } active ? (long)active.Clock.Elapsed.TotalSeconds : 0;
        CurrentRun?.Pending.ShowElapsed(elapsed);
        if (CurrentRun is { } run)
        {
            var ms = run.Clock.ElapsedMilliseconds;
            var shouldShow = AiRunSilenceHints.ShouldShow(ms - run.SilenceTracker.LastVisibleOutputMilliseconds,
                _config.LongWaitHintSeconds, run.HasLiveRequest, run.WaitingForUser);
            if (!shouldShow) { run.Pending.SetQuietRunHint(null); run.LastHintRotationMilliseconds = -1; }
            else if (run.LastHintRotationMilliseconds < 0 || ms - run.LastHintRotationMilliseconds >= 10000)
            {
                run.Pending.SetQuietRunHint(run.SilenceHints.Next());
                run.LastHintRotationMilliseconds = ms;
            }
        }
        bool show = _sending && CurrentRun?.Cancellation.IsCancellationRequested == false && elapsed >= Math.Max(0, _config.LongWaitHintSeconds);
        LongWaitHintText.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show)
        {
            string duration = $"{elapsed / 3600:00}:{elapsed / 60 % 60:00}:{elapsed % 60:00}";
            LongWaitHintText.Text = XCL2.App.Services.Loc.F("Str_Legacy_36b01f91ef0017f6", "本轮已运行 {0} · {1}", (duration), (_config.LongWaitDescription));
        }
    }



    private async void SendButton_Click(object sender, RoutedEventArgs e) => await SendCurrentInputAsync();

    private async void InputTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (_inputComposition.IsComposing || e.Handled) return;
        if (e.Key == Key.Enter && Keyboard.Modifiers == (_config.SendWithCtrlEnter ? ModifierKeys.Control : ModifierKeys.None) && !_sending && !e.IsRepeat)
        {
            e.Handled = true;
            await SendCurrentInputAsync();
        }
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        // Resolve ownership at the moment of the click. Switching conversations or a
        // late background completion must never leave a shared cancellation alias.
        if (CurrentRun is not { Completed: false } run || run.Cancellation.IsCancellationRequested) return;
        RouteStatusText.Text = run.RouteStatus = XCL2.App.Services.Loc.T("Str_Legacy_742ff8ce66e9e08c", "正在停止生成…");
        StopButton.IsEnabled = false;
        run.Cancellation.Cancel();
    }

    private void RoutingModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressRoutingSelection) return;
        if (RoutingModeCombo.SelectedItem is not ComboBoxItem { Tag: string tag } ||
            !Enum.TryParse<AiRoutingMode>(tag, out var mode)) return;

        _config.RoutingMode = mode;
        _config.AutoModelRouting = mode == AiRoutingMode.Auto;
        RefreshReasoningUi();
        UpdateModelSelectionState();
        UpdateRoutingText();
        PersistQuickConfig();
    }

    private void ModelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressModelSelection || !IsFloatingBetaView && _config.RoutingMode != AiRoutingMode.SpecificModel) return;
        var selected = e.AddedItems.OfType<AiModelDefinition>().FirstOrDefault() ?? ModelCombo.SelectedItem as AiModelDefinition;
        if (selected == null || _sending) return;
        var modelId = selected.ModelKey;

        _config.SelectedModel = modelId;
        _config.AutoModelRouting = false;

        if (IsFloatingBetaView)
        {
            _config.RoutingMode = AiRoutingMode.SpecificModel;
            RefreshRoutingUi();
        }
        _service?.UpdateConfig(_config);
        RefreshReasoningUi();
        UpdateRoutingText();
        PersistQuickConfig();
    }

    private void QuickOption_Click(object sender, RoutedEventArgs e)
    {
        var enableWebSearch = WebSearchCheck.IsChecked == true;
        if (_confirmingWebSearch)
        {
            WebSearchCheck.IsChecked = _config.EnableWebSearch;
            return;
        }

        // Click 只来自主动操作；ApplyConfig 设置 IsChecked 不会触发此事件。
        if (enableWebSearch && !_config.EnableWebSearch)
        {
            _confirmingWebSearch = true;
            try
            {
                if (!AiWebSearchConfirmation.ConfirmEnable())
                {
                    WebSearchCheck.IsChecked = false;
                    return;
                }
            }
            finally { _confirmingWebSearch = false; }
        }

        WebSearchCheck.IsChecked = enableWebSearch;
        _config.EnableWebSearch = enableWebSearch;
        PersistQuickConfig();
    }

    private void RefreshWorkModeUi()
    {
        if (!Enum.IsDefined(typeof(AiWorkMode), _config.WorkMode)) _config.WorkMode = AiWorkMode.Plan;
        _suppressWorkModeSelection = true;
        try
        {
            var displayedMode = AnalysisOnly && _config.WorkMode != AiWorkMode.Chat ? AiWorkMode.Plan : _config.WorkMode;
            WorkModeCombo.SelectedItem = WorkModeCombo.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(item.Tag as string, displayedMode.ToString(), StringComparison.Ordinal))
                ?? WorkModeCombo.Items[0];
            WorkModeCombo.IsEnabled = !AnalysisOnly && !_newSessionDecisionPending;
            WebSearchCheck.IsEnabled = _config.WorkMode != AiWorkMode.Chat;
            UploadAttachmentButton.ToolTip = _config.WorkMode == AiWorkMode.Chat
                ? XCL2.App.Services.Loc.T("Str_Legacy_9cd116d444aeab0c", "纯聊天支持图片；文字或日志请直接粘贴到消息中。")
                : XCL2.App.Services.Loc.T("Str_Legacy_a2e24ad848b27cf5", "支持图片和文件；ZIP 会安全解压到临时只读目录，上传不会授予命令权限。");
            WorkModeHintText.Text = _config.WorkMode == AiWorkMode.Chat
                ? XCL2.App.Services.Loc.T("Str_Legacy_3e6114c618fec3ee", "纯聊天：仅用于交流；不使用工作目录或命令权限。需要分析日志时请明确提出，并开启日志分析设置。")
                : AnalysisOnly ? XCL2.App.Services.Loc.T("Str_Legacy_5c1d074004cac919", "崩溃分析：只读调查并提供修复建议，不自动修改文件或运行命令。")
                : _config.WorkMode == AiWorkMode.Plan
                ? XCL2.App.Services.Loc.T("Str_Legacy_9fc6b67aa9ee56b5", "Plan：只读调查与规划，不修改文件、不运行命令。切换 Build 或 Agent 后发送消息才开始执行。")
                : _config.WorkMode == AiWorkMode.Agent
                ? XCL2.App.Services.Loc.T("Str_Legacy_eff4e31b684ced83", "Agent：复杂任务建议保存 Plan，简单需求可直接处理；每个操作仍遵守 AI 设置中的命令权限。")
                : XCL2.App.Services.Loc.T("Str_Legacy_91b07aabd2b09a8d", "Build：按已有权限执行任务。已有计划可发送“按计划继续”开始执行。");
        }
        finally { _suppressWorkModeSelection = false; }
    }

    /// <summary>Queue one system-role notification for the next user message in this session.</summary>
    private void QueueModeSwitchNotice(AiWorkMode previous, AiWorkMode current)
    {
        if (_service == null || previous == current) return;
        AiWorkModePolicy.RecordModeSwitch(_session, previous, current);
        try { _service.SaveSession(_session); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException
            or System.Text.Json.JsonException or ArgumentException)
        {
            // The pending switch still exists in memory. A later send may persist it;
            // an unrelated disk error must never abort a mode selection in the UI.
            ToastService.ShowWarning("会话模式切换提醒未能写入磁盘：" + ex.Message);
        }
    }

    private void WorkModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressWorkModeSelection || AnalysisOnly) return;
        if (WorkModeCombo.SelectedItem is not ComboBoxItem { Tag: string tag }
            || !Enum.TryParse<AiWorkMode>(tag, out var mode)) return;

        QueueModeSwitchNotice(_config.WorkMode, mode);
        _config.WorkMode = mode;
        _sessionWorkModes[_session.Id] = mode;
        if (CurrentRun is { } run) run.SetWorkMode(mode);
        if (!IsFloatingBetaView && mode == AiWorkMode.Agent && ConfigService.Active is { } active)
        {
            active.Config.AiAssistant = _config;
            if (AiAgentAnimationService.ApplyProfile(active.Config, _config.AgentAnimationProfile)) active.Save();
        }
        _service?.UpdateConfig(_config);
        RefreshWorkModeUi();
        RefreshTaskUi();
        PersistQuickConfig();
    }

    private AiReasoningLevel SelectedReasoningLevel => _config.ReasoningLevel
        ?? (_config.EnableDeepThinking ? AiReasoningLevel.High : AiReasoningLevel.Off);

    private IEnumerable<string> ActiveModelKeys() => _config.RoutingMode switch
    {
        AiRoutingMode.Normal => new[] { _config.NormalModelId },
        AiRoutingMode.Expert => new[] { _config.ExpertModelId },
        AiRoutingMode.SpecificModel => new[] { _config.SelectedModel },
        _ => new[] { _config.NormalModelId, _config.ExpertModelId }
    };

    private bool ActiveModelsSupportFastMode() => ActiveModelKeys()
        .All(key => AiModelIds.FindInCatalog(_config, key)?.SupportsFastMode == true);

    private void RefreshReasoningUi()
    {
        var level = SelectedReasoningLevel;
        bool supportsFast = ActiveModelsSupportFastMode();
        if (level == AiReasoningLevel.Fast && !supportsFast)
        {
            level = AiReasoningLevel.Off;
            _config.ReasoningLevel = level;
            _config.EnableDeepThinking = false;
            ToastService.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_163812e97ebad1da", "当前模型未确认支持极速模式，推理已切换为 off。自动路由时需普通、专家模型均支持极速。"));
            PersistQuickConfig();
        }
        _suppressReasoningSelection = true;
        try
        {
            FastReasoningOption.Visibility = supportsFast ? Visibility.Visible : Visibility.Collapsed;
            FastReasoningOption.IsEnabled = supportsFast;
            ReasoningLevelCombo.SelectedItem = ReasoningLevelCombo.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(item.Tag as string, level.ToString(), StringComparison.Ordinal));
        }
        finally { _suppressReasoningSelection = false; }
    }

    private void ReasoningLevelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressReasoningSelection || ReasoningLevelCombo.SelectedItem is not ComboBoxItem { Tag: string tag }
            || !Enum.TryParse<AiReasoningLevel>(tag, out var level)) return;
        _config.ReasoningLevel = level;
        _config.EnableDeepThinking = level is not (AiReasoningLevel.Off or AiReasoningLevel.Fast);
        RefreshReasoningUi();
        PersistQuickConfig();
    }

    private void RememberCurrentSession()
    {
        if (string.IsNullOrWhiteSpace(_session.Id)) return;
        _config.LastSessionId = _session.Id;
        PersistQuickConfig();
    }

    private void PersistQuickConfig()
    {
        if (FloatingQuickConfigSaved != null)
        {
            try { FloatingQuickConfigSaved(_config); }
            catch (Exception ex) { ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_bfbb793b3659f1b6", "保存悬浮聊天设置失败：{0}", (ex.Message))); }
            return;
        }
        if (_owner == null) return;
        _owner.AiAssistantConfig = _config;
        try { _owner.PersistAiAssistantConfig(); }
        catch (Exception ex) { ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_04c4efe2cb751055", "保存 AI 设置失败：{0}", (ex.Message))); }
    }

    private void UpdateRoutingText()
    {
        var normal = ModelDisplayName(_config.NormalModelId);
        var expert = ModelDisplayName(_config.ExpertModelId);
        var selected = ModelDisplayName(_config.SelectedModel);

        switch (_config.RoutingMode)
        {
            case AiRoutingMode.Normal:
                RouteStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_93b854b0347302fa", "普通模式 · {0}", (normal));
                RoutingHintText.Text = XCL2.App.Services.Loc.T("Str_Legacy_4fd25239337ac115", "固定使用设置中的普通模型；聊天页不能临时改模型。");
                break;
            case AiRoutingMode.Expert:
                RouteStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_737c8bd778262e5c", "专家模式 · {0}", (expert));
                RoutingHintText.Text = XCL2.App.Services.Loc.T("Str_Legacy_3a083667cb4c1c2b", "固定使用设置中的专家模型；日志、崩溃、注入等分析建议使用此模式。");
                break;
            case AiRoutingMode.SpecificModel:
                RouteStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_920fe16949dfa6a4", "指定模型 · {0}", (selected));
                RoutingHintText.Text = XCL2.App.Services.Loc.T("Str_Legacy_1a7173b89e4a50c6", "仅此模式可以在上方直接选择实际模型。");
                break;
            default:
                RouteStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_8d3fd09726751d28", "自动路由 · 准备就绪");
                RoutingHintText.Text = XCL2.App.Services.Loc.F("Str_Legacy_8d813b7f4d54ce17", "自动按问题切换：普通 → {0}；专家 → {1}。两个模型都在 AI 设置中配置。", (normal), (expert));
                break;
        }
        UpdateModelSelectionState();
        UpdateSpecialTermsNotice();
    }

    /// <summary>当前实际会用到的模型（不是全部三个候选，而是该路由模式下真的会调用的那些）
    /// 里，只要有一个带独立使用条款，就在聊天页顶部提示一下，避免用户没注意到设置页里的提示。</summary>
    private void UpdateSpecialTermsNotice()
    {
        var notices = ActiveModelKeys()
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(key => AiModelIds.FindInCatalog(_config, key)?.Id ?? key)
            .SelectMany(id => new[] { AiModelIds.GetSpecialTermsNotice(id), AiModelIds.GetKnownIssueNotice(id) })
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct()
            .ToList();

        if (notices.Count == 0)
        {
            ChatSpecialTermsNoticeText.Visibility = Visibility.Collapsed;
            ChatSpecialTermsNoticeText.Text = "";
            return;
        }

        ChatSpecialTermsNoticeText.Text = string.Join("\n\n", notices);
        ChatSpecialTermsNoticeText.Visibility = Visibility.Visible;
    }

    private void UpdateConfigHint()
    {
        NoKeyHint.Visibility = !_config.EffectivePseudoAiMode && AiModelIds.GetCatalog(_config).Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task SendCurrentInputAsync(bool isCrashLogContext = false)
    {
        if (_overlayClosed || _sending || _uploadingAttachments || _newSessionDecisionPending || _service == null) return;
        var text = InputTextBox.Text.Trim();
        if (text.Length == 0 && PendingAttachments.Count == 0) return;
        if (text.Length == 0) text = "请分析上传的附件。";

        isCrashLogContext |= RequireCrashLogPermission;
        if (isCrashLogContext && !_config.AllowCrashLogReading)
        {
            RouteStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_c9e9f3f196fad863", "崩溃日志已带入 · 请先在 AI 设置中允许发送日志，再点击发送");
            return; // 保留输入，不在权限关闭时发送、清空或丢弃本次日志。
        }

        bool localAnswerAvailable = _config.EffectivePseudoAiMode ||
            (_config.EffectiveTokenSaverMode && !isCrashLogContext && PendingAttachments.Count == 0 && AiQuickAnswers.TryAnswer(text) != null);

        // Credentials belong to each source; an empty legacy ApiKey cannot block another
        // configured endpoint or the built-in source in mixed mode.
        if (!localAnswerAvailable && AiModelIds.GetCatalog(_config).Count == 0)
        {
            NoKeyHint.Visibility = Visibility.Visible;
            return;
        }

        if (!_config.EffectivePseudoAiMode && AnalysisOnly && _service.GetConfigurationIssue(text, isCrashLogContext) is string configurationIssue)
        {
            RouteStatusText.Text = configurationIssue;
            return; // 初次配置未完成时日志仍留在输入框，设置完成后可以直接发送。
        }

        // 当前模式下会实际用到的模型（普通/专家/指定模型三种是确定的；自动模式要按问题内容
        // 判断走哪个，这里不重复那套打分逻辑，直接跳过拦截——自动模式默认的普通/专家模型
        // 本身就不会是已知有问题的模型）如果是已知有问题（供应商结构性拒绝/常限流）的模型，
        // 弹窗拦截一次，让用户自己决定要不要照发；不是静默失败让用户自己去猜为什么又报错了。
        var activeModelId = _config.RoutingMode switch
        {
            AiRoutingMode.Normal => _config.NormalModelId,
            AiRoutingMode.Expert => _config.ExpertModelId,
            AiRoutingMode.SpecificModel => _config.SelectedModel,
            _ => null
        };
        var knownIssue = AiModelIds.GetKnownIssueNotice(AiModelIds.FindInCatalog(_config, activeModelId)?.Id ?? activeModelId);
        if (!localAnswerAvailable && !string.IsNullOrWhiteSpace(knownIssue))
        {
            var displayName = ModelDisplayName(activeModelId);
            var proceed = MessageBoxDialog.ShowConfirm(
                XCL2.App.Services.Loc.F("Str_Legacy_7234ad58dd683d53", "当前选择的模型“{0}”目前已知有问题：\n\n{1}\n\n大概率会请求失败，仍要继续发送吗？建议先去 AI 设置换一个模型。", (displayName), (knownIssue)),
                XCL2.App.Services.Loc.T("Str_Legacy_6fc3ed6490b1cd77", "模型暂不可用"));
            if (!proceed) return;
        }

        if (_config.EffectivePseudoAiMode && PendingAttachments.Count > 0)
        {
            ToastService.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_bee5f956b03f50ae", "伪 AI 不读取附件，请移除附件或关闭伪 AI 后再发送。"));
            return;
        }
        List<AiAttachment> attachments;
        try { attachments = AiAttachmentService.ValidateForMessage(PendingAttachments); }
        catch (Exception ex) { ToastService.ShowWarning(ex.Message); return; }
        if (_config.WorkMode == AiWorkMode.Chat && attachments.Any(a => a.Kind != AiAttachmentKind.Image))
        {
            ToastService.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_305d08099dd52407", "纯聊天模式支持图片和直接粘贴的文字。请移除文件附件后发送；需要讨论的日志或文件文字可直接粘贴。"));
            return;
        }
        ClearInputAndResetUndo();
        ClearPendingAttachments(deleteUnused: false);
        await GenerateAsync(text, isCrashLogContext, attachments);
    }

    /// <summary>清空待发送框，并把它的 Ctrl+Z 撤销历史一起清掉：撤销只应该能撤回"这一次还没发出去
    /// 的输入"（比如中文输入法一次打出的一个字算一次输入单元），不应该在发送之后还能用 Ctrl+Z
    /// 把上一条已经发出去的消息内容"复活"回来——那样会跟"撤回"按钮的语义混在一起，容易误操作。
    /// WPF TextBox 没有直接的"清空撤销栈"方法，把 UndoLimit 先设成 0 再改回默认值是官方认可的
    /// 清空撤销栈手法（设成 0 会立即丢弃当前撤销栈，改回正常值后新的输入重新开始记录）。</summary>
    private void ClearInputAndResetUndo()
    {
        InputTextBox.Text = "";
        var undoLimit = InputTextBox.UndoLimit;
        InputTextBox.UndoLimit = 0;
        InputTextBox.UndoLimit = undoLimit;
    }

    private async Task GenerateAsync(string text, bool isCrashLogContext, IReadOnlyList<AiAttachment>? attachments = null)
    {
        if (_overlayClosed || _service == null || _sending) return;
        isCrashLogContext |= RequireCrashLogPermission;
        if (isCrashLogContext && !_config.AllowCrashLogReading)
        {
            RouteStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_835830ef753c3aff", "请先在 AI 设置中允许发送日志，再继续分析");
            return;
        }

        var service = _service;
        var session = _session;
        _parameterFailures.Remove(session.Id);
        ShowParameterFailure();
        var previousAssistant = session.Messages.LastOrDefault(message => message.Role == AiMessageRole.Assistant);
        var previousUser = session.Messages.LastOrDefault(message => message.Role == AiMessageRole.User);
        var outgoing = BubbleVm.UserBubble(text, attachments);
        _bubbles.Add(outgoing);
        var pending = BubbleVm.AssistantBubble("", null);
        pending.IsGenerating = true;
        pending.RefreshActivities(_config);
        _bubbles.Add(pending);
        ScrollToBottom();

        var sendCts = new CancellationTokenSource();
        var run = new SessionRun(session, pending, sendCts, AnalysisOnly ? AiWorkMode.Plan : _config.WorkMode);
        _runningSessions.Add(session.Id, run);
        var sendToken = sendCts.Token;
        using var stopClock = sendToken.Register(() =>
        {
            run.Clock.Stop();
            void StopIndicator()
            {
                run.Pending.IsGenerating = false;
                run.Pending.SetQuietRunHint(null);
                if (IsCurrentRun(run))
                {
                    _waitTimer.Stop();
                    LongWaitHintText.Visibility = Visibility.Collapsed;
                }
            }
            if (Dispatcher.CheckAccess()) StopIndicator();
            else _ = Dispatcher.BeginInvoke(new Action(StopIndicator));
        });
        SetSendingState(true);
        RouteStatusText.Text = run.RouteStatus;
        RefreshHistory();
        // Progress 在 UI 上下文接收快照；生成结束后排队到达的旧通知不能污染下一轮回复。
        using var textProgress = new ReplyTextProgress(Dispatcher, value =>
        {
            if (!run.Completed && !sendToken.IsCancellationRequested)
            {
                pending.DisplayContent = value;
                run.ObserveVisibleAnswer(value);
            }
        });
        var progress = new Progress<AiAssistantActivity>(activity =>
        {
            if (run.Completed || sendToken.IsCancellationRequested) return;
            // 离开页面仍允许请求完成，但不再触发隐藏页面的布局；返回时统一刷新快照。
            textProgress.Flush();
            run.ObserveActivity(activity);
            pending.UpdateActivity(activity, _config, refresh: IsLoaded && IsCurrentRun(run));
            if (activity.Status == AiActivityStatus.Completed && IsCurrentRun(run)
                && activity.Kind is AiActivityKind.FileEdit or AiActivityKind.CodeChange or AiActivityKind.Command or AiActivityKind.SubAgent)
                RefreshTaskUi();
        });

        try
        {
            using var elevationScope = CreateElevationInteraction(run).EnterScope();
            var replyTask = service.SendMessageAsync(
                session, text,
                isCrashLogContext: isCrashLogContext,
                forcedModel: _config.RoutingMode == AiRoutingMode.SpecificModel ? _config.SelectedModel : null,
                deepThinking: SelectedReasoningLevel is not (AiReasoningLevel.Off or AiReasoningLevel.Fast),
                webSearch: WebSearchCheck.IsChecked == true,
                ct: sendToken,
                progress: progress,
                textProgress: textProgress,
                usageProgress: new Progress<AiRequestUsage>(_ =>
                {
                    if (!run.Completed && IsCurrentRun(run)) UpdateTokenBadge();
                }),
                reasoningLevel: SelectedReasoningLevel,
                askQuestionAsync: (set, token) => ShowSessionQuestionAsync(run, set, token),
                attachments: attachments,
                currentWorkMode: () => run.EffectiveWorkMode);
            run.RequestTask = replyTask;
            // BeginTask runs synchronously before the first model request; expose the new task
            // while it is running instead of waiting for the first completed activity/reply.
            if (IsCurrentRun(run)) RefreshTaskUi();
            var reply = await replyTask;

            _unsavedSessions.Remove(session.Id);
            run.RouteStatus = BuildReplyRouteStatus(reply);
            if (!IsCurrentRun(run)) return;
            RememberCurrentSession();
        }
        catch (OperationCanceledException)
        {
            run.RouteStatus = XCL2.App.Services.Loc.T("Str_Legacy_f607b3ff422cc0a9", "生成已停止");
            run.FailureText = XCL2.App.Services.Loc.T("Str_Legacy_cb267633350c7576", "已停止生成。");
            SaveEarlyRunFailure(service, run, previousAssistant);
            if (!IsCurrentRun(run)) return;
            RememberCurrentSession();
        }
        catch (Exception ex)
        {
            if (ex is AiParameterAdaptationException adaptation) _parameterFailures[session.Id] = adaptation;
            var friendly = FriendlyAiError(ex.Message);
            run.FailureText = XCL2.App.Services.Loc.F("Str_Legacy_f84a3ceb2c39471c", "出错了：{0}", (friendly));
            run.RouteStatus = ex.Message.Contains("模型 ID", StringComparison.OrdinalIgnoreCase)
                ? XCL2.App.Services.Loc.T("Str_Legacy_1fdabb1af330c866", "模型配置错误 · 请检查 model ID")
                : XCL2.App.Services.Loc.T("Str_Legacy_b3c2e36d7247472d", "请求失败");
            SaveEarlyRunFailure(service, run, previousAssistant);
            if (IsCurrentRun(run)) RememberCurrentSession();
        }
        finally
        {
            textProgress.Flush();
            run.Clock.Stop();
            run.Completed = true;
            if (IsCurrentRun(run)) ShowParameterFailure();
            _runningSessions.Remove(session.Id);
            pending.IsGenerating = false;
            pending.SetQuietRunHint(null);
            run.Completion.TrySetResult(true);
            sendCts.Dispose();
            if (ReferenceEquals(session, _session))
            {
                _sending = false;
            }
            try
            {
                if (ReferenceEquals(session, _session))
                {
                    SetSendingState(false);
                    var finalMessage = session.Messages.LastOrDefault();
                    if (finalMessage?.Role == AiMessageRole.Assistant && !ReferenceEquals(finalMessage, previousAssistant))
                        pending.Finish(finalMessage, _config);
                    else if (run.FailureText != null)
                        pending.DisplayContent = run.FailureText;
                    int replyIndex = _bubbles.IndexOf(pending);
                    var userMessage = session.Messages.LastOrDefault(message => message.Role == AiMessageRole.User);
                    if (replyIndex > 0 && ReferenceEquals(_bubbles[replyIndex - 1], outgoing))
                    {
                        if (userMessage != null && !ReferenceEquals(userMessage, previousUser)) outgoing.OriginalMessage = userMessage;
                        else _bubbles.RemoveAt(replyIndex - 1);
                    }
                    RouteStatusText.Text = run.RouteStatus;
                    UpdateTokenBadge();
                    FollowLatest();
                }
                RefreshHistory();
                RefreshTaskUi();
            }
            catch (Exception ex) { ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_82cf3cff886bac75", "刷新会话界面失败：{0}", (ex.Message))); }
        }
    }

    private void RefreshActivityVisibility()
    {
        foreach (var bubble in _bubbles) bubble.RefreshActivities(_config);
    }

    private void SetSendingState(bool sending)
    {
        _sending = sending;
        RefreshTaskUi();
        if (sending && IsLoaded && CurrentRun?.Cancellation.IsCancellationRequested == false) _waitTimer.Start();
        else _waitTimer.Stop();
        UpdateWaitHint();
        SendButton.Visibility = sending ? Visibility.Collapsed : Visibility.Visible;
        StopButton.Visibility = sending ? Visibility.Visible : Visibility.Collapsed;
        StopButton.IsEnabled = sending && CurrentRun?.Cancellation.IsCancellationRequested == false;
        RoutingModeCombo.IsEnabled = !sending;
        ReasoningLevelCombo.IsEnabled = !sending;
        WorkModeCombo.IsEnabled = !AnalysisOnly && !_newSessionDecisionPending;
        NewChatButton.IsEnabled = !_newSessionDecisionPending;
        HistoryListBox.IsEnabled = !_newSessionDecisionPending;
        TaskSelectionBar.IsEnabled = !_newSessionDecisionPending;
        RefreshSessionQuestionVisibility();
        UpdateModelSelectionState();
        RefreshUploadState();
    }

    private string BuildReplyRouteStatus(AiChatMessage reply)
    {
        if (reply.ModelDisplayName == AiOfflineAnswerPolicy.LocalModelName) return AiOfflineAnswerPolicy.LocalModelName;
        var model = reply.ModelDisplayName ?? reply.ModelUsed ?? XCL2.App.Services.Loc.T("Str_Legacy_2f6c971428fdf7d0", "未知模型");
        var route = reply.RouteUsed switch
        {
            AiRoutingMode.Expert => XCL2.App.Services.Loc.T("Str_Legacy_ba113be4f65ced55", "专家"),
            AiRoutingMode.SpecificModel => XCL2.App.Services.Loc.T("Str_Legacy_cc7ac15e94faf88c", "指定模型"),
            _ => XCL2.App.Services.Loc.T("Str_Ui_Normal", "普通")
        };
        return reply.WasAutoRouted ? XCL2.App.Services.Loc.F("Str_Legacy_a2df2b05a4ee27ec", "自动 → {0} · {1}", (route), (model)) : $"{route} · {model}";
    }

    private static string FriendlyAiError(string errorMsg)
    {
        if (errorMsg.Contains("policy", StringComparison.OrdinalIgnoreCase) ||
            errorMsg.Contains("violation", StringComparison.OrdinalIgnoreCase) ||
            errorMsg.Contains("blocked", StringComparison.OrdinalIgnoreCase) ||
            errorMsg.Contains("safety", StringComparison.OrdinalIgnoreCase) ||
            errorMsg.Contains("违规", StringComparison.OrdinalIgnoreCase) ||
            errorMsg.Contains("被拦截", StringComparison.OrdinalIgnoreCase) ||
            errorMsg.Contains("封禁", StringComparison.OrdinalIgnoreCase))
            return XCL2.App.Services.Loc.T("Str_Legacy_2b31eba4b5d4699d", "可能是发送内容被提供商的安全策略拦截。");
        return errorMsg;
    }

    private async void NewChatButton_Click(object sender, RoutedEventArgs e)
    {
        if (_service == null || _newSessionDecisionPending) return;
        CloseWorkspacePanel();

        if (CurrentRun is { } run)
        {
            _newSessionDecisionPending = true;
            NewChatButton.IsEnabled = false;
            HistoryListBox.IsEnabled = false;
            TaskSelectionBar.IsEnabled = false;
            try
            {
                var choice = MessageBoxDialog.ShowThreeChoice(
                    XCL2.App.Services.Loc.T("Str_Legacy_8581b59a8ea910e5", "当前会话仍在运行。新建会话时，可以保留当前会话在后台继续，也可以先停止它。\n\n后台会话保留自己的工作模式、提问和停止操作；切换新会话不会停止它。"),
                    XCL2.App.Services.Loc.T("Str_Legacy_269856e3fbb2f019", "新建会话"), XCL2.App.Services.Loc.T("Str_Legacy_930e44113d5a9a4d", "返回当前会话"), XCL2.App.Services.Loc.T("Str_Legacy_4e935aff7d7bd7f2", "停止后新建"), XCL2.App.Services.Loc.T("Str_Legacy_95352c437ed2eccb", "保留后台并新建"));
                if (choice == XclMessageResult.Cancel) return;
                if (choice == XclMessageResult.No && !run.Completed)
                {
                    RouteStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_65e25a43c99024e0", "正在停止当前规划…");
                    StopButton.IsEnabled = false;
                    run.Cancellation.Cancel();
                    await run.Completion.Task;
                }
                StartNewSession();
            }
            finally
            {
                _newSessionDecisionPending = false;
                SetSendingState(CurrentRun != null);
            }
            return;
        }

        // 当前已经是一个还没有任何对话内容的新会话（只有系统提示词那条 System 消息）时，
        // 再点"新对话"没有意义，只会在历史列表里堆出一堆空会话——直接提示并返回。
        if (IsCurrentSessionEmpty())
        {
            ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_55143f0b1dd86f7d", "已经处在新会话当中了"));
            InputTextBox.Focus();
            return;
        }

        StartNewSession();
        InputTextBox.Focus();
    }

    /// <summary>当前会话里没有任何用户/助手消息（只剩系统提示词）就算"新会话"。</summary>
    private bool IsCurrentSessionEmpty()
        => _session.Messages == null || _session.Messages.All(m => m.Role == AiMessageRole.System);

    private void HistoryListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressHistorySelection || _service == null || _newSessionDecisionPending) return;
        if (HistoryListBox.SelectedItem is not AiSessionListItemVm item) return;
        if (item.Session.Id == _session.Id) return;

        CloseWorkspacePanel();
        SwitchToSession(_service.LoadSession(item.Session.Id) ?? item.Session);
    }

    private void RenameSession_Click(object sender, RoutedEventArgs e)
    {
        if (_service == null || sender is not Button { Tag: AiChatSession target }) return;
        if (_runningSessions.ContainsKey(target.Id))
        {
            ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_f6198dedec718b7f", "此会话正在运行，请先停止后再重命名。"));
            return;
        }
        var dialog = new RenameInstanceDialog(target.Title, _ => false, XCL2.App.Services.Loc.T("Str_Legacy_d12536f1548f3781", "重命名对话"));
        if (OverlayDialogService.ShowModal(dialog) != true) return;

        target.Title = dialog.NewName.Trim();
        _service.SaveSession(target);
        _unsavedSessions.Remove(target.Id);
        if (target.Id == _session.Id) _session.Title = target.Title;
        RefreshHistory();
    }

    private void DeleteSession_Click(object sender, RoutedEventArgs e)
    {
        if (_service == null || sender is not Button { Tag: AiChatSession target }) return;
        if (_runningSessions.ContainsKey(target.Id))
        {
            ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_e8f989c2080e63f7", "此会话正在运行，请先停止后再删除。"));
            return;
        }
        if (!MessageBoxDialog.ShowConfirm(XCL2.App.Services.Loc.F("Str_Legacy_f3ba2018e7eac467", "确定删除对话“{0}”吗？\n\n删除后无法恢复。", (target.Title)), XCL2.App.Services.Loc.T("Str_Legacy_8215355ecd66568f", "删除对话"))) return;

        _service.DeleteSession(target.Id);
        _unsavedSessions.Remove(target.Id);
        _sessionDrafts.Remove(target.Id);
        _sessionWorkModes.Remove(target.Id);
        _elevationSessions.Remove(target.Id);
        DiscardAttachmentDraft(target.Id);
        if (target.Id == _session.Id)
            SwitchToSession(_service.ListSessions().FirstOrDefault() ?? _service.CreateNewSession());
        else RefreshHistory();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke(this, EventArgs.Empty);
    private void CloseButton_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void CopyMessage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BubbleVm vm })
        {
            e.Handled = true;
            AiTextClipboard.TryCopy(vm.DisplayContent);
        }
    }

    private void UndoMessage_Click(object sender, RoutedEventArgs e)
    {
        if (_sending || sender is not Button { Tag: BubbleVm vm } || vm.OriginalMessage == null || _service == null) return;
        int idx = _session.Messages.IndexOf(vm.OriginalMessage);
        if (idx < 0) return;

        string recalledText = vm.OriginalMessage.Content;
        string existingInput = InputTextBox.Text;

        if (existingInput.Length > 0 || PendingAttachments.Count > 0)
        {
            var dialog = new InputConflictChoiceDialog();
            if (OverlayDialogService.ShowModal(dialog) != true || dialog.Choice == InputConflictChoice.Cancel)
                return;

            switch (dialog.Choice)
            {
                case InputConflictChoice.Replace:
                    InputTextBox.Text = recalledText;
                    break;
                case InputConflictChoice.ReplaceAndCopy:
                    if (existingInput.Length > 0) Clipboard.SetText(existingInput);
                    InputTextBox.Text = recalledText;
                    ToastService.ShowSuccess(XCL2.App.Services.Loc.T("Str_Legacy_c25251477e5b8326", "原内容已复制到剪贴板"));
                    break;
                case InputConflictChoice.KeepAndCopy:
                    Clipboard.SetText(recalledText);
                    ToastService.ShowSuccess(XCL2.App.Services.Loc.T("Str_Legacy_5a05d26481af826d", "撤回内容已复制到剪贴板"));
                    return; // 不替换、不移除消息，用户只是想要一份撤回内容的副本。
            }
        }
        else
        {
            InputTextBox.Text = recalledText;
        }

        InputTextBox.CaretIndex = InputTextBox.Text.Length;
        RestorePendingAttachments(vm.OriginalMessage.Attachments);
        InputTextBox.Focus();

        int count = 1;
        if (idx + 1 < _session.Messages.Count && _session.Messages[idx + 1].Role == AiMessageRole.Assistant)
            count++;
        _session.Messages.RemoveRange(idx, count);
        _service.SaveSession(_session);
        RebuildBubbles();
        RefreshHistory();
    }

    /// <summary>点击“修复”：不再直接删消息重问，而是让这条用户消息原地进入可编辑状态
    /// （气泡内容换成输入框 + “会创建新分支”的提示条），具体保存/取消由下面两个处理器负责。</summary>
    private void FixMessage_Click(object sender, RoutedEventArgs e)
    {
        if (_sending || sender is not Button { Tag: BubbleVm vm } || vm.OriginalMessage == null) return;
        foreach (var b in _bubbles)
            b.IsEditing = false; // 同一时间只允许编辑一条，避免多个输入框同时开着。
        vm.EditingText = vm.OriginalMessage.Content;
        vm.IsEditing = true;
    }

    private void CancelEditMessage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BubbleVm vm }) vm.IsEditing = false;
    }

    /// <summary>保存“修复”编辑：不修改/覆盖原会话，而是从这条消息之前的历史克隆出一个新会话
    /// （即“分支”），分支里用编辑后的文本替换这条消息并重新请求回复，原对话完整保留不受影响。</summary>
    private async void SaveEditMessage_Click(object sender, RoutedEventArgs e)
    {
        if (_sending || sender is not Button { Tag: BubbleVm vm } || vm.OriginalMessage == null || _service == null) return;
        var newText = (vm.EditingText ?? "").Trim();
        if (newText.Length == 0 && vm.OriginalMessage.Attachments?.Count == 0) return;
        if (newText.Length == 0) newText = "请分析上传的附件。";

        int idx = _session.Messages.IndexOf(vm.OriginalMessage);
        if (idx < 0) { vm.IsEditing = false; return; }

        vm.IsEditing = false;
        BranchBeforeMessage(idx);

        await GenerateAsync(newText, isCrashLogContext: false, attachments: vm.OriginalMessage.Attachments);
    }

    private void BranchBeforeMessage(int messageIndex)
    {
        var branch = new AiChatSession
        {
            Title = BuildBranchTitle(_session.Title),
            IsGuestSession = _session.IsGuestSession,
            TaskTrackingEnabled = _session.TaskTrackingEnabled,
            Messages = _session.Messages.Take(messageIndex).Select(CloneMessage).ToList()
        };
        _service!.SaveSession(branch);
        SwitchToSession(branch);
    }

    private static AiChatMessage CloneMessage(AiChatMessage m) => new()
    {
        Role = m.Role,
        WorkMode = m.WorkMode,
        Content = m.Content,
        Attachments = (m.Attachments ?? new List<AiAttachment>()).Select(a => a.Clone()).ToList(),
        ModelUsed = m.ModelUsed,
        ModelDisplayName = m.ModelDisplayName,
        RouteUsed = m.RouteUsed,
        WasAutoRouted = m.WasAutoRouted,
        EstimatedTokens = m.EstimatedTokens,
        Activities = (m.Activities ?? new List<AiAssistantActivity>()).Select(activity => activity.Clone()).ToList()
    };

    /// <summary>分支会话标题：延续原标题并加“（分支）”后缀；如果原标题已经带该后缀
    /// （比如在一个分支上继续修复出第二个分支），不重复叠加。</summary>
    private static string BuildBranchTitle(string? title)
    {
        var baseTitle = string.IsNullOrWhiteSpace(title) ? XCL2.App.Services.Loc.T("Str_Legacy_cd73281b4ca00d91", "新对话") : title!.Trim();
        return baseTitle.EndsWith("（分支）", StringComparison.Ordinal) ? baseTitle : baseTitle + "（分支）";
    }

    private async void RegenerateMessage_Click(object sender, RoutedEventArgs e)
    {
        if (_sending || sender is not Button { Tag: BubbleVm vm } || vm.OriginalMessage == null || _service == null) return;
        int assistantIndex = _session.Messages.IndexOf(vm.OriginalMessage);
        if (assistantIndex <= 0) return;

        for (int i = assistantIndex - 1; i >= 0; i--)
        {
            if (_session.Messages[i].Role != AiMessageRole.User) continue;
            string userText = _session.Messages[i].Content;
            var attachments = (_session.Messages[i].Attachments ?? new()).Select(a => a.Clone()).ToList();
            BranchBeforeMessage(i);
            await GenerateAsync(userText, isCrashLogContext: false, attachments: attachments);
            return;
        }
    }
}

public sealed class AiSessionListItemVm
{
    public AiChatSession Session { get; }
    public bool IsRunning { get; }
    public string Title => (string.IsNullOrWhiteSpace(Session.Title) ? XCL2.App.Services.Loc.T("Str_Legacy_cd73281b4ca00d91", "新对话") : Session.Title) + (IsRunning ? XCL2.App.Services.Loc.T("Str_Legacy_330783479319c700", " · 运行中") : "");
    public string UpdatedText => Session.UpdatedUtc.ToLocalTime().ToString("MM-dd HH:mm");
    public AiSessionListItemVm(AiChatSession session, bool isRunning = false) { Session = session; IsRunning = isRunning; }
}

/// <summary>聊天气泡显示模型。实现 INotifyPropertyChanged 是因为“修复”需要在气泡原地
/// 切换编辑态（IsEditing）——ObservableCollection 只在增删条目时通知界面，单条目内部属性
/// 变化必须自己发通知，否则点“修复”后气泡不会变成输入框。</summary>
public partial class BubbleVm : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));

    private string _displayContent = "";
    public bool HasReplyText => !string.IsNullOrEmpty(DisplayContent);
    public bool CanRegenerate => !IsGenerating && OriginalMessage != null;
    public string DisplayContent { get => _displayContent; set { if (_displayContent == value) return; _displayContent = value; RefreshReplyParts(); Raise(nameof(DisplayContent)); Raise(nameof(HasReplyText)); } }
    private bool _isGenerating;
    public bool IsGenerating { get => _isGenerating; set { if (_isGenerating == value) return; _isGenerating = value; RefreshReplyParts(); Raise(nameof(IsGenerating)); Raise(nameof(CanRegenerate)); Raise(nameof(ReasoningVisibility)); Raise(nameof(RunStatus)); Raise(nameof(QuietRunHintVisibility)); } }
    public string SubLabel { get; set; } = "";
    public Visibility SubLabelVisibility { get; set; } = Visibility.Collapsed;
    public HorizontalAlignment BubbleAlignment { get; set; }
    public Brush BubbleBrush { get; set; } = Brushes.Transparent;
    public bool IsUserMessage => BubbleAlignment == HorizontalAlignment.Right;
    public bool IsAssistantMessage => BubbleAlignment == HorizontalAlignment.Left;
    public AiChatMessage? OriginalMessage { get; set; }
    public IReadOnlyList<AiAttachment> Attachments { get; set; } = Array.Empty<AiAttachment>();

    private bool _isEditing;
    /// <summary>是否处于“修复”编辑态。只对用户消息气泡有意义，但不额外限制——
    /// XAML 侧“修复”按钮本身就只在 IsUserMessage 时可见/可点。</summary>
    public bool IsEditing
    {
        get => _isEditing;
        set
        {
            if (_isEditing == value) return;
            _isEditing = value;
            Raise(nameof(IsEditing));
            Raise(nameof(IsNotEditing));
        }
    }

    /// <summary>给只需要“非编辑态”的绑定用（正文只读视图、操作按钮栏），避免在 XAML 里
    /// 写取反转换器。</summary>
    public bool IsNotEditing => !IsEditing;

    private string _editingText = "";
    /// <summary>编辑框里的临时文本，跟 DisplayContent 分开：取消编辑时不应该污染原文本，
    /// 只有点“保存”才会真正拿该值去创建分支。</summary>
    public string EditingText
    {
        get => _editingText;
        set
        {
            if (_editingText == value) return;
            _editingText = value;
            Raise(nameof(EditingText));
        }
    }

    internal void Finish(AiChatMessage message, AiAssistantConfig config)
    {
        OriginalMessage = message;
        DisplayContent = message.Content;
        SubLabel = BuildModelLabel(message);
        SubLabelVisibility = string.IsNullOrWhiteSpace(message.ModelUsed) ? Visibility.Collapsed : Visibility.Visible;
        LoadActivities(message.Activities, config, keepViews: true);
        Raise(nameof(SubLabel));
        Raise(nameof(SubLabelVisibility));
        Raise(nameof(CanRegenerate));
    }

    public static BubbleVm From(AiChatMessage m, AiAssistantConfig? config = null)
    {
        bool isUser = m.Role == AiMessageRole.User;
        var bubble = new BubbleVm
        {
            BubbleAlignment = isUser ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            DisplayContent = m.Content,
            BubbleBrush = isUser
                ? new SolidColorBrush(Color.FromArgb(0x2D, 0x18, 0x68, 0xE8))
                : new SolidColorBrush(Color.FromArgb(0x16, 0x80, 0x90, 0xA0)),
            SubLabel = isUser ? "" : BuildModelLabel(m),
            SubLabelVisibility = !isUser && !string.IsNullOrWhiteSpace(m.ModelUsed) ? Visibility.Visible : Visibility.Collapsed,
            OriginalMessage = m,
            Attachments = m.Attachments ?? new List<AiAttachment>()
        };
        bubble.LoadActivities(m.Activities, config ?? new AiAssistantConfig());
        return bubble;
    }

    public static BubbleVm UserBubble(string text, IReadOnlyList<AiAttachment>? attachments = null) => new()
    {
        BubbleAlignment = HorizontalAlignment.Right,
        DisplayContent = text,
        Attachments = attachments ?? Array.Empty<AiAttachment>(),
        BubbleBrush = new SolidColorBrush(Color.FromArgb(0x2D, 0x18, 0x68, 0xE8))
    };

    public static BubbleVm AssistantBubble(string text, string? model) => new()
    {
        DisplayContent = text,
        BubbleAlignment = HorizontalAlignment.Left,
        BubbleBrush = new SolidColorBrush(Color.FromArgb(0x16, 0x80, 0x90, 0xA0)),
        SubLabel = model ?? "",
        SubLabelVisibility = string.IsNullOrWhiteSpace(model) ? Visibility.Collapsed : Visibility.Visible
    };

    private static string BuildModelLabel(AiChatMessage m)
    {
        var display = m.ModelDisplayName;
        if (string.IsNullOrWhiteSpace(display))
        {
            var builtIn = AiModelIds.BuiltIn.FirstOrDefault(x =>
                string.Equals(x.Id, m.ModelUsed, StringComparison.OrdinalIgnoreCase));
            display = builtIn?.DisplayName ?? m.ModelUsed ?? "";
        }

        var route = m.RouteUsed switch
        {
            AiRoutingMode.Expert => XCL2.App.Services.Loc.T("Str_Legacy_ba113be4f65ced55", "专家"),
            AiRoutingMode.SpecificModel => XCL2.App.Services.Loc.T("Str_Legacy_1c183a1c14fd46e3", "指定"),
            _ => XCL2.App.Services.Loc.T("Str_Ui_Normal", "普通")
        };
        return m.WasAutoRouted ? XCL2.App.Services.Loc.F("Str_Legacy_6e2a12e93c616a89", "自动→{0} · {1}", (route), (display)) : $"{route} · {display}";
    }
}
