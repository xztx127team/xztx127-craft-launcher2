using System.Windows;
using System.Windows.Input;
using System.Windows.Markup;
using System.Globalization;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>
/// 启动器界面语言选择弹窗。点击某一行立即切换并保存，再在应用内询问是否重启以刷新缓存的界面文本。
///
/// 打开入口：首页顶部按钮条最左边的"🌐 语言"按钮（见 HomePage.xaml 的
/// LanguageEntryButton），以及「设置」页"启动器界面语言"区块里的按钮，两处打开的是
/// 同一个弹窗、共享同一份切换逻辑，不是各自独立实现。
///
/// 迁移记录：原来是独立 Window（LanguageSelectWindow），现在改成挂在 MainWindow
/// Overlay 层里的 UserControl（继承 OverlayDialogControl，见 IOverlayDialog.cs）。
/// 原来"DialogResult = true; Close();"两行，现在统一改成调用基类的
/// CloseWith(true/false)。
/// </summary>
public partial class LanguageSelectDialog : OverlayDialogControl, IOverlayDialogDismissGuard
{
    /// <summary>列表项的展示模型：NativeName 用于显示，IsCurrentVisibility 控制勾选图标的显隐。</summary>
    public sealed class LanguageItemViewModel
    {
        public required string Code { get; init; }
        public required string NativeName { get; init; }
        public Visibility IsCurrentVisibility { get; init; }
        public Visibility BetaBadgeVisibility { get; init; }
        public string? PackStatus { get; init; }
        public Visibility PackStatusVisibility { get; init; }
        public required string AccessibleDescription { get; init; }
        public FlowDirection NameDirection { get; init; }
        public required XmlLanguage NameLanguage { get; init; }
    }

    private readonly ConfigService _configService;
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _applyingLanguage;
    private CancellationTokenSource? _packRequest;
    private readonly CancellationTokenSource _listLifetime = new();
    private HashSet<string>? _installedPacks;
    private int _packStatusGeneration;

    public LanguageSelectDialog(ConfigService configService)
    {
        _configService = configService;
        InitializeComponent();
        if (Application.Current.MainWindow is Window owner)
            OverlayViewportSizing.Observe(this, owner, size =>
            {
                Width = Math.Min(420, size.Width);
                MaxHeight = size.Height;
            });
        OverlayClosed += (_, _) =>
        {
            _packRequest?.Cancel();
            _listLifetime.Cancel();
            _listLifetime.Dispose();
            _packStatusGeneration++;
            _closed.TrySetResult();
        };

        RefreshLanguageList();
        Loaded += async (_, _) => await RefreshPackStatusAsync();
    }

    private async Task RefreshPackStatusAsync()
    {
        if (_closed.Task.IsCompleted) return;
        var generation = ++_packStatusGeneration;
        var token = _listLifetime.Token;
        var codes = LocalizationService.SupportedLanguages.Where(language => language.Downloadable)
            .Select(language => language.Code).ToArray();
        try
        {
            var installed = await Task.Run(() =>
            {
                var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var code in codes)
                {
                    token.ThrowIfCancellationRequested();
                    if (DownloadedLanguagePacks.Exists(code)) result.Add(code);
                }
                return result;
            }, token);
            if (generation != _packStatusGeneration || _closed.Task.IsCompleted) return;
            _installedPacks = installed;
            RefreshLanguageList();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { ErrorPresenter.LogFallback("Read local language pack availability", ex); }
    }

    private void RefreshLanguageList()
    {
        if (LanguageList == null || LanguageSearchBox == null || LanguageCountText == null) return;
        var current = LocalizationService.CurrentLanguageCode;
        var query = LanguageSearchBox.Text?.Trim() ?? "";
        var options = LocalizationService.SupportedLanguages
            .Where(language => LanguageSearch.Matches(language.Code, language.NativeName, query)
                || (language.IsOnlineBeta && (LocalizationService.GetString("Str_Lang_OnlineBetaLabel").Contains(query, StringComparison.OrdinalIgnoreCase)
                    || "测试版".Contains(query, StringComparison.OrdinalIgnoreCase)
                    || "beta".Contains(query, StringComparison.OrdinalIgnoreCase)) && query.Length > 0))
            .ToArray();
        LanguageList.ItemsSource = options.Select(language =>
        {
            var status = language.Downloadable
                ? _installedPacks == null ? "…" : LocalizationService.GetString(_installedPacks.Contains(language.Code)
                    && !(language.Code == current && LocalizationService.CurrentPackMissing)
                    ? "Str_Lang_PackReady" : "Str_Common_Download")
                : null;
            return new LanguageItemViewModel
            {
                Code = language.Code,
                NativeName = language.NativeName,
                NameLanguage = XmlLanguage.GetLanguage(language.CultureTag),
                IsCurrentVisibility = language.Code == current ? Visibility.Visible : Visibility.Collapsed,
                AccessibleDescription = string.Join(" · ", new[] { language.Code, status ??
                    (language.IsOnlineBeta ? LocalizationService.GetString("Str_Lang_OnlineBetaLabel") : null) }
                    .Where(text => text != null)),
                PackStatus = status,
                PackStatusVisibility = language.Downloadable ? Visibility.Visible : Visibility.Collapsed,
                BetaBadgeVisibility = language.IsOnlineBeta ? Visibility.Visible : Visibility.Collapsed,
                NameDirection = IsRightToLeft(language.Code) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight
            };
        }).ToArray();
        EmptySearch.Visibility = options.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearSearchButton.IsEnabled = !_applyingLanguage && !string.IsNullOrEmpty(LanguageSearchBox.Text);
        LanguageCountText.Text = $"{options.Length} / {LocalizationService.SupportedLanguages.Length}";
    }

