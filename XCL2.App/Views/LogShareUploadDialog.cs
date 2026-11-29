using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>One explicit, reviewable upload. Closing the dialog cancels a pending request.</summary>
public sealed class LogShareUploadDialog : OverlayDialogControl
{
    private readonly List<(CheckBox Check, DiagnosticExportEntry Entry)> _entries = new();
    private readonly TextBox _preview = new() { IsReadOnly = true, AcceptsReturn = true,
        TextWrapping = TextWrapping.NoWrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 100, FontSize = 12 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private readonly CancellationTokenSource _cancellation = new();
    private bool _closed;
    private LogShareReceipt? _receipt;

    private LogShareUploadDialog(IReadOnlyList<DiagnosticExportEntry> prepared, string title, Action<IReadOnlyList<DiagnosticExportEntry>>? onUploaded)
    {
        MinWidth = 360; MaxWidth = 800;
        MaxHeight = Math.Max(300, Math.Min(680, (Application.Current.MainWindow?.ActualHeight ?? 780) - 90));
        OverlayClosed += (_, _) => { _closed = true; _cancellation.Cancel(); };
        var root = new Grid { Margin = new Thickness(20) };
        for (var i = 0; i < 6; i++) root.RowDefinitions.Add(new() { Height = i == 2 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        var heading = new StackPanel();
        heading.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_391a90199f96307e", "上传崩溃日志至 LogShare.CN"), FontSize = 18, FontWeight = FontWeights.Bold });
        heading.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_e5a11fc605ec80ac", "上传后会生成可分享的公开链接。请检查以下已脱敏内容，取消不需要的日志；自动脱敏不能识别全部个人信息。仅在点击上传后发送。"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 10) });
        root.Children.Add(heading);
        var options = new WrapPanel();
        foreach (var entry in prepared)
        {
            var check = new CheckBox { Content = entry.Title, IsChecked = true, Margin = new Thickness(0, 0, 12, 8), MaxWidth = 300, ToolTip = entry.Title };
            check.Checked += (_, _) => UpdatePreview(); check.Unchecked += (_, _) => UpdatePreview();
            _entries.Add((check, entry)); options.Children.Add(check);
        }
        var optionScroll = new ScrollViewer { Content = options, MaxHeight = 90, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(optionScroll, 1); root.Children.Add(optionScroll);
        _preview.SetResourceReference(Control.BackgroundProperty, "SideBrush");
        _preview.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        Grid.SetRow(_preview, 2); root.Children.Add(_preview);
        var terms = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        AddLink(terms, XCL2.App.Services.Loc.T("Str_Legacy_3319de871134a675", "服务协议"), "https://www.logshare.cn/terms");
        AddLink(terms, XCL2.App.Services.Loc.T("Str_Legacy_7cbc72cceb9d9bcf", "隐私政策"), "https://www.logshare.cn/privacy");
        var history = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_a65f36d9d5f38c1c", "本设备上传记录"), Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 4, 8, 4) };
        history.Click += (_, _) => LogShareHistoryDialog.ShowHistory(); terms.Children.Add(history);
        Grid.SetRow(terms, 3); root.Children.Add(terms);
        Grid.SetRow(_status, 4); root.Children.Add(_status);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var close = new Button { Content = XCL2.App.Services.Loc.T("Str_Common_Close", "关闭"), Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 0) };
        close.Click += (_, _) => Close(); actions.Children.Add(close);
        var open = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_801adb0249b19e8b", "打开上传文件"), Visibility = Visibility.Collapsed, Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 0) };
        open.Click += (_, _) => { if (_receipt != null) ExternalLinkService.Open(_receipt.Url); }; actions.Children.Add(open);
        var upload = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_310b1ee55ed2eb4f", "同意协议并上传"), Padding = new Thickness(14, 7, 14, 7) };
        upload.SetResourceReference(StyleProperty, "PrimaryButton"); actions.Children.Add(upload);
        upload.Click += async (_, _) =>
        {
            if (_closed) return;
            var selected = _entries.Where(x => x.Check.IsChecked == true).Select(x => x.Entry).ToArray();
            if (selected.Length == 0) { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_6b59ded8c26617c9", "请至少选择一份日志。"); return; }
            upload.IsEnabled = false;
            foreach (var item in _entries) item.Check.IsEnabled = false;
            _status.Text = _receipt == null ? XCL2.App.Services.Loc.T("Str_Legacy_328698be1f70164e", "正在上传…关闭窗口可取消等待。") : XCL2.App.Services.Loc.T("Str_Legacy_1607e8c163348c90", "正在保存本设备记录…");
            try
            {
                if (_receipt == null)
                    _receipt = await new LogShareClient(LogShareClient.SharedHttp).UploadAsync(selected, "XCL2/" + BuildInfo.Version, _cancellation.Token);
                // Never re-upload on a history write failure; retry saving the existing receipt.
                await Task.Run(() => LogShareHistoryService.Add(_receipt, title));
                var recoveryWarning = "";
                try { onUploaded?.Invoke(selected); }
                catch { recoveryWarning = "异常记录归档失败，下次启动可能再次提醒；无需重复上传。"; }
                onUploaded = null;
                if (!_closed) { _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_e04f3ffad4454b9a", "上传成功，已加入本设备上传记录。{0}", (recoveryWarning)); upload.Visibility = Visibility.Collapsed; }
            }
            catch (OperationCanceledException)
            {
                if (!_closed) _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_d83dbd622f970e0a", "上传超时或取消。请检查本设备记录；网络中断时服务器可能已经收到日志。");
            }
            catch (Exception ex)
            {
                if (!_closed) _status.Text = (_receipt == null ? XCL2.App.Services.Loc.T("Str_Legacy_b9e559feea85c426", "上传失败：") : XCL2.App.Services.Loc.T("Str_Legacy_46d4da27894635d7", "日志已上传，但本地记录未保存；请先打开链接，或重试保存记录："))
                    + DiagnosticRedactionService.Sanitize(ex.Message, 1000);
            }
            finally
            {
                if (!_closed)
                {
                    upload.IsEnabled = true;
                    if (_receipt != null) { open.Visibility = Visibility.Visible; upload.Content = XCL2.App.Services.Loc.T("Str_Legacy_7fc42ae4210f5579", "重试保存记录"); }
                    else foreach (var item in _entries) item.Check.IsEnabled = true;
                }
            }
        };
        Grid.SetRow(actions, 5); root.Children.Add(actions); Content = root; UpdatePreview();
    }
    private static void AddLink(Panel panel, string title, string url)
    {
        var button = new Button { Content = title, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 6, 0) };
        button.Click += (_, _) => ExternalLinkService.Open(url); panel.Children.Add(button);
    }
    private void UpdatePreview() => _preview.Text = string.Join("\n\n====================\n\n", _entries
        .Where(x => x.Check.IsChecked == true).Select(x => x.Entry.Title + "\n" + x.Entry.SanitizedText));
    public static void Show(IEnumerable<DiagnosticExportSource> sources, string title = "崩溃诊断", Action<IReadOnlyList<DiagnosticExportEntry>>? onUploaded = null)
    {
        try
        {
            // Hide known credentials even when a game/plugin printed a secret without its usual key name.
            var active = ConfigService.Active;
            var config = active?.Config.AiAssistant;
            var secrets = config == null ? Array.Empty<string>() : new[] { config.ApiKey }
                .Concat(config.ApiKeys ?? new())
                .Concat((config.ApiEndpoints ?? new()).Where(endpoint => endpoint != null).SelectMany(endpoint => endpoint.ApiKeys ?? new()))
                .Concat((config.CustomModels ?? new()).Where(model => model != null).Select(model => model.ProviderApiKey))
                .Concat((active?.Accounts ?? new()).SelectMany(account => new[]
                    { account.MsRefreshToken, account.MinecraftAccessToken, account.AuthServerClientToken }))
                .Where(secret => !string.IsNullOrWhiteSpace(secret)).Select(secret => secret!).Distinct().OrderByDescending(secret => secret.Length).ToArray();
            string HideKnown(string text)
            {
                foreach (var secret in secrets) text = text.Replace(secret, "<已隐藏>", StringComparison.Ordinal);
                return text;
            }
            var prepared = DiagnosticsExportService.Prepare(sources.Select(source =>
                new DiagnosticExportSource(HideKnown(source.Title), HideKnown(source.Text))));
            if (prepared.Count == 0) { ToastService.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_f80362097b08fc37", "暂无可上传的日志。")); return; }
            OverlayDialogService.ShowNonModal(new LogShareUploadDialog(prepared, title, onUploaded));
        }
        catch (Exception ex) { ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_6ededb2afedaae86", "准备上传失败：{0}", (DiagnosticRedactionService.Sanitize(ex.Message, 1000)))); }
    }
}
