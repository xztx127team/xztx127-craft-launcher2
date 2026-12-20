using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class DownloadCenterPage
{
    private void InitializeWorkers()
    {
        bool syncing = false;
        WorkerLimit.ItemsSource = Enumerable.Range(1,64);
        var refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        void Update()
        {
            var limit = DownloadWorkers.Limit;
            if (!Equals(WorkerLimit.SelectedItem,limit))
            {
                syncing = true; WorkerLimit.SelectedItem = limit; syncing = false;
            }
            WorkerUsage.Text = $"使用中 {DownloadWorkers.Active}  /  选择 {limit}";
        }
        WorkerLimit.SelectionChanged += (_,_) => {
            if (syncing || WorkerLimit.SelectedItem is not int value) return;
            var cfg = _owner.ConfigService.Config;
            var old = (cfg.EnableMultiThreadDownload,cfg.MaxDownloadThreads);
            cfg.EnableMultiThreadDownload = value > 1;
            cfg.MaxDownloadThreads = value;
            try { _owner.ConfigService.Save(); DownloadWorkers.Refresh(); }
            catch (Exception error)
            {
                (cfg.EnableMultiThreadDownload,cfg.MaxDownloadThreads) = old;
                ToastService.ShowWarning("线程设置保存失败，" + error.Message);
            }
            Update();
        };
        refresh.Tick += (_,_) => Update();
        Loaded += (_,_) => { Update(); refresh.Start(); };
        Unloaded += (_,_) => refresh.Stop();
    }

    private bool WikiOnly => (ModSourceCombo.SelectedItem as ComboBoxItem)?.Tag as string == "mcmod";
    private async Task SearchWikiAsync(bool commit)
    {
        _continuousMods.Invalidate();
        var revision = ++_modSearchSeq;
        using var search = BeginSearch(ref _modSearchCancellation);
        var token = search.Token;
        _pendingSearchScopes.Remove("mods");
        if (commit) CommitExperienceSearch(ModSearchBox);
        string query = ModSearchBox.Text.Trim();
        WikiRows.ItemsSource = null;
        _mcModHits.Clear();
        WikiWeb.IsEnabled = query.Length != 0;
        WikiStatus.Text = query.Length == 0 ? "输入模组中文名、英文名或简称，搜索 MC 百科。" : "正在搜索 MC 百科…";
        if (query.Length == 0) return;
        try
        {
            var rows = await McModService.SearchDetailedAsync(query,token);
            if (revision != _modSearchSeq || !WikiOnly || token.IsCancellationRequested) return;
            WikiRows.ItemsSource = rows;
            foreach(var row in rows) _mcModHits.Add(row);
            WikiStatus.Text = rows.Count == 0 ? "没有找到模组，可换个关键词或打开站内搜索。" : $"MC 百科 · {rows.Count} 个模组，点击查看详情和作者提供的下载地址。";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (revision == _modSearchSeq && WikiOnly)
                WikiStatus.Text = "百科暂时无法加载，可使用站内搜索或点击搜索重试。" + error.Message;
        }
    }

    private void WikiWeb_Click(object sender, RoutedEventArgs e)
    {
        string query = ModSearchBox.Text.Trim();
        if (query.Length > 0) ExternalLinkService.OpenInBrowser(McModService.SearchUri(query));
    }
}
