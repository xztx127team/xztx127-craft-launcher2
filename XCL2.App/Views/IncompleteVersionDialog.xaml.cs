using System.Windows;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>
/// 启动前完整性检查发现问题时的处理方式选择弹窗。
/// </summary>
public partial class IncompleteVersionDialog : OverlayDialogControl, IRequiredOverlayDialog
{
    public enum ResultChoice
    {
        /// <summary>先补全缺失/损坏的文件，完成后重新检查并启动。</summary>
        ContinueAndRepair,
        /// <summary>只是不再显示在实例列表里，磁盘文件不动（复用 InstanceDeletionService.HideFromList）。</summary>
        RemoveFromList,
        /// <summary>物理删除本地文件 + 从列表移除。具体是永久删除还是移入回收站，见 DeleteMode。</summary>
        DeleteFromDisk,
        /// <summary>不补全，直接尝试使用当前文件；诊断记录失败也不改变这个选择。</summary>
        ContinueWithExistingFiles,
        ChangeSearchPaths,
    }

    /// <summary>用户最终选择；ShowModal 返回 true 时保证有值。</summary>
    public ResultChoice? Result { get; private set; }

    /// <summary>Result == DeleteFromDisk 时，具体是哪种删除方式。</summary>
    public DeleteInstanceChoiceDialog.DeleteChoice DeleteMode { get; private set; }
        = DeleteInstanceChoiceDialog.DeleteChoice.DeleteToRecycleBin;

    public IncompleteVersionDialog(string instanceName, IReadOnlyList<string> problems,
        bool canContinue = true, string? summary = null, string? title = null, bool canRepairOnline = true)
    {
        InitializeComponent();
        if (Application.Current?.MainWindow is { } owner) OverlayViewportSizing.Observe(this, owner, viewport =>
        { Width = Math.Min(520, viewport.Width); MaxHeight = viewport.Height; });
        TitleText.Text = $"「{instanceName}」{title ?? "启动文件检查发现问题"}";
        if (!string.IsNullOrWhiteSpace(summary)) SubtitleText.Text = summary + (canContinue
            ? XCL2.App.Services.Loc.T("Str_Legacy_804b203436aa4057", "\n继续时不会自动补全或再次要求确认。文件缺失可能导致游戏退出、贴图或声音异常。") : "");
        ContinueExistingBtn.IsEnabled = canContinue;
        if (!canRepairOnline)
        {
            RepairBtn.IsEnabled = false;
            RepairBtn.ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_f25d858f5327e21c", "当前为离线启动检查。可跳过补全继续启动；需要下载时，在设置中切换为自动或在线。");
        }
        if (!canContinue) ContinueExistingBtn.ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_ee138f67b8f98005", "当前启动入口或路径无效，需先修正；普通依赖缺失不会禁用此按钮。");
        ProblemsText.Text = problems.Count == 0
            ? XCL2.App.Services.Loc.T("Str_Legacy_7d334893d4392b15", "未确认有缺失的启动文件。")
            : string.Join("\n", problems.Take(30)) + (problems.Count > 30 ? XCL2.App.Services.Loc.F("Str_Legacy_49bcc43584ff7922", "\n...等共 {0} 项", (problems.Count)) : "");
    }

    private void Repair_Click(object sender, RoutedEventArgs e)
    {
        Result = ResultChoice.ContinueAndRepair;
        CloseWith(true);
    }

    private void RemoveFromList_Click(object sender, RoutedEventArgs e)
    {
        Result = ResultChoice.RemoveFromList;
        CloseWith(true);
    }

    /// <summary>
    /// "删除本地文件以及显示"：复用已有的 DeleteInstanceChoiceDialog 里"从电脑中删除
    /// （永久/回收站）"这两个选项——不重复实现一遍选择 UI。用户在子弹窗里选"取消"时，
    /// 该弹窗保持打开，不当作最终结果。永久删除额外要求 xztx127 确认（跟
    /// VersionSelectPage 里已有的删除流程保持同一套确认口径）；回收站不需要。
    /// </summary>
    private void DeleteFiles_Click(object sender, RoutedEventArgs e)
    {
        var choiceDlg = new DeleteInstanceChoiceDialog(TitleText.Text);
        if (choiceDlg.ShowDialog() != true || choiceDlg.Choice == null) return;
        if (choiceDlg.Choice == DeleteInstanceChoiceDialog.DeleteChoice.RemoveFromList)
        {
            // 理论上不会走到该分支（这里复用的子弹窗本来是给"删除本地文件"用的），
            // 但防御性地按"仅从列表删除"处理，而不是当成删除文件。
            Result = ResultChoice.RemoveFromList;
            CloseWith(true);
            return;
        }

        if (choiceDlg.Choice == DeleteInstanceChoiceDialog.DeleteChoice.DeleteFromDisk)
        {
            var confirmDlg = new DangerousConfirmDialog(
                XCL2.App.Services.Loc.T("Str_Legacy_8a4e291c30191ca8", "永久删除本地文件"),
                XCL2.App.Services.Loc.T("Str_Legacy_3cc3cd706166512a", "将彻底删除该版本目录下的所有文件（存档、mod、资源包、日志等），此操作不可撤销。"));
            if (confirmDlg.ShowDialog() != true || !confirmDlg.Confirmed) return;
        }

        DeleteMode = choiceDlg.Choice.Value;
        Result = ResultChoice.DeleteFromDisk;
        CloseWith(true);
    }

    private void ContinueExisting_Click(object sender, RoutedEventArgs e)
    {
        Result = ResultChoice.ContinueWithExistingFiles;
        CloseWith(true);
    }

    private void SearchPaths_Click(object sender, RoutedEventArgs e)
    {
        Result = ResultChoice.ChangeSearchPaths;
        CloseWith(true);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        CloseWith(false);
    }
}