    private static bool IsRightToLeft(string code)
    {
        try { return CultureInfo.GetCultureInfo(code).TextInfo.IsRightToLeft; }
        catch (CultureNotFoundException) { return false; }
    }

    private void LanguageSearch_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        RefreshLanguageList();
        if (LanguageList?.Items.Count > 0) LanguageList.ScrollIntoView(LanguageList.Items[0]);
    }
    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        LanguageSearchBox.Clear();
        LanguageSearchBox.Focus();
    }

    private async void LanguageSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || LanguageList.Items.Count == 0) return;
        if (e.Key == Key.Down)
            e.Handled = LanguageList.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        else if (e.Key == Key.Enter && LanguageList.Items.Count == 1 &&
            LanguageList.Items[0] is LanguageItemViewModel match)
        {
            e.Handled = true;
            await SelectLanguageAsync(match.Code);
        }
    }

    private async void LanguageItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string code }) await SelectLanguageAsync(code);
    }

    private async void ManagePacks_Click(object sender, RoutedEventArgs e)
    {
        if (_applyingLanguage) return;
        ManagePacks.IsEnabled = false;
        try { await OverlayDialogService.ShowModalAsync(new OfflineLanguagePacksDialog(_configService)); }
        finally
        {
            ManagePacks.IsEnabled = true;
            await RefreshPackStatusAsync();
        }
    }

    private async void TranslationProviders_Click(object sender, RoutedEventArgs e)
    {
        if (_applyingLanguage || _closed.Task.IsCompleted) return;
        TranslationProvidersButton.IsEnabled = false;
        try { await OverlayDialogService.ShowModalAsync(new OnlineTranslationProvidersDialog(), forceVisible: true); }
        finally { TranslationProvidersButton.IsEnabled = true; }
    }

    private async Task SelectLanguageAsync(string code)
    {
        if (_applyingLanguage || _closed.Task.IsCompleted || !OverlayDialogService.IsOpen(this)) return;
        var language = LocalizationService.SupportedLanguages.FirstOrDefault(item => item.Code == code);
        if (language == null) return;
        bool current = string.Equals(code, _configService.Config.LauncherLanguage, StringComparison.OrdinalIgnoreCase)
            && string.Equals(code, LocalizationService.CurrentLanguageCode, StringComparison.OrdinalIgnoreCase);
        if (current && !language.IsOnlineBeta && !language.Downloadable)
        {
            CloseWith(false);
            return;
        }
        _applyingLanguage = true;
        TranslationProvidersButton.IsEnabled = false;
        ManagePacks.IsEnabled = false;
        LanguageList.IsEnabled = false;
        LanguageSearchBox.IsEnabled = false;
        ClearSearchButton.IsEnabled = false;
        CancelBtn.IsEnabled = false;
        var previousCode = _configService.Config.LauncherLanguage;
        var previousBetaConsent = _configService.Config.BetaOnlineTranslationConsentCode;
        var saved = false;
        try
        {
            if (language.Downloadable)
            {
                using var request = new CancellationTokenSource();
                _packRequest = request;
                CancelBtn.IsEnabled = true;
                DownloadStatus.Text = string.Format(LocalizationService.GetString("Str_Lang_PackPreparing"), language.NativeName);
                DownloadPanel.Visibility = Visibility.Visible;
                bool preparingManual = true;
                try
                {
                    var manual = await ManualLanguagePackConsentDialog.InstallAdjacentAsync(_configService, new[] { code }, request.Token);
                    if (manual == null || _closed.Task.IsCompleted) return;
                    preparingManual = false;
                    if (!manual.Contains(code))
                    {
                        if (current && !LocalizationService.CurrentPackMissing && DownloadedLanguagePacks.Exists(code))
                        {
                            CloseWith(false);
                            return;
                        }
                        var result = await LanguagePackDownloadDialog.InstallAsync(
                            new[] { code }, () => language.NativeName, request.Token, fromMirror =>
                                DownloadStatus.Text = fromMirror ? LocalizationService.GetString("Str_Lang_MirrorInstalling")
                                    : string.Format(LocalizationService.GetString("Str_Lang_PackPreparing"), language.NativeName));
                        if (result == LanguagePackDownloadResult.OpenedDownloadPage && !_closed.Task.IsCompleted)
                        {
                            var manager = new OfflineLanguagePacksDialog(_configService, code);
                            await OverlayDialogService.ShowModalAsync(manager);
                            if (!manager.WasInstalled(code)) return;
                        }
                        else if (result != LanguagePackDownloadResult.Installed) return;
                    }
                    if (request.IsCancellationRequested || _closed.Task.IsCompleted) return;
                }
                catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    ErrorPresenter.LogFallback($"Install offline language pack ({code})", ex);
                    if (!_closed.Task.IsCompleted)
                    {
                        var message = preparingManual
                            ? string.Format(LocalizationService.GetString("Str_Lang_ManualFailure"), language.NativeName)
                            : LocalizationService.GetString("Str_Lang_PackUnavailable");
                        await MessageBoxDialog.ShowWarningAsync(message, language.NativeName);
                    }
                    return;
                }
                finally
                {
                    _packRequest = null;
                    CancelBtn.IsEnabled = false;
                    DownloadPanel.Visibility = Visibility.Collapsed;
                }
            }
            if (language.IsOnlineBeta)
            {
                // Each new beta locale prompts for a deliberate Yes/No choice. On Yes,
                // saving the locale + its agreement automatically starts translation
                // in LocalizationService.ApplyForCurrentState (no separate toggle).
                // A No or host-close leaves the current locale/translation untouched.
                if (!current || !LocalizationService.CanRequestOnlineBeta(code, previousBetaConsent) ||
                    !OnlineBetaLanguageNoticeDialog.HasEnabledCandidate(language))
                {
                    var consent = await OverlayDialogService.ShowModalAsync(
                        new OnlineBetaLanguageNoticeDialog(language),
                        dismissOnBackgroundClick: false, dismissOnEsc: false);
                    if (consent != true || _closed.Task.IsCompleted) return;
                }
                var reachable = await OverlayDialogService.ShowModalAsync(
                    new OnlineBetaLanguageProbeDialog(language),
                    dismissOnBackgroundClick: false, dismissOnEsc: true);
                if (reachable != true || _closed.Task.IsCompleted) return;
            }
            // This records the agreement for the selected beta only. Ordinary
            // bundled languages keep their existing non-beta translation path.
            _configService.Config.BetaOnlineTranslationConsentCode = language.IsOnlineBeta ? code : "";
            _configService.Config.LauncherLanguage = code;
            _configService.Save();
            saved = true;
            // A view refresh failure must not undo a successfully persisted choice.
            // Restart still applies it to every page, which is the purpose of this prompt.
            try { await LocalizationService.ApplyForCurrentStateAsync(code); }
            catch (Exception ex) { ErrorPresenter.LogFallback("Apply saved language before restart", ex); }
            if (current) { CloseWith(true); return; }
            var restart = await OverlayDialogService.ShowModalAsync(new LanguageRestartDialog(language.NativeName));
            if (_closed.Task.IsCompleted) return; // The host may have closed while the child prompt was open.
            CloseWith(true);
            await _closed.Task; // Do not overlap this exit animation with the close/save confirmation stack.
            if (restart == true && Application.Current.MainWindow is MainWindow owner)
                await owner.RestartLauncherForLanguageAsync();
        }
        catch (Exception ex)
        {
            ErrorPresenter.LogFallback("Language selection failed", ex);
            if (!saved)
            {
                _configService.Config.LauncherLanguage = previousCode;
                _configService.Config.BetaOnlineTranslationConsentCode = previousBetaConsent;
            }
            if (!_closed.Task.IsCompleted)
                await MessageBoxDialog.ShowWarningAsync(LocalizationService.GetString(saved ? "Str_Lang_RestartFailed" : "Str_Cs_Save_Failed"),
                    LocalizationService.GetString("Str_Lang_RestartTitle"));
        }
        finally
        {
            _applyingLanguage = false;
            TranslationProvidersButton.IsEnabled = true;
            ManagePacks.IsEnabled = true;
            LanguageList.IsEnabled = true;
            LanguageSearchBox.IsEnabled = true;
            CancelBtn.IsEnabled = true;
            if (!_closed.Task.IsCompleted) await RefreshPackStatusAsync();
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        RequestDismiss();
    }

    public void RequestDismiss()
    {
        if (_packRequest is { } request)
        {
            request.Cancel();
            CloseWith(false);
        }
        else if (!_applyingLanguage) CloseWith(false);
    }
}
