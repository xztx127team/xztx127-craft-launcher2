using System.Windows;
using System.Text.Json;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class AiAssistantSettingsPanel
{
    private AiFloatingActivation _committedFloating;
    private static AiFloatingActivation FloatingActivation(AiAssistantConfig config) =>
        new(config.ShowFloatingButton, config.FloatingBetaOptIn, config.FloatingBetaAcknowledged);

    private AiFloatingActivation DraftFloating => new(FloatingButtonCheck.IsChecked == true, FloatingBetaOptInCheck.IsChecked == true,
        FloatingBetaAcknowledgedCheck.IsChecked == true);

    private AiFloatingActivation ResolveFloating(AiAssistantConfig live)
    {
        // A second settings window may have changed these independent switches.
        var draft = DraftFloating;
        return new(draft.Visible == _committedFloating.Visible ? live.ShowFloatingButton : draft.Visible,
            draft.OptIn == _committedFloating.OptIn ? live.FloatingBetaOptIn : draft.OptIn,
            draft.Acknowledged == _committedFloating.Acknowledged ? live.FloatingBetaAcknowledged : draft.Acknowledged);
    }

    private void AcceptFloating(AiAssistantConfig config)
    {
        _committedFloating = FloatingActivation(config);
        FloatingButtonCheck.IsChecked = config.ShowFloatingButton;
        FloatingBetaOptInCheck.IsChecked = config.FloatingBetaOptIn;
        FloatingBetaAcknowledgedCheck.IsChecked = config.FloatingBetaAcknowledged;
    }

    private void FloatingAppearance_Click(object sender, RoutedEventArgs e)
    {
        if (Application.Current.MainWindow is not MainWindow launcher || Window.GetWindow(this) is not { } owner) return;
        using var pause = SuspendAutoSave();
        if (launcher.OpenAiFloatingSettings(owner, ResolveFloating(launcher.AiAssistantConfig)))
            AcceptFloating(launcher.AiAssistantConfig);
    }

    private void LocalModeOptions_Changed(object sender, RoutedEventArgs e) => RefreshLocalModeOptions();

    private void RefreshLocalModeOptions()
    {
        if (FloatingBetaOptionsPanel != null)
            FloatingBetaOptionsPanel.Visibility = FloatingButtonCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (PseudoAiOptionsPanel != null)
        {
            bool enabled = TokenSaverCheck != null && TokenSaverCheck.IsChecked == true;
            PseudoAiOptionsPanel.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            PseudoAiOptionsPanel.IsEnabled = enabled;
        }
    }

    // This switch is usable even when an unrelated provider/key draft is incomplete.
    // Save only this preference, without committing any other editor fields.
    private void PersistTokenSaverPreference()
    {
        if (_autoSaving || _closeApproved) return;
        var live = ConfigService.Active?.Config.AiAssistant ?? _currentConfig;
        var previous = live.TokenSaverMode;
        try
        {
            var next = JsonSerializer.Deserialize<AiAssistantConfig>(JsonSerializer.Serialize(live)) ?? new AiAssistantConfig();
            next.TokenSaverMode = TokenSaverCheck.IsChecked == true;
            Saved?.Invoke(this, next);
            _currentConfig = next;
            AutoSaveStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_020dc9d7dcc73a7c", "省 Token 开关已保存；其他未完成的设置保持草稿。");
        }
        catch
        {
            _loading = true;
            try { TokenSaverCheck.IsChecked = previous; }
            finally { _loading = false; }
            AutoSaveStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_08d0895f34aaa13c", "省 Token 开关未能保存，请检查配置目录后重试。");
        }
    }
}
