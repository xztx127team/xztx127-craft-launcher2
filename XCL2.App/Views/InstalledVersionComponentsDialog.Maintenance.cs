using System.Windows;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class InstalledVersionComponentsDialog
{
    private async Task ApplyComponentMaintenanceAsync(InstalledVersionChange change)
    {
        if (change.MinecraftVersion != _version.McVersion)
        {
            StatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_2bea495b000805c0", "更改 Minecraft 版本需要先勾选“迁移 Minecraft 版本”，再选择备份方式。");
            return;
        }
        if (!MessageBoxDialog.ShowConfirm(XCL2.App.Services.Loc.F("Str_Legacy_93fed080b1505d7c", "{0}\n\n将自动创建操作前备份，在暂存目录下载并校验组件，再更新本实例的启动文件。\n模组、存档、配置与目录设置保持不变；更换或降级加载器后，现有模组可能需要手动匹配。\n修改完成后请先验证游戏正常，再继续使用重要存档。", (ChangeSummary.Text)), XCL2.App.Services.Loc.F("Str_Legacy_84fd57c67e07460d", "确认{0}", (ApplyButton.Content)))) return;

        _busy = true;
        SelectionPanel.IsEnabled = MigrationBackupPanel.IsEnabled = MigrationNextPanel.IsEnabled = false;
        ReplaceCompositeCheck.IsEnabled = ComponentList.IsEnabled = ModsButton.IsEnabled = ApplyButton.IsEnabled = false;
        CloseButton.Content = XCL2.App.Services.Loc.T("Str_Legacy_01c253bdbd81d54e", "取消操作");
        OperationProgress.Visibility = Visibility.Visible;
        OperationProgress.IsIndeterminate = true;
        var succeeded = false;
        try
        {
            await EnsureIdleAsync();
            Exception? deferredInstallerCleanup = null;
            _operation = DownloadQueueService.Instance.StartNew(XCL2.App.Services.Loc.F("Str_Legacy_80a3ee8c2914c3c2", "维护组件 · {0}", (_version.Id)), async (item, ct) =>
            {
                _operation = item;
                var queueProgress = item.CreateProgress();
                var progress = new Progress<ProgressInfo>(value =>
                {
                    queueProgress.Report(value);
                    if (!_ready) return;
                    StatusText.Text = value.Stage + (string.IsNullOrEmpty(value.CurrentFile) ? "" : "\n" + value.CurrentFile);
                    OperationProgress.IsIndeterminate = value.Total <= 0;
                    OperationProgress.Maximum = Math.Max(1, value.Total);
                    OperationProgress.Value = value.Done;
                });
                try
                {
                    _componentBackup = await new InstalledVersionMaintenanceService(_owner.ConfigService.Config)
                        .ApplyAsync(_root, _version.Id, change, progress, ct, EnsureIdleAsync, () =>
                        {
                            item.SupportsCancel = false;
                            CloseButton.IsEnabled = false;
                        });
                }
                catch (Exception error) when (InstallerProcessLifetime.RequiresPreservedDirectory(error))
                { deferredInstallerCleanup = error; throw; }
                item.CompletionText = XCL2.App.Services.Loc.T("Str_Legacy_0d16b96019790b2f", "组件已更新；模组、存档、配置和目录设置已保留");
            }, _version.Id, _root, supportsPause: false, supportsRetry: false, supportsCancel: true, originPage: XCL2.App.Services.Loc.T("Str_Legacy_5f42f7f73d824ed7", "组件管理"));
            var result = await _operation.Completion;
            if (result == DownloadQueueItemStatus.Completed)
            {
                Changed = succeeded = true;
                _inventoryReady = false;
                // A previous migration's test evidence no longer describes this component selection.
                InvalidatePersistedVerification();
                try { await RefreshInventoryAsync(); _inventoryReady = true; }
                catch (Exception error) { StatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_0b53a5ff7d11827c", "组件修改已完成，清单刷新失败：{0}", (error.Message)); }
                if (_inventoryReady) StatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_23fd7045d2fd38f8", "组件修改已完成。模组、存档、配置和目录设置已保留。\n操作前备份：{0}", (_componentBackup));
                BackupFolderButton.IsEnabled = true;
                ToastService.ShowSuccess(XCL2.App.Services.Loc.T("Str_Legacy_36c4f8b29af7e24c", "组件修改已完成，已自动备份。请先检查模组兼容性并测试启动。"));
            }
            else if (result == DownloadQueueItemStatus.Canceled)
                StatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_c9e9ca2cac138632", "组件维护已取消，原启动文件保持不变。{0}", ((deferredInstallerCleanup == null ? "" : "\n" + deferredInstallerCleanup.Message)));
            else StatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_a0ae48131c029865", "组件维护未完成：{0}", ((_operation.LastError?.Message ?? _operation.StatusText)));
        }
        catch (Exception error) { StatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_a0ae48131c029865", "组件维护未完成：{0}", (error.Message)); }
        finally
        {
            _operation = null;
            _busy = false;
            SelectionPanel.IsEnabled = MigrationBackupPanel.IsEnabled = MigrationNextPanel.IsEnabled = true;
            ReplaceCompositeCheck.IsEnabled = ComponentList.IsEnabled = ModsButton.IsEnabled = true;
            CloseButton.Content = XCL2.App.Services.Loc.T("Str_Common_Close", "关闭");
            CloseButton.IsEnabled = true;
            OperationProgress.Visibility = Visibility.Collapsed;
            UpdateSummary();
        }
        // Re-evaluate current-version selection and the update/downgrade label after success.
        if (succeeded && _ready && _inventoryReady)
        {
            var resultMessage = StatusText.Text;
            await LoadBuildsAsync();
            StatusText.Text = resultMessage + "\n" + StatusText.Text;
        }
    }
}
