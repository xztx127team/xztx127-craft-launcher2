using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private AiFloatingBallWindow? _desktopAiBall;
    private AiFloatingChatWindow? _floatingAiChat;
    private bool _floatingBetaInitialized;
    private bool _floatingBetaShuttingDown;
    private bool _openingFloatingAiChat;
    private bool _retryFloatingQuickSave;
    private object? _normalAiBallContent;

    private AiFloatingBetaSettings FloatingBetaSettings
        => ConfigService.Config.AiFloatingBeta ??= new AiFloatingBetaSettings();

    private void InitializeAiFloatingBeta()
    {
        if (_floatingBetaInitialized) return;
        _floatingBetaInitialized = true;
        _normalAiBallContent = AiFloatingButton.Content;
        AiFloatingButton.ContextMenu = CreateAiBallMenu();
        Loaded += (_, _) => SynchronizeAiFloatingBeta();
        Closed += async (_, _) =>
        {
            _floatingBetaShuttingDown = true;
            _desktopAiBall?.CloseFromHost();
            _desktopAiBall = null;
            if (_floatingAiChat != null)
            {
                try { await _floatingAiChat.ShutdownAsync(); }
                catch (Exception ex) { ErrorPresenter.LogFallback("关闭 AI 悬浮聊天失败", ex); }
                _floatingAiChat = null;
            }
        };
    }

    private void SynchronizeAiFloatingBeta(bool? forceShow = null)
    {
        if (AiFloatingButton == null || _floatingBetaShuttingDown) return;
        InitializeAiFloatingBeta();
        var settings = FloatingBetaSettings;
        settings.Enabled = AiOfflineAnswerPolicy.BetaEnabled(AiAssistantConfig.ShowFloatingButton,
            AiAssistantConfig.FloatingBetaOptIn, AiAssistantConfig.FloatingBetaAcknowledged);
        var enabled = ConfigService.Config.AiAssistantFloatingButton;
        var desktop = settings.Enabled && settings.Scope == AiFloatingBallScope.Desktop;
        // Beta remains reachable while the ordinary AI page is open; a chat-window X never hides the ball.
        AiFloatingButton.Visibility = enabled && !desktop && (settings.Enabled || forceShow != false)
            ? Visibility.Visible : Visibility.Collapsed;
        var launcherSize = settings.ButtonSize(desktop: false);
        if (settings.Enabled || settings.Style != AiFloatingBallStyle.Circle || !string.IsNullOrEmpty(settings.ImagePath)
            || !string.Equals(settings.Color, "#3B82F6", StringComparison.OrdinalIgnoreCase))
            AiFloatingBallAppearance.Apply(AiFloatingButton, settings, launcherSize);
        else
        {
            AiFloatingBallAppearance.StopApplying(AiFloatingButton);
            AiFloatingButton.ClearValue(Control.TemplateProperty);
            AiFloatingButton.ClearValue(Control.ForegroundProperty);
            AiFloatingButton.ClearValue(Control.PaddingProperty);
            AiFloatingButton.Content = _normalAiBallContent;
            AiFloatingButton.Width = AiFloatingButton.Height = launcherSize;
            AiFloatingButton.ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_ac2b3d7e3e345582", "点击打开 AI 菜单；右键可配置悬浮球样式、颜色和 Beta 聊天窗口。");
        }
        if (!enabled || !desktop)
        {
            _desktopAiBall?.CloseFromHost();
            _desktopAiBall = null;
        }
        else if (IsLoaded)
        {
            if (_desktopAiBall == null)
            {
                _desktopAiBall = new AiFloatingBallWindow(settings, OpenFloatingAiChat, () => CreateAiBallMenu(desktop: true),
                    SaveDesktopAiBallPosition, () => { _desktopAiBall = null; CloseAiFloatingBall(); });
                _desktopAiBall.Show();
            }
            else _desktopAiBall.ApplySettings(settings);
        }
        SynchronizeFloatingAiChatHost();
    }

    private void OpenAiFloatingEntry()
    {
        if (FloatingBetaSettings.Enabled) OpenFloatingAiChat();
        else
        {
            var menu = AiFloatingButton.ContextMenu ??= CreateAiBallMenu();
            menu.PlacementTarget = AiFloatingButton;
            menu.Placement = PlacementMode.Top;
            menu.IsOpen = true;
        }
    }

    private ContextMenu CreateAiBallMenu(bool desktop = false)
    {
        var menu = new ContextMenu();
        menu.Opened += (_, _) => PopulateAiBallMenu(menu, desktop);
        PopulateAiBallMenu(menu, desktop);
        return menu;
    }

    private void PopulateAiBallMenu(ContextMenu menu, bool desktop)
    {
        menu.Items.Clear();
        var settings = FloatingBetaSettings;
        MenuItem Add(string label, Action action, string? hint = null)
        {
            var item = new MenuItem { Header = label, ToolTip = hint };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }
        Add(settings.Enabled ? XCL2.App.Services.Loc.T("Str_Legacy_920ab73b67b0289c", "打开聊天悬浮窗") : XCL2.App.Services.Loc.T("Str_Legacy_e23f0cbf901f1317", "打开 AI 助手"), settings.Enabled ? OpenFloatingAiChat : NavigateToAiAssistant,
            XCL2.App.Services.Loc.T("Str_Legacy_208825d464a3b78d", "继续当前对话；窗口关闭后仍可从这里重新打开。"));
        if (_aiSideDrawer?.Current != null) Add(XCL2.App.Services.Loc.T("Str_Legacy_ed5fc01eaf97d12a", "继续查看右侧 AI / 分析报告"), RevealAiSideDrawer);
        Add(Loc.T("Str_AiSettings_Floating", "AI 悬浮球设置"),
            () => OpenAiFloatingSettings(desktop && _desktopAiBall is { IsVisible: true } ball ? ball : this),
            Loc.T("Str_Legacy_c7a5b72c4f432619", "设置悬浮球颜色、样式、图片、显示范围，以及悬浮球和聊天窗口各自的置顶状态。"));
        if (settings.Enabled)
        {
            var current = _floatingAiChat?.Panel.FloatingConfig;
            var modeMenu = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_1f1c2d5014538f47", "工作模式") };
            foreach (var pair in new[] { (AiWorkMode.Build, XCL2.App.Services.Loc.T("Str_Legacy_0920d2f778aa1428", "Building · 执行")), (AiWorkMode.Plan, XCL2.App.Services.Loc.T("Str_Legacy_9fb5947de7a160bc", "Plan · 规划")),
                (AiWorkMode.Agent, XCL2.App.Services.Loc.T("Str_Legacy_55020d8cd89d2285", "Agent · 智能执行")), (AiWorkMode.Chat, XCL2.App.Services.Loc.T("Str_Legacy_5ec41a1da13f9885", "纯聊天")) })
            {
                var mode = pair.Item1;
                var item = new MenuItem { Header = pair.Item2, IsCheckable = true,
                    IsChecked = (current?.WorkMode ?? settings.WorkMode) == mode };
                item.Click += (_, _) => ChangeFloatingMode(mode);
                modeMenu.Items.Add(item);
            }
            menu.Items.Add(modeMenu);
            var modelMenu = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_a3f49f74a21412d8", "模型"), IsEnabled = _floatingAiChat?.Panel.CanChangeFloatingModel != false };
            var route = current?.RoutingMode ?? settings.RoutingMode;
            foreach (var pair in new[] { (AiRoutingMode.Auto, XCL2.App.Services.Loc.T("Str_Legacy_9945ecf9b4dbc379", "自动路由")), (AiRoutingMode.Normal, XCL2.App.Services.Loc.T("Str_Legacy_b6fc78fc1c6a39b2", "普通默认模型")), (AiRoutingMode.Expert, XCL2.App.Services.Loc.T("Str_Legacy_a6504421b024794c", "专家默认模型")) })
            {
                var selectedRoute = pair.Item1;
                var item = new MenuItem { Header = pair.Item2, IsCheckable = true, IsChecked = route == selectedRoute };
                item.Click += (_, _) => ChangeFloatingModel(null, selectedRoute);
                modelMenu.Items.Add(item);
            }
            modelMenu.Items.Add(new Separator());
            modelMenu.Items.Add(new MenuItem { StaysOpenOnClick = true, Padding = new Thickness(0),
                Header = new AiModelMenuPicker(AiModelIds.GetCatalog(current ?? AiAssistantConfig),
                    current?.SelectedModel ?? settings.SelectedModel,
                    key => ChangeFloatingModel(key, AiRoutingMode.SpecificModel), () => menu.IsOpen = false) });
            menu.Items.Add(modelMenu);
            var ballTopmost = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_f13520f13805121d", "悬浮球置顶"), IsCheckable = true, IsChecked = settings.BallTopmost,
                ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_0d1553d3efda095f", "桌面悬浮球保持在其他普通窗口上方；不改变聊天窗口的置顶状态。") };
            ballTopmost.Click += (_, _) => SetAiFloatingTopmost(ball: true, enabled: ballTopmost.IsChecked);
            menu.Items.Add(ballTopmost);
            var chatTopmost = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_8d41a8c8047efaa6", "聊天窗口置顶"), IsCheckable = true, IsChecked = settings.ChatTopmost,
                ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_5881af65e781f762", "桌面聊天窗口保持在其他普通窗口上方；不改变悬浮球的置顶状态。") };
            chatTopmost.Click += (_, _) => SetAiFloatingTopmost(ball: false, enabled: chatTopmost.IsChecked);
            menu.Items.Add(chatTopmost);
            Add(XCL2.App.Services.Loc.T("Str_Legacy_60a8d5951b0153a4", "关闭 Beta，保留普通入口"), () =>
            {
                if (TryChangeFloatingActivation(new AiFloatingActivation(AiAssistantConfig.ShowFloatingButton, false, false)))
                    HideFloatingAiChat();
            });
        }
        menu.Items.Add(new Separator());
        Add(XCL2.App.Services.Loc.T("Str_Legacy_23a35650385818e5", "关闭悬浮球"), CloseAiFloatingBall, XCL2.App.Services.Loc.T("Str_Legacy_ab22266a883e821d", "隐藏悬浮球；可以在 AI 助手设置中重新开启。"));
    }

    internal void SetAiFloatingTopmost(bool ball, bool enabled)
    {
        var settings = FloatingBetaSettings;
        var previous = ball ? settings.BallTopmost : settings.ChatTopmost;
        if (ball) settings.BallTopmost = enabled;
        else settings.ChatTopmost = enabled;
        try
        {
            ConfigService.Save();
        }
        catch (Exception ex)
        {
            if (ball) settings.BallTopmost = previous;
            else settings.ChatTopmost = previous;
            ErrorPresenter.LogFallback("保存 AI 悬浮窗置顶设置失败", ex);
            ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_c288cc8065f77ebb", "置顶设置未能保存，请稍后再试。"));
            return;
        }
        // A preference toggle must not restore a minimized chat or reopen a hidden drawer.
        _desktopAiBall?.ApplySettings(settings);
        _floatingAiChat?.ApplyScope(settings.Scope);
    }

    internal bool OpenAiFloatingSettings(Window owner, AiFloatingActivation? initial = null)
    {
        if (_floatingBetaShuttingDown) return false;
        var activation = initial ?? new AiFloatingActivation(
            AiAssistantConfig.ShowFloatingButton, AiAssistantConfig.FloatingBetaOptIn, AiAssistantConfig.FloatingBetaAcknowledged);
        var dialog = new AiFloatingBetaSettingsDialog(owner, FloatingBetaSettings, activation, (draft, edited) =>
            CommitFloatingSettings(FloatingBetaSettings.WithAppearance(draft), edited));
        // Scope and visibility can destroy the window which owns this dialog.
        if (dialog.ShowDialog() != true) return false;
        SynchronizeAiFloatingBeta();
        ToastService.ShowInfo(Loc.T("Str_Legacy_8a60dbc711b3911c", "设置已保存。"));
        return true;
    }

    private void CommitFloatingSettings(AiFloatingBetaSettings next, AiFloatingActivation requested)
    {
        var previous = FloatingBetaSettings;
        var assistant = AiAssistantConfig;
        var oldActivation = new AiFloatingActivation(assistant.ShowFloatingButton, assistant.FloatingBetaOptIn, assistant.FloatingBetaAcknowledged);
        var oldVisible = ConfigService.Config.AiAssistantFloatingButton;
        next.Enabled = AiOfflineAnswerPolicy.BetaEnabled(requested.Visible, requested.OptIn, requested.Acknowledged);
        ConfigService.Config.AiFloatingBeta = next;
        try
        {
            assistant.ShowFloatingButton = requested.Visible;
            assistant.FloatingBetaOptIn = requested.OptIn;
            assistant.FloatingBetaAcknowledged = requested.Acknowledged;
            ConfigService.Config.AiAssistantFloatingButton = requested.Visible;
            ConfigService.Save();
        }
        catch
        {
            ConfigService.Config.AiFloatingBeta = previous;
            assistant.ShowFloatingButton = oldActivation.Visible;
            assistant.FloatingBetaOptIn = oldActivation.OptIn;
            assistant.FloatingBetaAcknowledged = oldActivation.Acknowledged;
            ConfigService.Config.AiAssistantFloatingButton = oldVisible;
            throw;
        }
    }

    private bool TryChangeFloatingActivation(AiFloatingActivation requested)
    {
        try { CommitFloatingSettings(FloatingBetaSettings.Copy(), requested); }
        catch (Exception ex)
        {
            ToastService.ShowWarning(Loc.F("Str_Legacy_80cb9bb2dc5fefdf", "保存悬浮球设置失败：{0}", ex.Message));
            // The desktop button may already have received a native Close.
            SynchronizeAiFloatingBeta();
            return false;
        }
        SynchronizeAiFloatingBeta();
        return true;
    }

    internal AiAssistantConfig CreateFloatingAiConfig()
    {
        var local = JsonSerializer.Deserialize<AiAssistantConfig>(JsonSerializer.Serialize(AiAssistantConfig)) ?? new AiAssistantConfig();
        var settings = FloatingBetaSettings;
        local.WorkMode = AiWorkModePolicy.Normalize(settings.WorkMode);
        local.RoutingMode = Enum.IsDefined(settings.RoutingMode) ? settings.RoutingMode : AiRoutingMode.Auto;
        local.AutoModelRouting = local.RoutingMode == AiRoutingMode.Auto;
        if (AiModelIds.FindInCatalog(local, settings.SelectedModel) is { } model) local.SelectedModel = model.ModelKey;
        local.LastSessionId = System.Text.RegularExpressions.Regex.IsMatch(settings.SessionId ?? "", "^[a-f0-9]{32}$") ? settings.SessionId : null;
        local.ShowTaskSelectionBar = false;
        return local;
    }

    internal void RefreshFloatingAiPreferences()
    {
        if (_floatingAiChat == null || _floatingBetaShuttingDown) return;
        var panel = _floatingAiChat.Panel;
        panel.ApplyLocalAnswerPreferences(AiAssistantConfig.TokenSaverMode, AiAssistantConfig.PseudoAiMode);
        var previous = panel.FloatingConfig;
        var local = CreateFloatingAiConfig();
        local.WorkMode = previous.WorkMode;
        local.RoutingMode = previous.RoutingMode;
        local.AutoModelRouting = previous.AutoModelRouting;
        local.SelectedModel = previous.SelectedModel;
        local.LastSessionId = previous.LastSessionId;
        panel.ApplyConfig(local);
    }

    private void OpenFloatingAiChat()
    {
        if (_floatingBetaShuttingDown || _openingFloatingAiChat || _revokingAiTerms) return;
        _openingFloatingAiChat = true;
        try
        {
            // These existing agreement flows are hosted by MainWindow's overlay. Restore it only
            // for first-use confirmation; approved desktop chat does not depend on its visibility.
            if (ConfigService.Config.RestrictedMode || AiAssistantConfig.AcceptedTermsVersion < AiTermsDialog.CurrentVersion)
            {
                if (!IsVisible) Show();
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
            }
            if (!EnsureNotRestrictedModeForAi() || !EnsureAiTermsAccepted()) return;
            if (_floatingAiChat == null)
            {
                _floatingAiChat = new AiFloatingChatWindow(this, CreateFloatingAiConfig(), SaveFloatingQuickConfig,
                    () => OpenAiFloatingSettings(_floatingAiChat is { IsVisible: true } chat ? chat : this));
                _floatingAiChat.LauncherRevealRequested = PresentFloatingAiChat;
                _floatingAiChat.LauncherCollapseRequested = HideFloatingAiChat;
                var work = SystemParameters.WorkArea;
                _floatingAiChat.Left = Math.Clamp(Left + ActualWidth - _floatingAiChat.Width - 24, work.Left, Math.Max(work.Left, work.Right - _floatingAiChat.Width));
                _floatingAiChat.Top = Math.Clamp(Top + ActualHeight - _floatingAiChat.Height - 24, work.Top, Math.Max(work.Top, work.Bottom - _floatingAiChat.Height));
            }
            _floatingAiChat.ApplyScope(FloatingBetaSettings.Scope);
            PresentFloatingAiChat();
        }
        catch (Exception ex) { MessageBoxDialog.ShowError(XCL2.App.Services.Loc.F("Str_Legacy_65d61356a905d5e0", "打开 AI 悬浮聊天失败：{0}", (ex.Message))); }
        finally { _openingFloatingAiChat = false; }
    }

    internal void DockFloatingAiChat()
    {
        if (_floatingAiChat == null || _floatingBetaShuttingDown) return;
        var previous = FloatingBetaSettings.Scope;
        FloatingBetaSettings.Scope = AiFloatingBallScope.Launcher;
        try { ConfigService.Save(); }
        catch (Exception ex)
        {
            FloatingBetaSettings.Scope = previous;
            ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_3c1ccd43cc663bae", "未能保存聊天位置：{0}", (ex.Message)));
            return;
        }
        _floatingAiChat.Hide();
        _floatingAiChat.ApplyScope(AiFloatingBallScope.Launcher);
        RestoreFromTray();
        PresentFloatingAiChat();
        SynchronizeAiFloatingBeta();
    }

    private void SaveFloatingQuickConfig(AiAssistantConfig local)
    {
        var settings = FloatingBetaSettings;
        var sessionId = local.LastSessionId ?? "";
        // A retained conversation is loaded again when it is docked or reopened.
        // Saving identical values also queues a launcher palette/opacity refresh.
        if (!_retryFloatingQuickSave && settings.WorkMode == local.WorkMode && settings.RoutingMode == local.RoutingMode
            && settings.SelectedModel == local.SelectedModel && settings.SessionId == sessionId) return;
        settings.WorkMode = local.WorkMode;
        settings.RoutingMode = local.RoutingMode;
        settings.SelectedModel = local.SelectedModel;
        settings.SessionId = sessionId;
        _retryFloatingQuickSave = !SaveAiFloatingBeta();
    }

    private void ChangeFloatingMode(AiWorkMode mode)
    {
        if (_floatingAiChat != null) _floatingAiChat.Panel.SelectFloatingMode(mode);
        else
        {
            var settings = FloatingBetaSettings;
            var previous = settings.WorkMode;
            settings.WorkMode = mode;
            if (!SaveAiFloatingBeta()) settings.WorkMode = previous;
        }
    }

    private void ChangeFloatingModel(string? key, AiRoutingMode route)
    {
        if (_floatingAiChat != null) _floatingAiChat.Panel.SelectFloatingModel(key, route);
        else
        {
            var settings = FloatingBetaSettings;
            var previous = (settings.RoutingMode, settings.SelectedModel);
            settings.RoutingMode = route;
            if (!string.IsNullOrWhiteSpace(key)) settings.SelectedModel = key;
            if (!SaveAiFloatingBeta()) (settings.RoutingMode, settings.SelectedModel) = previous;
        }
    }

    private void SaveDesktopAiBallPosition()
    {
        if (_desktopAiBall == null) return;
        FloatingBetaSettings.DesktopLeft = _desktopAiBall.Left;
        FloatingBetaSettings.DesktopTop = _desktopAiBall.Top;
        SaveAiFloatingBeta();
    }

    private bool SaveAiFloatingBeta()
    {
        try { ConfigService.Save(); return true; }
        catch (Exception ex) { ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_80cb9bb2dc5fefdf", "保存悬浮球设置失败：{0}", (ex.Message))); return false; }
    }

    private void CloseAiFloatingBall() =>
        TryChangeFloatingActivation(new AiFloatingActivation(false, AiAssistantConfig.FloatingBetaOptIn, AiAssistantConfig.FloatingBetaAcknowledged));
}
