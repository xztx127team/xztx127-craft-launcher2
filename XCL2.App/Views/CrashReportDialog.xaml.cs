using System.IO;
using System.Linq;
using System.Windows;
using Microsoft.Win32;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class CrashReportDialog : OverlayDialogControl
{
    private readonly MainWindow _owner;
    private readonly GameProcessInfo? _processInfo;
    private readonly DateTime _incidentObservedAt = DateTime.Now;
    private CancellationTokenSource? _aiLogReadCts;
    private CancellationTokenSource? _automaticReadCts;
    private bool _closed;

    private CrashReportDialog(MainWindow owner, string message, GameProcessInfo? processInfo, bool suppressAutomaticAnalysis = false, string? title = null)
    {
        InitializeComponent();
        _owner = owner;
        _processInfo = processInfo;
        OverlayClosed += (_, _) =>
        {
            _closed = true;
            _aiLogReadCts?.Cancel();
            _automaticReadCts?.Cancel();
        };
        MessageText.Text = DiagnosticRedactionService.Sanitize(message, 4000);
        ErrorCodeText.Text = XCL2.App.Services.Loc.F("Str_Legacy_304378af9c886495", "错误编号：{0}", (FriendlyErrorDialog.GetCode(message)));
        if (!string.IsNullOrWhiteSpace(title)) TitleText.Text = title;
        if (!suppressAutomaticAnalysis) RunInlineAnalysis();
    }

    private async void RunInlineAnalysis()
    {
        if (_processInfo == null) return;
        var readCts = new CancellationTokenSource();
        _automaticReadCts = readCts;
        AnalysisSection.Visibility = Visibility.Visible;
        AnalysisText.Text = XCL2.App.Services.Loc.T("Str_Legacy_9a647d201a17daed", "正在分析本次运行的日志与崩溃报告…");
        AnalysisSourceText.Text = XCL2.App.Services.Loc.T("Str_Legacy_d2770554dd67e7a0", "分析在后台执行，可以继续使用启动器。");
        try
        {
            var process = _processInfo;
            var analysis = await Task.Run(() =>
            {
                var analyzer = new CrashAnalyzerService();
                var files = CrashAiLogService.GetCurrentIncidentFiles(process, _incidentObservedAt);
                var output = process.GetOutputSnapshot();
                var findings = new List<CrashFinding>(CrashAnalyzerService.AnalyzeText(output));
                var sources = new List<string> { "本次进程输出" };
                var evidence = new System.Text.StringBuilder(output);
                // A crash report can omit the loader's earlier dependency error. Analyze all
                // bounded current-session sources, rather than whichever file sorted first.
                foreach (var file in files)
                {
                    readCts.Token.ThrowIfCancellationRequested();
                    var report = analyzer.Analyze(file);
                    findings.AddRange(report.RankedFindings);
                    evidence.AppendLine().AppendLine(report.RawText);
                    sources.Add(Path.GetFileName(file));
                }
                readCts.Token.ThrowIfCancellationRequested();
                var ranked = findings.GroupBy(f => f.Text).Select(group => group.OrderByDescending(f => f.Confidence).First())
                    .OrderByDescending(f => f.Confidence).ToArray();
                if (ranked.Length > 1) ranked = ranked.Where(f => !f.Text.StartsWith("未匹配到已知的常见崩溃规则")).ToArray();
                var incident = evidence.ToString();
                var excerpt = HardwareCrashDiagnostics.OpenGlEvidenceExcerpt(incident);
                var logPath = excerpt == null ? null : OpenGlTroubleshooter.CaptureIncident(process, incident);
                return (Ranked: ranked, Sources: sources, OpenGlEvidence: excerpt, LogPath: logPath);
            }, readCts.Token);
            if (_closed || readCts.IsCancellationRequested) return;
            if (analysis.OpenGlEvidence is { } glEvidence)
            {
                TitleText.Text = Loc.T("Str_Legacy_e7249c7826b179e5", "OpenGL 初始化失败") + " · " + process.VersionId;
                MessageText.Text = XCL2.App.Services.Loc.T("Str_Legacy_a112c7f45050336e", "游戏没有成功创建所需的图形环境。已识别本次日志的 OpenGL 错误，请优先尝试下方修复步骤。");
                OpenGlRepairMessage.Text = Loc.T("Str_GlRetry_Diagnosis", "日志指向 OpenGL 驱动、原生库加载或图形上下文创建。请检查显卡驱动及此实例指定的图形库。");
                OpenGlEvidenceExcerpt.Text = glEvidence;
                OpenGlRepairDetails.Text = LocalizationService.CurrentLanguageCode == "zh-Hans"
                    ? OpenGlTroubleshooter.RepairSteps
                    : Loc.T("Str_Legacy_f193f7d44b513720", "OpenGL 由显卡驱动提供。请安装与你的显卡和 Windows 匹配的驱动。")
                      + "\n\n" + Loc.T("Str_Legacy_5b96ef083565ef45", "可通过 Windows Update 查找适配的显示驱动。");
                SoftwareRetryPanel.Visibility = _owner.HasSoftwareRetry(process) ? Visibility.Visible : Visibility.Collapsed;
                OpenGlEvidencePath.Text = analysis.LogPath == null ? XCL2.App.Services.Loc.T("Str_Legacy_7dae0b69ef81ea7d", "保存诊断日志失败，可通过下方按钮导出日志。") : XCL2.App.Services.Loc.F("Str_Legacy_2022571ea0de4c03", "本次 OpenGL 诊断日志：{0}", (analysis.LogPath));
                OpenGlRepairSection.Visibility = Visibility.Visible;
            }
            var lines = analysis.Ranked.Take(30).Select((f, i) =>
            {
                var tag = f.Confidence switch
                {
                    CrashConfidence.Certain => "【明确错误】",
                    CrashConfidence.Likely => "【证据线索】",
                    _ => "【推测】",
                };
                return $"{i + 1}. {tag} {f.Text}";
            });
            AnalysisText.Text = analysis.Ranked.Length == 0 ? XCL2.App.Services.Loc.T("Str_Legacy_e26a091ec7cdeb7b", "本次日志证据不足，暂时无法确定原因。可以查看完整日志或导出诊断。") :
                DiagnosticRedactionService.Sanitize(string.Join("\n\n", lines), 60000);
            AnalysisSourceText.Text = XCL2.App.Services.Loc.F("Str_Legacy_08812483b742f0b1", "分析依据：{0}。只使用本次运行时间范围内的文件；自动匹配提供排查线索，不证明唯一根因。", (string.Join("、", analysis.Sources.Distinct())));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!_closed) AnalysisText.Text = XCL2.App.Services.Loc.T("Str_Legacy_687ca39d80f82694", "自动分析暂时无法完成，可通过下方按钮查看或导出本次日志。");
            ErrorPresenter.LogFallback("崩溃弹窗内嵌分析失败", ex);
        }
        finally
        {
            if (ReferenceEquals(_automaticReadCts, readCts)) _automaticReadCts = null;
            readCts.Dispose();
        }
    }

    /// <summary>弹出崩溃提示弹窗，非阻塞（跟游戏进程无关的其它操作不需要等用户处理完该弹窗）。</summary>
    public static void Show(MainWindow owner, string message, GameProcessInfo? processInfo)
    {
        var dlg = new CrashReportDialog(owner, message, processInfo);
        _ = OverlayDialogService.ShowModalAsync(dlg, forceVisible: true);
    }

    /// <summary>JVM 启动参数错误专用弹窗：Java 虚拟机都没起来，游戏代码根本没跑过，所以没有崩溃报告，
    /// 也不该再去分析磁盘上可能是上一局遗留的 crash-reports/latest.log（会张冠李戴）。
    /// 因此关闭自动分析，直接把 <see cref="JvmArgumentDiagnostics"/> 的结论显示在分析区域。</summary>
    public static void ShowJvmArgumentError(MainWindow owner, GameProcessInfo processInfo, int exitCode,
        IReadOnlyList<JvmArgIssue> issues)
    {
        var message = XCL2.App.Services.Loc.F("Str_Legacy_e35c6862d33fc765", "游戏没能启动：Java 虚拟机（JVM）的启动参数有问题（退出码 {0}）。\n\n这类错误发生在游戏代码运行之前，所以不会有崩溃报告，也不需要提交崩溃报告。按下面的结论修改后重新启动即可。", (exitCode));
        var dlg = new CrashReportDialog(owner, message, processInfo, suppressAutomaticAnalysis: true, title: XCL2.App.Services.Loc.T("Str_Legacy_3f682738a13cfbaf", "JVM 参数错误"));
        dlg.ErrorCodeText.Text = XCL2.App.Services.Loc.T("Str_Legacy_00f6cac81404d8bb", "错误编号：XCL-JVM-ARGS");
        dlg.ShowJvmIssues(issues);
        _ = OverlayDialogService.ShowModalAsync(dlg, forceVisible: true);
    }

    private void ShowJvmIssues(IReadOnlyList<JvmArgIssue> issues)
    {
        AnalysisText.Text = JvmArgumentDiagnostics.FormatForDialog(issues);
        AnalysisSourceText.Text = XCL2.App.Services.Loc.T("Str_Legacy_90a12d014ad7e558", "分析依据：本次游戏进程的控制台输出（JVM 启动阶段的报错）。自定义 JVM 参数在「实例设置 / 设置」里修改，清空后即恢复默认。完整输出可点下方「在记事本中查看日志」。");
        AnalysisSection.Visibility = Visibility.Visible;
    }

    public static void ShowPossibleManualClose(MainWindow owner, GameProcessInfo processInfo)
    {
        var dlg = new CrashReportDialog(owner, XCL2.App.Services.Loc.T("Str_Legacy_064798825542ba08", "可能是用户手动关闭了游戏"), processInfo,
            suppressAutomaticAnalysis: true, title: XCL2.App.Services.Loc.T("Str_Legacy_a609ce6bdf009586", "游戏已退出"));
        dlg.AnalyzeCrashWithAiButton.Visibility = Visibility.Collapsed;
        dlg.ErrorCodeText.Text = XCL2.App.Services.Loc.T("Str_Legacy_98c8cf9936b8f03c", "记录：XCL-GAME-CLOSED");
        OverlayDialogService.ShowNonModal(dlg);
    }

    public static void ShowLogWarnings(MainWindow owner, GameProcessInfo processInfo)
    {
        var running = !processInfo.HasExited;
        var dlg = new CrashReportDialog(owner,
            running ? XCL2.App.Services.Loc.T("Str_Legacy_3c8b8eb85b9753b4", "游戏仍在运行，以下日志只作为警告，不表示游戏崩溃。每项均提供排查建议。") : XCL2.App.Services.Loc.T("Str_Legacy_73b1e5d35e9a515a", "游戏已经退出，可查看本次运行的日志线索与修复建议。"),
            processInfo, suppressAutomaticAnalysis: true, title: running ? XCL2.App.Services.Loc.T("Str_Legacy_004c2aa427726a71", "游戏日志警告") : XCL2.App.Services.Loc.T("Str_Legacy_eddc6bf4bb359812", "本次游戏日志"));
        dlg.DiagnosticIcon.Text = "⚠";
        dlg.ErrorCodeText.Text = XCL2.App.Services.Loc.T("Str_Legacy_0562789d726be2ae", "记录：XCL-GAME-LOG");
        dlg.MoreErrorsExpander.IsExpanded = true;
        OverlayDialogService.ShowNonModal(dlg);
    }

    private bool _moreErrorsLoading;
    private async void MoreErrors_Expanded(object sender, RoutedEventArgs e)
    {
        if (_moreErrorsLoading || _closed) return;
        _moreErrorsLoading = true;
        MoreErrorsText.Text = XCL2.App.Services.Loc.T("Str_Legacy_6a124e7a9d687569", "正在扫描本次日志…");
        try
        {
            var text = await Task.Run(BuildMoreErrors);
            if (!_closed) MoreErrorsText.Text = text;
        }
        catch (Exception ex) { if (!_closed) MoreErrorsText.Text = XCL2.App.Services.Loc.F("Str_Legacy_2d014b4ac11442be", "读取日志失败：{0}", (ex.Message)); }
        finally { _moreErrorsLoading = false; }
    }

    private string BuildMoreErrors()
    {
        if (_processInfo == null) return XCL2.App.Services.Loc.T("Str_Legacy_81d30567e8a3e286", "没有可用的本次游戏日志。");
        try
        {
            var evidence = new System.Text.StringBuilder(_processInfo.GetOutputSnapshot());
            foreach (var file in CrashAiLogService.GetCurrentIncidentFiles(_processInfo, _incidentObservedAt))
            {
                try { evidence.AppendLine(DiagnosticRedactionService.ReadTextTail(file)); }
                catch { /* 控制台证据仍然可用 */ }
            }
            var issues = GameLogDiagnostics.Scan(evidence.ToString());
            return DiagnosticRedactionService.Sanitize(GameLogDiagnostics.Format(issues, !_processInfo.HasExited), 60000);
        }
        catch (Exception ex) { return XCL2.App.Services.Loc.F("Str_Legacy_2d014b4ac11442be", "读取日志失败：{0}", (ex.Message)); }
    }

    /// <summary>"补全 DirectX"：从微软官方下载并静默安装 DirectX 最终用户运行库，不是显卡驱动。</summary>
    private void InstallDirectX_Click(object sender, RoutedEventArgs e)
        => DirectXRuntimeInstallService.StartWithConfirmation();

    private void OpenDirectXPage_Click(object sender, RoutedEventArgs e)
        => ExternalLinkService.Open(DirectXRuntimeInstallService.OfficialPage);

    private async void SoftwareRetry_Click(object sender, RoutedEventArgs e)
    {
        if (_processInfo == null || _closed) return;
        SoftwareRetryButton.IsEnabled = false;
        try { await _owner.RetryWithSoftwareRenderingAsync(_processInfo, () => Close()); }
        finally { if (!_closed) SoftwareRetryButton.IsEnabled = true; }
    }

    private void InstallOpenGlDriver_Click(object sender, RoutedEventArgs e)
        => WindowsDisplayDriverInstallService.StartWithConfirmation();

    private async void AnalyzeCrashWithAi_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _aiLogReadCts != null) return;
        var readCts = new CancellationTokenSource();
        _aiLogReadCts = readCts;
        AnalyzeCrashWithAiButton.IsEnabled = false;
        try
        {
            var prompt = await _owner.PrepareCrashAiPromptAsync(_processInfo, _incidentObservedAt, MessageText.Text, readCts.Token);
            if (_closed || readCts.IsCancellationRequested) return;
            var title = _processInfo == null ? XCL2.App.Services.Loc.T("Str_Legacy_30c04d215799dd9a", "当前崩溃日志分析") : XCL2.App.Services.Loc.F("Str_Legacy_c63e1c3097b83ebb", "{0} · 崩溃日志分析", (_processInfo.VersionId));
            await _owner.ShowCrashAnalysisOverlayAsync(prompt, title, () => Close());
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ErrorPresenter.LogFallback("准备崩溃 AI 分析失败", ex);
            MessageBoxDialog.ShowError(XCL2.App.Services.Loc.F("Str_Legacy_ddcf27c2715335d5", "打开崩溃日志分析失败：{0}", (ex.Message)), XCL2.App.Services.Loc.T("Str_Legacy_b1d230ba124f6f9f", "崩溃日志分析"));
        }
        finally
        {
            if (ReferenceEquals(_aiLogReadCts, readCts)) _aiLogReadCts = null;
            readCts.Dispose();
            if (!_closed) AnalyzeCrashWithAiButton.IsEnabled = true;
        }
    }

    /// <summary>Log tools remain contextual and open only on an explicit click.</summary>
    private void OpenTools_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { ContextMenu: { } menu } button)
        { menu.PlacementTarget = button; menu.IsOpen = true; }
    }

    private void CopyExplanation_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(DiagnosticRedactionService.Sanitize(
                ErrorCodeText.Text + "\n" + TitleText.Text + "\n" + MessageText.Text + "\n\n" + AnalysisText.Text, 12000));
            ToastService.ShowSuccess(XCL2.App.Services.Loc.T("Str_Legacy_c421e0c04bcc68f4", "已复制脱敏后的错误说明。"));
        }
        catch { ToastService.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_cbc46fab47b7fb26", "剪贴板暂时不可用，请重试。")); }
    }

    private IReadOnlyList<DiagnosticExportSource> CaptureDiagnosticSources()
    {
        var list = new List<DiagnosticExportSource>
        {
            new(XCL2.App.Services.Loc.T("Str_Legacy_a5ef1c309c9c3f15", "错误说明"), ErrorCodeText.Text + "\n" + MessageText.Text + "\n" + AnalysisText.Text),
            new(XCL2.App.Services.Loc.T("Str_Legacy_d00c3f2620198341", "启动器会话日志（末尾）"), LauncherLogService.GetBufferedTail())
        };
        if (_processInfo != null)
        {
            lock (_processInfo.OutputBuffer)
            {
                var count = Math.Min(_processInfo.OutputBuffer.Length, DiagnosticRedactionService.MaxEntryChars);
                var text = _processInfo.OutputBuffer.ToString(_processInfo.OutputBuffer.Length - count, count);
                if (_processInfo.OutputBuffer.Length > count) text = DiagnosticRedactionService.TrimPartialFirstLine(text);
                list.Add(new("本次游戏输出（末尾）", text));
            }
        }
        return list;
    }

    private async Task<IReadOnlyList<DiagnosticExportSource>> ReadSourcesAsync(IReadOnlyList<DiagnosticExportSource> captured)
    {
        var process = _processInfo;
        return await Task.Run(() =>
        {
            var sources = captured.ToList();
            if (process != null)
            {
                foreach (var path in CrashAiLogService.GetCurrentIncidentFiles(process, _incidentObservedAt))
                {
                    try { sources.Add(new("本次日志 · " + Path.GetFileName(path), DiagnosticRedactionService.ReadTextTail(path))); }
                    catch { sources.Add(new("本次游戏日志", "该日志暂时无法读取。")); }
                }
            }
            return (IReadOnlyList<DiagnosticExportSource>)sources;
        });
    }

    private async void OpenInNotepad_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var sources = await ReadSourcesAsync(CaptureDiagnosticSources());
            if (_closed) return;
            var text = string.Join("\n\n====================\n\n", DiagnosticsExportService.Prepare(sources)
                .Select(x => x.Title + "\n\n" + x.SanitizedText));
            var tempPath = Path.Combine(Path.GetTempPath(), $"XCL2-diagnostic-{Guid.NewGuid():N}.txt");
            await File.WriteAllTextAsync(tempPath, text);
            if (_closed) return;
            var start = new System.Diagnostics.ProcessStartInfo("notepad.exe") { UseShellExecute = false };
            start.ArgumentList.Add(tempPath);
            System.Diagnostics.Process.Start(start);
        }
        catch (Exception ex) { ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_80e963759f020522", "打开失败：{0}", (DiagnosticRedactionService.Sanitize(ex.Message, 1000)))); }
    }

    private async void ExportLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var sources = await ReadSourcesAsync(CaptureDiagnosticSources());
            if (!_closed) DiagnosticsExportDialog.Show(sources);
        }
        catch (Exception ex) { ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_aaa3d9ca17903360", "准备诊断失败：{0}", (DiagnosticRedactionService.Sanitize(ex.Message, 1000)))); }
    }

    private async void UploadLogShare_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var sources = await ReadSourcesAsync(CaptureDiagnosticSources());
            if (!_closed) LogShareUploadDialog.Show(sources, _processInfo == null ? TitleText.Text : _processInfo.VersionId + " · " + TitleText.Text);
        }
        catch (Exception ex) { ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_6ededb2afedaae86", "准备上传失败：{0}", (DiagnosticRedactionService.Sanitize(ex.Message, 1000)))); }
    }

    private void LogShareHistory_Click(object sender, RoutedEventArgs e) => LogShareHistoryDialog.ShowHistory();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
