using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>地图文件选择弹窗：展示某个 CurseForge 地图下所有可下载文件，选中后下载并解压到 saves/。
/// 迁移记录：原来是独立 Window（CurseForgeMapPickerWindow），现在改成 Overlay 弹窗。</summary>
public partial class CurseForgeMapPickerDialog : OverlayDialogControl
{
    private readonly CurseForgeService _svc;
    private readonly string _minecraftDir;
    private readonly ObservableCollection<MapFileDisplayItem> _files = new();

    public CurseForgeMapPickerDialog(CurseForgeService svc, string minecraftDir, string mapName, List<CurseForgeFile> files)
    {
        _svc = svc;
        _minecraftDir = minecraftDir;
        InitializeComponent();

        TitleText.Text = XCL2.App.Services.Loc.F("Str_Legacy_1368f422f9f1cd66", "「{0}」的可下载文件", (mapName));
        FileListBox.ItemsSource = _files;
        foreach (var f in files) _files.Add(new MapFileDisplayItem(f));
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not MapFileDisplayItem item) return;

        var progressWin = new ProgressDialog(XCL2.App.Services.Loc.F("Str_Legacy_5b020b39a0a6f3aa", "正在下载 {0} ...", (item.File.FileName)));
        progressWin.Show();
        try
        {
            var progress = new Progress<string>(msg => progressWin.Progress.Report(new ProgressInfo(Loc.T("Str_Cs_Downloading", "下载中"), 0, 1, msg)));
            var path = await _svc.DownloadMapAsync(_minecraftDir, item.File, progress);
            MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_4ae976f243fb33c3", "地图已安装到：\n{0}\n\n启动游戏后应该能在存档列表看到。", (path)), XCL2.App.Services.Loc.T("Str_Status_Success", "成功"));
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowDownloadFailure(Loc.T("Str_Cs_Download_Failed_This_Is_Usually_A_Networ", "下载失败，可能是网络连接问题或下载源暂时不可用，请检查网络后重试。"), XCL2.App.Services.Loc.F("Str_Legacy_d60382a53cf6620c", "[下载失败] {0}", (ex)), XCL2.App.Services.Loc.T("Str_Cs_Download_Failed", "下载失败"));
        }
        finally
        {
            progressWin.Close();
        }
    }
}

public class MapFileDisplayItem
{
    public CurseForgeFile File { get; }
    public string DisplayName => string.IsNullOrEmpty(File.DisplayName) ? File.FileName : File.DisplayName;
    public string FileName => File.FileName;
    public string GameVersionsText => string.Join(", ", File.GameVersions.Take(6)) + (File.GameVersions.Count > 6 ? " ..." : "");

    public MapFileDisplayItem(CurseForgeFile file) => File = file;
}
