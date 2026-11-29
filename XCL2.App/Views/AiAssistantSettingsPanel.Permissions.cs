using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class AiAssistantSettingsPanel
{
    public sealed class ExactCommandPermissionRow
    {
        public string Shell { get; set; } = "powershell";
        public string Command { get; set; } = "";
        public bool Allowed { get; set; }
    }
    private readonly ObservableCollection<ExactCommandPermissionRow> _exactCommandPermissions = new();
    private readonly Dictionary<string, CheckBox> _commandPermissionChecks = new(StringComparer.Ordinal);
    private static readonly (string Key, string Label)[] CommandCategories = {
        ("Post", "Post · 内置工具"), ("PowerShell", "PowerShell"), ("Shell", "Shell"), ("Cmd", "CMD"), ("Python", "Python") };
    private static readonly (string Key, string Label)[] CommandOperations = {
        ("Read", Loc.T("Str_AiPermission_Read", "读取")), ("Create", Loc.T("Str_AiPermission_Create", "新建")), ("Modify", Loc.T("Str_AiPermission_Modify", "修改")), ("Delete", Loc.T("Str_AiPermission_Delete", "删除")),
        ("RunPython", "运行 Python"), ("ShellCommand", "Shell 命令"), ("Other", "其他 / 未识别"),
        ("OpenWindow", Loc.T("Str_AiPermission_OpenWindow", "打开窗口")), ("CloseWindow", Loc.T("Str_AiPermission_CloseWindow", "关闭窗口")), ("MouseMove", Loc.T("Str_AiPermission_MouseMove", "鼠标移动")),
        ("MouseClick", Loc.T("Str_AiPermission_MouseClick", "鼠标点击")), ("MouseRightClick", Loc.T("Str_AiPermission_MouseRightClick", "鼠标右键")), ("Keyboard", "键盘") };

    private void LoadCommandPermissionSettings(AiAssistantConfig config)
    {
        if (_commandPermissionChecks.Count == 0)
        {
            AddPermissionChecks(CommandCategoryPermissionsPanel, CommandCategories);
            AddPermissionChecks(CommandOperationPermissionsPanel, CommandOperations);
            ExactCommandPermissionsGrid.ItemsSource = _exactCommandPermissions;
        }
        var permissions = config.CommandPermissions ?? new AiCommandPermissions();
        foreach (var pair in _commandPermissionChecks)
            pair.Value.IsChecked = typeof(AiCommandPermissions).GetProperty(pair.Key)?.GetValue(permissions) is true;
        AllowAllShellCommandsCheck.IsChecked = config.AllowAllShellCommands;
        _exactCommandPermissions.Clear();
        foreach (var pair in permissions.ExactCommands ?? new Dictionary<string, bool>())
        {
            var separator = pair.Key.IndexOf('|');
            if (separator <= 0) continue;
            _exactCommandPermissions.Add(new ExactCommandPermissionRow { Shell = pair.Key[..separator], Command = pair.Key[(separator + 1)..], Allowed = pair.Value });
        }
        AgentAnimationProfileCombo.SelectedItem = AgentAnimationProfileCombo.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(i => Equals(i.Tag, config.AgentAnimationProfile.ToString())) ?? AgentAnimationProfileCombo.Items[0];
    }

    private void AddPermissionChecks(Panel target, IEnumerable<(string Key, string Label)> fields)
    {
        foreach (var (key, label) in fields)
        {
            var check = new CheckBox { Content = label, Margin = new Thickness(0, 4, 16, 4), MinWidth = 90 };
            _commandPermissionChecks[key] = check;
            target.Children.Add(check);
        }
    }

    private AiCommandPermissions SnapshotCommandPermissions()
    {
        ExactCommandPermissionsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        ExactCommandPermissionsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        var permissions = new AiCommandPermissions();
        foreach (var pair in _commandPermissionChecks)
            typeof(AiCommandPermissions).GetProperty(pair.Key)?.SetValue(permissions, pair.Value.IsChecked == true);
        permissions.ExactCommands = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var row in _exactCommandPermissions)
        {
            if (string.IsNullOrWhiteSpace(row.Command)) continue;
            var key = AiCommandPermissionService.GetCommandKey(row.Shell, row.Command);
            // Duplicate deny always wins over allow.
            permissions.ExactCommands[key] = !permissions.ExactCommands.TryGetValue(key, out var previous) ? row.Allowed : previous && row.Allowed;
        }
        return permissions;
    }

    private AiAgentAnimationProfile GetAgentAnimationProfile() => AgentAnimationProfileCombo.SelectedItem is ComboBoxItem { Tag: string tag }
        && Enum.TryParse<AiAgentAnimationProfile>(tag, out var profile) && Enum.IsDefined(profile) ? profile : AiAgentAnimationProfile.Balanced;

    private void SelectAllCommandPermissions_Click(object sender, RoutedEventArgs e)
    {
        if (!MessageBoxDialog.ShowConfirm(Loc.T("Str_AiPermission_AllowAllPrompt", "这会允许所有 Shell 类别和操作，并免除逐次确认。命令以当前用户权限运行，可能修改工作目录外的文件和操作电脑。是否启用？"), Loc.T("Str_AiPermission_AllowAllTitle", "允许全部执行权限"))) return;
        ExactCommandPermissionsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        ExactCommandPermissionsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        foreach (var check in _commandPermissionChecks.Values) check.IsChecked = true;
        foreach (var row in _exactCommandPermissions) row.Allowed = true;
        ExactCommandPermissionsGrid.Items.Refresh();
        AllowShellCommandsCheck.IsChecked = true;
        AllowAllShellCommandsCheck.IsChecked = true;
    }
    private void ClearCommandPermissions_Click(object sender, RoutedEventArgs e)
    {
        ExactCommandPermissionsGrid.CancelEdit(DataGridEditingUnit.Cell);
        ExactCommandPermissionsGrid.CancelEdit(DataGridEditingUnit.Row);
        foreach (var check in _commandPermissionChecks.Values) check.IsChecked = false;
        foreach (var row in _exactCommandPermissions) row.Allowed = false;
        ExactCommandPermissionsGrid.Items.Refresh();
        AllowShellCommandsCheck.IsChecked = false;
        AllowAllShellCommandsCheck.IsChecked = false;
        SystemControlAccessCheck.IsChecked = false;
        UnrestrictedAccessCheck.IsChecked = false;
        AbsoluteAccessCheck.IsChecked = false;
        FullAccessCheck.IsChecked = false;
        SelectWorkMode(AiWorkMode.Plan);
        ScheduleAutoSave();
    }

    private void ReadOnlyCommandPermissions_Click(object sender, RoutedEventArgs e)
    {
        ClearCommandPermissions_Click(sender, e);
        foreach (var key in new[] { "Post", "Read" })
            if (_commandPermissionChecks.TryGetValue(key, out var check)) check.IsChecked = true;
        // Plan is enforced by the execution layer. A "read" checkbox alone cannot
        // establish that arbitrary shell code is read-only.
        SelectWorkMode(AiWorkMode.Plan);
    }

    private void RevokeToolPermissions_Click(object sender, RoutedEventArgs e)
    {
        using var pause = SuspendAutoSave();
        AiAssistantConfig next;
        var hadDraft = true;
        try
        {
            if (Saved == null) throw new InvalidOperationException("No settings persistence handler is attached.");
            // Draft validation must never block revocation.
            try { hadDraft = HasUnsavedSettings(); } catch { }
            next = AiPermissionRevocation.CreateSnapshot(ConfigService.Active?.Config.AiAssistant ?? _currentConfig);
            // Publish only after durable save succeeds. No model, key, URL or unfinished
            // numeric field from this editor can block or expand this restrictive action.
            Saved.Invoke(this, next);
        }
        catch
        {
            ShowSettingsWarning(Loc.T("Str_AiPermission_RevokeFailed", "无法保存权限撤销，原权限仍可能生效。请先停止当前任务，检查配置目录后重试。"),
                Loc.T("Str_AiPermission_RevokeNow", "立即撤销工具权限"));
            return;
        }
        _currentConfig = next;
        ClearCommandPermissions_Click(sender, e);
        AllowCrashLogCheck.IsChecked = false;
        if (!hadDraft) _savedDraftFingerprint = CreateDraftFingerprint();
        AutoSaveStatusText.Text = Loc.T("Str_AiPermission_RevokedNow", "工具权限已撤销并保存；已发出的操作可能已产生部分修改。");
        ToastService.ShowSuccess(AutoSaveStatusText.Text);
    }

    private static void RestrictImportedCommandPermissions(AiAssistantConfig config, AiCommandPermissions? imported)
    {
        if (imported == null) return;
        config.CommandPermissions ??= new AiCommandPermissions();
        foreach (var property in typeof(AiCommandPermissions).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.PropertyType == typeof(bool)))
            if (property.GetValue(imported) is false) property.SetValue(config.CommandPermissions, false);
        config.CommandPermissions.ExactCommands ??= new();
        foreach (var pair in imported.ExactCommands ?? new())
            if (!pair.Value) config.CommandPermissions.ExactCommands[pair.Key] = false;
    }
}
