using System.Collections.ObjectModel;
using System.Windows;
using XCL2.App.Services;
using XCL2.App.Services.Preview;
using XCL2.Preview;

namespace XCL2.App.Views;

public partial class PreviewWorkspacePage
{
    private sealed record LibraryFilter(PreviewLibraryQuery Index, string Query, string? Loader,
        bool Descending, bool InstalledOnly, string[] HiddenKeys);
    private sealed record LibraryView(PreviewInstance[] Matches, int PageIndex, string? SelectedRoot,
        string? SelectedVersion, bool Restricted, string Language, string? ScanStatus, bool Filtered, bool Descending);

    private string[] _hiddenKeySnapshot = [];
    private CancellationTokenSource? _filterCancellation;
    private LibraryFilter? _pendingFilter, _completedFilter;
    private PreviewInstance[] _matches = [];
    private LibraryView? _publishedView;
    private int LastLibraryPage => _matches.Length == 0 ? 0 : (_matches.Length - 1) / PageSize;

    private void CancelLibraryFilter()
    {
        _filterCancellation?.Cancel();
        _filterCancellation = null;
        _pendingFilter = null;
    }

    private void RenderRows()
    {
        if (!IsLoaded || _resettingFilters) return;
        var hidden = _owner.ConfigService.Config.HiddenInstanceKeys;
        if (!_hiddenKeySnapshot.SequenceEqual(hidden, StringComparer.OrdinalIgnoreCase))
            _hiddenKeySnapshot = hidden.ToArray();
        var filter = new LibraryFilter(_library, Search.Text.Trim(), Loader.SelectedIndex > 0 ? Loader.SelectedItem as string : null,
            Sort.SelectedIndex == 1, InstalledOnly.IsChecked == true, _hiddenKeySnapshot);

        if (filter == _pendingFilter) return;
        CancelLibraryFilter();
        if (filter == _completedFilter)
        {
            PublishRows(filter);
            return;
        }
        if (ReferenceEquals(_library, PreviewLibraryQuery.Empty))
        {
            _completedFilter = filter;
            _matches = [];
            PublishRows(filter);
            return;
        }
        var cancellation = new CancellationTokenSource();
        _filterCancellation = cancellation;
        _pendingFilter = filter;
        LibraryPager.IsEnabled = false;
        _ = FilterLibraryAsync(filter, cancellation);
    }

    private async Task FilterLibraryAsync(LibraryFilter filter, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            var matches = await Task.Run(() => filter.Index.Filter(filter.Query, filter.Loader,
                filter.Descending, filter.InstalledOnly, filter.HiddenKeys, token), token);
            if (token.IsCancellationRequested || !IsLoaded || !ReferenceEquals(_filterCancellation, cancellation)) return;
            _completedFilter = filter;
            _matches = matches;
            PublishRows(filter);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && IsLoaded)
            {
                ShowMessage(Loc.F("Str_Legacy_279ff08fae703ba5", "读取失败：{0}", ex.Message));
                ErrorPresenter.LogFallback("筛选预览实例库", ex);
            }
        }
        finally
        {
            if (ReferenceEquals(_filterCancellation, cancellation))
            {
                _filterCancellation = null;
                _pendingFilter = null;
            }
            cancellation.Dispose();
        }
    }

    private void PublishRows(LibraryFilter filter)
    {
        var config = _owner.ConfigService.Config;
        bool filteredView = filter.Query.Length != 0 || filter.Loader != null || filter.InstalledOnly;
        _pageIndex = Math.Clamp(_pageIndex, 0, LastLibraryPage);
        var view = new LibraryView(_matches, _pageIndex, config.SelectedFolderPath,
            config.SelectedVersionId, config.RestrictedMode, LocalizationService.CurrentLanguageCode, _scanStatus,
            filteredView, filter.Descending);
        LibraryPager.IsEnabled = true;
        if (_publishedView == view) return;
        var offset = _pageIndex * PageSize;
        var count = Math.Min(PageSize, _matches.Length - offset);
        ResetFilters.Visibility = filteredView || filter.Descending ? Visibility.Visible : Visibility.Collapsed;
        PreviewInstance Project(PreviewInstance item)
        {
            var selected = string.Equals(view.SelectedRoot, item.Root, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(view.SelectedVersion, item.Name, StringComparison.OrdinalIgnoreCase);
            return item with { Selected = selected, ActionEnabled = !item.HealthUnknown && (item.Installed || !view.Restricted) };
        }

        if (_publishedView == null || _publishedView.Matches != view.Matches || _publishedView.PageIndex != _pageIndex ||
            Rows.ItemsSource is not ObservableCollection<PreviewInstance> visible)
        {
            var page = new ArraySegment<PreviewInstance>(_matches, offset, count);
            Rows.ItemsSource = new ObservableCollection<PreviewInstance>(page.Select(Project));
        }
        else if (_publishedView.Restricted != view.Restricted || _publishedView.SelectedRoot != view.SelectedRoot ||
                 _publishedView.SelectedVersion != view.SelectedVersion)
        {
            for (var i = 0; i < count; i++)
            {
                var updated = Project(_matches[offset + i]);
                if (updated != visible[i]) visible[i] = updated;
            }
        }
        Count.Text = Loc.F("Str_Preview_LibraryCount", "{0} 个实例 · 已显示 {1}", _matches.Length, count);
        PageNumber.Text = Loc.F("Str_Legacy_66095d58b8934505", "第 {0} 页 / 共 {1} 页", _pageIndex + 1, LastLibraryPage + 1);
        PreviousPage.IsEnabled = _pageIndex > 0;
        NextPage.IsEnabled = _pageIndex < LastLibraryPage;
        LibraryPager.Visibility = LastLibraryPage > 0 ? Visibility.Visible : Visibility.Collapsed;
        _publishedView = view;

        ShowMessage(_scanStatus ?? (_matches.Length > 0 ? null : filteredView
            ? Loc.T("Str_Preview_NoMatches", "没有匹配的实例，请更换筛选条件。")
            : Loc.T("Str_Preview_NoInstances", "还没有实例。可以创建实例或添加已有游戏目录。")));
    }
}
