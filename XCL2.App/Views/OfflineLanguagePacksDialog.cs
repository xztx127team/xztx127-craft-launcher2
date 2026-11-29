using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal sealed class OfflineLanguagePacksDialog : OverlayDialogControl
{
    private readonly ConfigService _config;
    private readonly Dictionary<string, CheckBox> _options = new();
    private readonly HashSet<string> _installed = new(StringComparer.Ordinal);
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6) };
    private readonly StackPanel _list = new();
    private readonly Button _download = new() { Margin = new Thickness(0, 0, 6, 4), Padding = new Thickness(12, 6, 12, 6) };
    private readonly Button _import = new() { Margin = new Thickness(0, 0, 6, 4), Padding = new Thickness(10, 6, 10, 6) };
    private readonly Button _close = new() { Margin = new Thickness(0, 0, 0, 4), Padding = new Thickness(12, 6, 12, 6) };
    private CancellationTokenSource? _request;

    internal OfflineLanguagePacksDialog(ConfigService config, string? preselected = null)
    {
        _config = config;
        Width = 450;
        var shell = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var choices = new ScrollViewer { Content = _list, MaxHeight = 320, PanningMode = PanningMode.VerticalOnly,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        if (Application.Current.MainWindow is Window owner)
            OverlayViewportSizing.Observe(this, owner, size =>
            {
                Width = Math.Min(450, size.Width);
                MaxHeight = size.Height;
                var compact = size.Height < 340 || size.Width < 350;
                shell.VerticalScrollBarVisibility = compact ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
                choices.MaxHeight = compact ? Math.Clamp(size.Height * .4, 64, 180) : 320;
            });
        var content = new DockPanel { Margin = new Thickness(18) };
        var header = new StackPanel();
        header.Children.Add(new TextBlock { Text = Text("OfflinePacks"), FontSize = 20, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap });
        header.Children.Add(new TextBlock { Text = Text("BatchDownloadHint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 8) });
        DockPanel.SetDock(header, Dock.Top);
        content.Children.Add(header);

        var footer = new StackPanel();
        AutomationProperties.SetLiveSetting(_status, System.Windows.Automation.AutomationLiveSetting.Polite);
        footer.Children.Add(_status);
        var actions = new WrapPanel();
        var folder = new Button { Content = Text("OpenPacksFolder"), ToolTip = DownloadedLanguagePacks.ManualDirectoryPath,
            Margin = new Thickness(0, 0, 6, 4), Padding = new Thickness(8, 6, 8, 6) };
        folder.Click += (_, _) =>
        {
            try { ShellLocationService.OpenDirectory(Directory.CreateDirectory(DownloadedLanguagePacks.ManualDirectoryPath).FullName); }
            catch (Exception error)
            {
                ErrorPresenter.LogFallback("Open manual language folder", error);
                _status.Text = Text("ManualFolderFailed");
            }
        };
        _download.SetResourceReference(StyleProperty, "PrimaryButton");
        _download.Click += async (_, _) => await InstallAsync(null);
        _import.Content = Text("InstallFromZip");
        _import.Click += async (_, _) =>
        {
            if (_request != null) return;
            var picker = new Microsoft.Win32.OpenFileDialog { Title = Text("ChoosePackZip"),
                Filter = "ZIP (*.zip)|*.zip", CheckFileExists = true, Multiselect = false };
            if (picker.ShowDialog(Window.GetWindow(this)) == true) await InstallAsync(picker.FileName);
        };
        _close.Click += (_, _) =>
        {
            if (_request != null) _request.Cancel();
            else Close();
        };
        actions.Children.Add(_download);
        actions.Children.Add(_import);
        actions.Children.Add(folder);
        actions.Children.Add(_close);
        footer.Children.Add(actions);
        DockPanel.SetDock(footer, Dock.Bottom);
        content.Children.Add(footer);

        foreach (var language in LocalizationService.SupportedLanguages.Where(item => item.Downloadable))
        {
            var checkbox = new CheckBox { Margin = new Thickness(2, 4, 2, 4), Tag = language.NativeName };
            _options.Add(language.Code, checkbox);
            SetCaption(language.Code);
            checkbox.IsChecked = string.Equals(language.Code, preselected, StringComparison.Ordinal);
            checkbox.Checked += (_, _) => RefreshActions();
            checkbox.Unchecked += (_, _) => RefreshActions();
            _list.Children.Add(checkbox);
        }
        content.Children.Add(choices);
        shell.Content = content;
        Content = shell;
        OverlayClosed += (_, _) => _request?.Cancel();
        RefreshActions();
    }

    private static string Text(string key) => LocalizationService.GetString("Str_Lang_" + key);

    internal bool WasInstalled(string code) => _installed.Contains(code);

    private void SetCaption(string code)
    {
        var choice = _options[code];
        var caption = $"{choice.Tag} · {code}";
        if (DownloadedLanguagePacks.Exists(code)) caption += " · " + Text("PackReady");
        choice.Content = new TextBlock { Text = caption, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(choice, caption);
    }

    private void RefreshActions()
    {
        var count = _options.Values.Count(box => box.IsChecked == true);
        _download.IsEnabled = _import.IsEnabled = _request == null && count > 0;
        _download.Content = string.Format(Text("BatchChoice"), count);
        _close.Content = LocalizationService.GetString(_request == null ? "Str_Common_Close" : "Str_Common_Cancel");
    }

    private async Task InstallAsync(string? zipFile)
    {
        if (_request != null) return;
        var selection = _options.Where(item => item.Value.IsChecked == true).Select(item => item.Key).ToArray();
        if (selection.Length == 0) return;
        using var request = new CancellationTokenSource();
        _request = request;
        _list.IsEnabled = false;
        RefreshActions();
        var completed = new HashSet<string>(StringComparer.Ordinal);
        string current = selection[0];
        bool manual = zipFile != null;
        bool usingMirror = false;
        void UpdateProgress()
        {
            var count = string.Format(Text("BatchProgress"), completed.Count, selection.Length, _options[current].Tag);
            _status.Text = usingMirror ? Text("MirrorInstalling") + Environment.NewLine + count : count;
        }
        var progress = new Progress<(string Code, bool Ready)>(item =>
        {
            if (_request != request) return;
            current = item.Code;
            if (item.Ready)
            {
                completed.Add(current);
                _installed.Add(current);
                _options[current].IsChecked = false;
                SetCaption(current);
            }
            UpdateProgress();
        });
        try
        {
            if (zipFile != null)
            {
                if (!await ManualLanguagePackConsentDialog.ConfirmAsync(_config, request.Token)) return;
                await DownloadedLanguagePacks.InstallFromZipAsync(zipFile, selection, request.Token, progress);
            }
            else
            {
                manual = true;
                var adjacent = await ManualLanguagePackConsentDialog.InstallAdjacentAsync(_config, selection, request.Token, progress);
                if (adjacent == null) return;
                completed.UnionWith(adjacent);
                _installed.UnionWith(adjacent);
                manual = false;
                var remaining = selection.Where(code => !adjacent.Contains(code)).ToArray();
                if (remaining.Length > 0)
                {
                    var result = await LanguagePackDownloadDialog.InstallAsync(remaining,
                        () => _options[current].Tag?.ToString() ?? current, request.Token,
                        fromMirror => { usingMirror = fromMirror; UpdateProgress(); }, progress);
                    if (result != LanguagePackDownloadResult.Installed)
                    {
                        _status.Text = Text(result == LanguagePackDownloadResult.OpenedDownloadPage ? "ImportAfterDownload" : "BatchStopped");
                        return;
                    }
                }
            }
            completed.UnionWith(selection);
            _installed.UnionWith(selection);
            _status.Text = string.Format(Text("BatchDone"), selection.Length);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { _status.Text = Text("BatchStopped"); }
        catch (Exception error)
        {
            ErrorPresenter.LogFallback("Install selected offline languages", error);
            _status.Text = string.Format(Text(manual ? "ManualFailure" : "BatchFailure"), _options[current].Tag);
        }
        finally
        {
            _request = null;
            _list.IsEnabled = true;
            foreach (var code in completed)
            {
                _options[code].IsChecked = false;
                SetCaption(code);
            }
            var active = LocalizationService.CurrentLanguageCode;
            if (completed.Contains(active))
            {
                try { LocalizationService.ApplyForCurrentState(active); }
                catch (Exception error) { ErrorPresenter.LogFallback("Refresh current offline language", error); }
            }
            RefreshActions();
        }
    }
}
