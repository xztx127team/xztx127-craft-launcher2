using System.IO;
using System.Windows;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class InstalledVersionComponentsDialog
{
    private GameProcessInfo? _validationSession;
    private MigrationValidationIdentity? _validatedIdentity;
    private void RestoreMigrationContext()
    {
        var current=InstanceMigrationService.ListHistory(_root,_version.Id).FirstOrDefault(record=>record.IsCurrent && record.FilesVerified);
        if(current==null) { _lastMigration=null;_validatedIdentity=null;_validationSession=null;MigrateModsButton.IsEnabled=false;MigrationNextPanel.Visibility=Visibility.Collapsed;return; }
        _lastMigration=new InstanceMigrationResult(current.TransactionId,current.JournalDirectory,current.BackupDirectory,current.OriginalModsDirectory,current.RetainedFilesDirectory ?? "",true,current.GameplayVerified);
        MigrationNextPanel.Visibility=Visibility.Visible;BackupFolderButton.IsEnabled=true;
        // Revalidate the currently installed game before a new mod operation, even if an old session was healthy.
        _validatedIdentity=null;_validationSession=null;MigrateModsButton.IsEnabled=false;
    }
    internal static bool ConfirmNoBackup()
    {
        if(!MessageBoxDialog.ShowConfirm(XCL2.App.Services.Loc.T("Str_Legacy_952ca3012fc03cd0", "你选择不创建额外独立备份。事务救援副本会保留，但它与实例在同一存储位置，不能替代独立备份。仍要继续？"),XCL2.App.Services.Loc.T("Str_Legacy_157b841cf557ce59", "第一次确认：不创建实例和用户数据备份")))return false;
        return MessageBoxDialog.ShowConfirm(XCL2.App.Services.Loc.T("Str_Legacy_726a733d3af264c7", "再次确认：如果磁盘故障或救援文件被删除，可能无法恢复存档和配置。你已自行保留重要文件，并确认本次跳过额外独立备份？"),XCL2.App.Services.Loc.T("Str_Legacy_8afa0dea63ec7c97", "第二次确认：承担未备份风险"));
    }
    private void ChooseMigrationBackup_Click(object sender,RoutedEventArgs e)
    {
        if(_busy)return;var path=GlobalInstanceDefaultsEditor.ChooseFolder("选择实例和用户数据备份的父目录");
        if(path!=null) { MigrationBackupPath.Text=path;SkipBackupCheck.IsChecked=false; }
    }
    private void MigrationHistory_Click(object sender,RoutedEventArgs e)
    {
        if(_busy)return;
        var dialog=new InstanceMigrationHistoryDialog(_owner,_root,_version.Id,EnsureIdleAsync);dialog.ShowDialog();
        if(dialog.RolledBack) { Changed=true;CloseWith(true); }
    }
    private async void ValidateMigration_Click(object sender,RoutedEventArgs e) => await ValidateMigrationAsync();
    private async Task ValidateMigrationAsync(bool autoStart=false)
    {
        if(_busy||_lastMigration==null)return;
        _busy=true;MigrationNextPanel.IsEnabled=false;ApplyButton.IsEnabled=false;CloseButton.IsEnabled=false;
        _validatedIdentity=null;_validationSession=null;MigrateModsButton.IsEnabled=false;
        try
        {
            await EnsureIdleAsync();
            MigrationValidationIdentity before;
            using(ComponentsOperationLock.AcquireForLaunch(_root,_version.Id))before=CaptureValidationIdentity();
            var layout=InstanceDirectoryLayout.Resolve(_owner.ConfigService.Config,_root,_version.Id);
            var request=new MigrationValidationRequest(_root,_version.Id,layout.GameDirectory,layout.DirectoryFor("saves"),true,
                "此实例保留迁移记录，可从“迁移记录 / 回滚”恢复。记录目录："+_lastMigration.JournalDirectory);
            var result=await MigrationValidationDialog.ShowAsync(_owner,request,_owner.LaunchMigrationValidationAsync,_lifetime.Token,autoStart:autoStart);
            _validationSession=result.Session;
            var verified=result.Status==MigrationValidationStatus.Verified;
            if(verified)
            {
                // A launcher/CLI operation may have changed the instance before this session acquired its launch lease.
                using(ComponentsOperationLock.AcquireForLaunch(_root,_version.Id))RequireUnchangedIdentity(before);
                _validatedIdentity=before;
            }
            InstanceMigrationService.RecordVerification(_root,_version.Id,_lastMigration.TransactionId,verified,verified);
            MigrateModsButton.IsEnabled=verified && SupportsAutomaticModMigration;
            StatusText.Text=result.Message+(string.IsNullOrWhiteSpace(result.ReportPath)?"":XCL2.App.Services.Loc.F("Str_Legacy_57d4e2500fc7b1a4", "\n验证报告：{0}", (result.ReportPath)));
            if(verified && !SupportsAutomaticModMigration)StatusText.Text+=XCL2.App.Services.Loc.T("Str_Legacy_0aa34a8af0f3b234", "\n当前目标不支持自动模组匹配，原模组仍保留；可打开原模组副本手动处理。");
            if(verified && SupportsAutomaticModMigration && MessageBoxDialog.ShowConfirm(XCL2.App.Services.Loc.F("Str_Legacy_9f044fbd36e48496", "日志与人工测试均已确认正常。现在选择备份与未匹配模组保留目录，并预览可迁移的 Mod？{0}", ((result.KeepRunning?"\n执行 Mod 迁移前需要结束刚才的测试游戏。":""))),XCL2.App.Services.Loc.T("Str_Legacy_bf6453652b923adc", "下一步：迁移模组")))
            {
                // The modal workflow holds the busy guard while preparing the next stage.
                await OpenModMigrationAsync();
            }
        }
        catch(OperationCanceledException) { InvalidatePersistedVerification();StatusText.Text=XCL2.App.Services.Loc.T("Str_Legacy_3d35b11f865df0dc", "启动验证已取消。迁移恢复记录仍保留。"); }
        catch(Exception error) { InvalidatePersistedVerification();StatusText.Text=XCL2.App.Services.Loc.F("Str_Legacy_a19ceab8cb9b1765", "启动验证未完成：{0}", (error.Message)); }
        finally { _busy=false;MigrationNextPanel.IsEnabled=true;CloseButton.IsEnabled=true;UpdateSummary(); }
    }
    private bool SupportsAutomaticModMigration => !string.IsNullOrWhiteSpace(_version.ModLoaderVersion) &&
        ModMigrationCompatibility.NormalizeLoader(_version.ModLoader ?? "") is "fabric" or "forge" or "neoforge" or "quilt";
    private void OpenOriginalMods_Click(object sender,RoutedEventArgs e)
    {
        if(_lastMigration==null)return;
        try
        {
            ArchiveImportSafety.CheckLinks(_lastMigration.OriginalModsDirectory);
            if(!Directory.Exists(_lastMigration.OriginalModsDirectory)) { StatusText.Text=XCL2.App.Services.Loc.T("Str_Legacy_d570d537b0c8b30e", "这次迁移前没有 mods 目录。");return; }
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_lastMigration.OriginalModsDirectory) { UseShellExecute=true });
        }
        catch(Exception error) { StatusText.Text=XCL2.App.Services.Loc.F("Str_Legacy_8f69c6f20e843f07", "无法打开原模组副本：{0}", (error.Message)); }
    }
    private async void MigrateMods_Click(object sender,RoutedEventArgs e)
    {
        if(_busy||!MigrateModsButton.IsEnabled)return;
        _busy=true;
        try { await OpenModMigrationAsync(); }
        catch(Exception error) { if(_validatedIdentity==null)InvalidatePersistedVerification();StatusText.Text=XCL2.App.Services.Loc.F("Str_Legacy_796c5cd32728d498", "模组迁移未完成：{0}", (error.Message)); }
        finally { _busy=false;UpdateSummary(); }
    }
    private async Task OpenModMigrationAsync()
    {
        if(_lastMigration==null)return;
        RequireHealthyValidationSession();
        if(_validationSession is { HasExited:false } session)
        {
            if(!MessageBoxDialog.ShowConfirm(XCL2.App.Services.Loc.T("Str_Legacy_517b39dd24d1b1fb", "请先在测试世界保存进度。现在结束这次测试游戏并继续 Mod 迁移？选择取消可保留游戏，稍后再迁移。"),XCL2.App.Services.Loc.T("Str_Legacy_2e30296bcdd61126", "结束测试后迁移模组")))return;
            if(!await session.CloseAsync())throw new InvalidOperationException(XCL2.App.Services.Loc.F("Str_Legacy_c333aa0067933cc9", "测试游戏仍在运行，请在游戏内退出后重试。{0}", (session.CloseError)));
        }
        if(_validationSession is { HasExited:true } ended)await ended.WaitForOutputDrainAsync(TimeSpan.FromSeconds(2));
        RequireHealthyValidationSession();
        await EnsureIdleAsync();
        var mods=InstanceDirectoryLayout.Resolve(_owner.ConfigService.Config,_root,_version.Id).DirectoryFor("mods");
        string? validatedJava=null;
        try { validatedJava=_validationSession?.DetachedProcess?.StartInfo.FileName; } catch(InvalidOperationException) { }
        var dialog=new ModMigrationDialog(_owner,_lastMigration.OriginalModsDirectory,mods,
            _version.McVersion ?? _version.Id,_version.ModLoader ?? "Vanilla",_version.ModLoaderVersion ?? "",EnsureModMigrationCurrentAsync,
            validatedJava,_validationSession?.GetOutputSnapshot(),()=>ComponentsOperationLock.AcquireForMigration(_root,_version.Id));
        dialog.ShowDialog();
        if(_validatedIdentity==null)InvalidatePersistedVerification();
        if(dialog.Applied)
        {
            _validatedIdentity=null;MigrateModsButton.IsEnabled=false;
            StatusText.Text=XCL2.App.Services.Loc.T("Str_Legacy_fedfca2542786cd5", "兼容模组已迁移；未匹配项已另行保留。请重新启动测试，恢复记录继续保留。");
            try { InstanceMigrationService.RecordVerification(_root,_version.Id,_lastMigration.TransactionId,false,false); }
            catch(Exception error) { StatusText.Text+=XCL2.App.Services.Loc.F("Str_Legacy_e7130c32670154e7", "\n模组已改变，但新的待验证标记未能保存：{0}", (error.Message)); }
        }
    }
    private MigrationValidationIdentity CaptureValidationIdentity()
    {
        if(_lastMigration==null)throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_51dda793164d0f90", "没有可继续的迁移记录，请重新打开实例迁移。"));
        var current=InstanceMigrationService.ListHistory(_root,_version.Id).FirstOrDefault(record=>record.IsCurrent && record.FilesVerified);
        if(current==null||current.TransactionId!=_lastMigration.TransactionId)
            throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_f5719b30b1d2be45", "当前实例已被其他迁移或回滚替换，请关闭此窗口并重新验证。"));
        var profiles=InstalledComponentInventory.ReadProfiles(_root,_version.Id);
        var actual=VersionInfoResolver.Resolve(ComponentProfileTransaction.VersionDirectory(_root,_version.Id),_version.Id,null);
        if(!string.Equals(actual.McVersion,_version.McVersion,StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(actual.ModLoader ?? "Vanilla",_version.ModLoader ?? "Vanilla",StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(actual.ModLoaderVersion ?? "",_version.ModLoaderVersion ?? "",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_f52fe9f52d213a98", "实际 Minecraft 或加载器信息已不同于本窗口，请关闭并重新打开实例迁移，再进行验证。"));
        var mods=InstanceDirectoryLayout.Resolve(_owner.ConfigService.Config,_root,_version.Id).DirectoryFor("mods");
        return MigrationValidationIdentity.Create(profiles.Select(profile=>profile.ToJsonString()),current.TransactionId,mods);
    }
    private void RequireUnchangedIdentity(MigrationValidationIdentity expected)
    {
        if(!expected.Matches(CaptureValidationIdentity()))
            throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_246ba9c8d0d600f7", "实例的 Minecraft/加载器描述、迁移记录或模组目录已改变；本次验证与模组计划失效，请重新验证并预览。"));
    }
    private async Task EnsureModMigrationCurrentAsync()
    {
        await EnsureIdleAsync();
        RequireHealthyValidationSession();
    }
    private void InvalidatePersistedVerification()
    {
        _validatedIdentity=null;MigrateModsButton.IsEnabled=false;
        if(_lastMigration==null)return;
        try
        {
            if(InstanceMigrationService.ListHistory(_root,_version.Id).Any(record=>record.IsCurrent&&record.TransactionId==_lastMigration.TransactionId))
                InstanceMigrationService.RecordVerification(_root,_version.Id,_lastMigration.TransactionId,false,false);
        }
        catch(Exception error) { ErrorPresenter.LogFallback("未能保存已失效的迁移验证标记",error); }
    }
    private void RequireHealthyValidationSession()
    {
        if(_validationSession==null||_validatedIdentity==null)throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_f4ed96fcfe6299e7", "请先完成本次启动验证，再迁移模组。"));
        try { RequireUnchangedIdentity(_validatedIdentity); }
        catch { _validatedIdentity=null;MigrateModsButton.IsEnabled=false;throw; }
        var evidence=new MigrationValidationEvidence();
        foreach(var line in _validationSession.GetOutputSnapshot().Split('\n'))evidence.ObserveOutput(line);
        var failure=evidence.Failure;
        if(_validationSession.HasExited&&!_validationSession.UserRequestedClose&&_validationSession.ExitCode!=0)
            failure??="测试游戏在确认后异常退出，不能继续使用先前的正常结论。";
        if(failure==null)return;
        _validatedIdentity=null;MigrateModsButton.IsEnabled=false;
        // The caller can hold an exclusive mutation lease; persist invalidation only after that lease is released.
        throw new InvalidOperationException(XCL2.App.Services.Loc.F("Str_Legacy_faad2cda284e0b79", "{0}请先查看报告、修复或回滚，再重新验证。", (failure)));
    }
}
