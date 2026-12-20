using System.IO;
using System.Windows;
using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MultiLoaderInstallWindow : OverlayDialogControl
{
    private readonly MainWindow _owner;
    private readonly ClientLoaderInstallService _loaderService;
    private readonly JavaService _javaService = new();
    private bool _tokenUnlocked;
    private bool _isInstalling;
    private bool _overlayClosed;
    private ExperimentalAccessWatcher? _accessWatcher;
    private string? _visibleCycleId;
    private string? _autoFilledPassword;

    public List<string> InstalledVersionIds { get; } = new();

    public MultiLoaderInstallWindow(MainWindow owner)
    {
        _owner = owner;
        _loaderService = new ClientLoaderInstallService(owner.ConfigService.Config);
        InitializeComponent();

        // 同上：Window.Closed → IOverlayDialog.RequestClose
        OverlayClosed += (_, _) =>
        {
            _overlayClosed = true;
            _accessWatcher?.Dispose();
            if (!_isInstalling) _loaderService.Dispose();
        };

        RiskText.Text = BuildRiskWarningText();
        _tokenUnlocked = TokenGateService.IsUnlocked("multi-loader");
        TokenPanel.Visibility = _tokenUnlocked ? Visibility.Collapsed : Visibility.Visible;
        InstallPanel.Visibility = _tokenUnlocked ? Visibility.Visible : Visibility.Collapsed;

        var detected = _javaService.FindJava(_owner.ConfigService.Config.JavaPath, configService: _owner.ConfigService);
        JavaPathBox.Text = detected ?? "";
        _accessWatcher = new ExperimentalAccessWatcher(this, "multi-loader", RefreshAccessState,
            ex => { AuthorizationStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_c1f7e6a45926eb91", "授权状态不可用：{0}", (ex.Message)); SetUnlocked(false); });
        OverlayViewportSizing.Observe(this, owner, available =>
        { Width = Math.Min(560, available.Width); Height = Math.Min(640, available.Height); });
    }

    private void SetUnlocked(bool unlocked)
    {
        _tokenUnlocked = unlocked;
        TokenPanel.Visibility = unlocked ? Visibility.Collapsed : Visibility.Visible;
        InstallPanel.Visibility = unlocked ? Visibility.Visible : Visibility.Collapsed;
        InstallBtn.IsEnabled = unlocked && !_isInstalling;
    }

    private void RefreshAccessState(ExperimentalAccessStatus state)
    {
        if (_visibleCycleId != null && _visibleCycleId != state.CycleId)
        {
            if (_autoFilledPassword != null && TokenBox.Text == _autoFilledPassword) TokenBox.Clear();
            _autoFilledPassword = null;
            if (!state.IsUnlocked) TokenStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_d8c6b58bebaf9037", "临时密钥已刷新，请重新取得本周期密码。");
        }
        _visibleCycleId = state.CycleId;
        AuthorizationStatusText.Text = ExperimentalAccessWatcher.Describe(state);
        SetUnlocked(state.IsUnlocked);
    }

    /// <summary>
    /// 完整的风险说明文案。老实交代该功能目前只做了什么、可能出什么问题、出问题了该怎么办，
    /// 不做法律意义上的"责任转移声明"（那种东西本身也没有实际法律效力），只把风险讲清楚，
    /// 让用户在知情的前提下自己决定要不要继续。
    /// </summary>
    private static string BuildRiskWarningText() =>
        XCL2.App.Services.Loc.T("Str_Legacy_f817d62e1d7596a8", "这是一个纯粹为了整活而做的实验性功能——目前只实现了「把同一个 MC 版本，用你勾选的每一种加载器分别装进同一个 .minecraft 实例，再把每个加载器版本目录里的所有文件（版本json、加载器自带的 jar 等）原样拷贝进同一个「合装」版本文件夹」这一件事，没有做任何让它们真正一起工作的处理。\n\n请提前了解：\n· 拼出来的该「合装」版本，大概率没法正常启动——Minecraft 的版本文件格式本身只支持一个版本对应一个 mainClass，几份 json 拷进同一个目录后最终生效的只会是最后写入的那一份，其余加载器的启动逻辑根本不会被执行，这是技术上就做不到的事，不是 bug；\n· 多个加载器共用同一个 mods/ 文件夹时，同一个 Mod 文件如果只兼容其中一种加载器，在另一个加载器的版本里启动可能直接崩溃，或者游戏能进但表现异常；\n· 反复安装/卸载可能在 versions/ 目录下留下不完整的版本文件夹，占用磁盘空间；\n· 如果你在同一个实例里开着「资源包/存档共享」之类的设置，极端情况下可能因为不同加载器读取存档的方式细节不同，导致存档打开变慢、报错，甚至读取异常，最坏情况下存档可能损坏或无法正常读取——安装前请自行提前备份好该实例里的存档。\n\n简单说：该功能就是把 versions 文件夹当画布整活，能不能正常玩完全不保证，纯粹图一乐。如果你只是想真的用上某个加载器玩游戏，请用「版本选择」页正常安装单个加载器版本，不要用该功能。\n\n另外友情提示：该功能不会让你的游戏突然拥有四个加载器叠加的超能力，也不会因为装得多帧数就变高——它顶多让你的 versions/ 文件夹看起来更热闹一点。");

    private void ViewPassword_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ExperimentalAccessDialog("multi-loader", consume: false);
        if (dialog.ShowDialog() == true)
        {
            TokenBox.Text = dialog.RevealedPassword ?? "";
            _autoFilledPassword = TokenBox.Text;
        }
        _accessWatcher?.Refresh();
    }

    private void PermanentKey_Click(object sender, RoutedEventArgs e)
    {
        if (new ExperimentalAccessDialog("multi-loader").ShowDialog() == true)
        {
            _accessWatcher?.Refresh();
        }
    }

    private void UnlockToken_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (TokenGateService.ValidateMultiLoaderToken(TokenBox.Text))
            {
                SetUnlocked(true);
                _accessWatcher?.Refresh();
                TokenStatusText.Text = Loc.T("Str_Cs_Token_Accepted_Welcome_To_The_Unfinished", "✅ Token 校验通过，欢迎来到还没写完的角落。下面可以开始配置了。");
                TokenStatusText.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "SuccessTextBrush");
                TokenPanel.Visibility = Visibility.Collapsed;
                InstallPanel.Visibility = Visibility.Visible;
            }
            else
            {
                TokenStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_f618a9fdf147a204", "密码错误或已过期，请选择查看密码重新取得。");
                TokenStatusText.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "DangerBrush");
            }
        }
        catch (Exception ex)
        {
            TokenStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_3039560f624e64ce", "无法保存解锁状态：{0}", (ex.Message));
            TokenStatusText.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "DangerBrush");
        }
    }

    private void LoaderCheck_Changed(object sender, RoutedEventArgs e)
    {
        var count = SelectedLoaders().Count;
        SelectedCountText.Text = count == 0
            ? XCL2.App.Services.Loc.T("Str_Ui_Loaders_Selected_0", "已选加载器数：0")
            : XCL2.App.Services.Loc.F("Str_Legacy_812f067bbbbca042", "已选加载器数：{0} —— {1}", (count), (SuccessRateJoke(count)));
    }

    private List<ServerCoreType> SelectedLoaders()
    {
        var result = new List<ServerCoreType>();
        if (ChkFabric.IsChecked == true) result.Add(ServerCoreType.Fabric);
        if (ChkQuilt.IsChecked == true) result.Add(ServerCoreType.Quilt);
        if (ChkForge.IsChecked == true) result.Add(ServerCoreType.Forge);
        if (ChkNeoForge.IsChecked == true) result.Add(ServerCoreType.NeoForge);
        return result;
    }

    private void AutoDetectJava_Click(object sender, RoutedEventArgs e)
    {
        var found = _javaService.FindJava(null, configService: _owner.ConfigService);
        if (found == null)
        {
            MessageBoxDialog.ShowWarning(Loc.T("Str_Cs_No_Usable_Java_Was_Found_Download_Or_Con", "没有检测到可用的 Java。请在「设置」页先下载/配置 Java，或者手动填写路径。"), Loc.T("Str_Cs_Java_Not_Found", "未找到 Java"));
            return;
        }
        JavaPathBox.Text = found;
    }

    /// <summary>
    /// 每装完一个加载器随机换一句幽默小彩蛋，纯装饰，不影响任何实际逻辑——
    /// 毕竟这功能本身已经够严肃了，装完一个给自己鼓个掌也不过分。
    /// </summary>
    private static readonly string[] EasterEggLines =
    {
        "彩蛋：该加载器装完了，你的 .minecraft 文件夹的心理阴影面积正在稳步扩大。",
        "彩蛋：如果 Mod 之间开始打架，请记住这不是你的错，是它们自己没有商量好。",
        "彩蛋：科学计数法告诉我们，加载器数量 × 想不开程度 = 今晚要写多少个 issue。",
        "彩蛋：恭喜解锁新成就「versions 文件夹考古学家」。",
        "彩蛋：据不完全统计，该功能的耗电量主要来自你反复点安装按钮的手指。",
        "冷知识：Fabric 和 Quilt 其实是本家，Quilt 就是从 Fabric Loader fork 出来的——" +
        "表面上兄弟阋墙，底层 Meta API 长得几乎一模一样，这也是该窗口能用同一套代码装两家的原因。",
        "冷知识：Forge 和 NeoForge 其实是父子——NeoForge 是从某个版本的 Forge 分支出来独立发展的，" +
        "但两边社区吵起来的时候，谁也不肯承认这门亲戚关系，标准的「你大爷永远是你大爷，但你大爷不认你」。",
        "彩蛋：有人说合装多个加载器是在挑战 Minecraft 版本文件格式的物理法则，" +
        "其实只是把每个加载器都各装成自己的一个 version json，老老实实，没有任何黑魔法。",
    };

    /// <summary>
    /// 加载器数量 -> 官方认证的（并不）成功率吐槽文案。纯装饰彩蛋，跟真实安装成功率毫无关系——
    /// 现实中装 4 个加载器大概率是会失败没错，但不会精确地失败到 -114514% 这么离谱的程度。
    /// </summary>
    private static string SuccessRateJoke(int loaderCount) => loaderCount switch
    {
        <= 1 => "选择 1 个加载器：官方认证成功率 100%（大概）。",
        2 => "选择 2 个加载器：官方认证成功率 99%，剩下 1% 留给玄学。",
        3 => "选择 3 个加载器：官方认证成功率 0.001%，建议先烧香。",
        _ => "选择 4 个加载器：启动成功率 -114514%，物理意义请自行脑补，反正不用太当真。",
    };

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_isInstalling) return;
        if (!TokenGateService.IsUnlocked("multi-loader"))
        {
            _tokenUnlocked = false; TokenPanel.Visibility = Visibility.Visible; InstallPanel.Visibility = Visibility.Collapsed;
            TokenStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_2c8bb46fe4679c45", "临时授权已到期、已刷新或已手动锁定，请重新输入密码。");
            return;
        }

        var mcVersion = McVersionBox.Text?.Trim();
        if (string.IsNullOrEmpty(mcVersion))
        {
            MessageBoxDialog.ShowInfo(Loc.T("Str_Cs_Please_Enter_A_Minecraft_Version_E_G_1_2", "请填写 Minecraft 版本号，例如 1.20.1。"), Loc.T("Str_Status_Tip", "提示"));
            return;
        }

        var loaders = SelectedLoaders();
        if (loaders.Count == 0)
        {
            MessageBoxDialog.ShowInfo(Loc.T("Str_Cs_Please_Select_At_Least_One_Loader", "请至少勾选一个加载器。"), Loc.T("Str_Status_Tip", "提示"));
            return;
        }

        var needsJava = loaders.Contains(ServerCoreType.Forge) || loaders.Contains(ServerCoreType.NeoForge);
        if (needsJava && (JavaEnvironmentPaths.ResolveExecutable(JavaPathBox.Text) == null))
        {
            MessageBoxDialog.ShowInfo(Loc.T("Str_Cs_Forge_Or_Neoforge_Is_Selected_Which_Need", "勾选了 Forge/NeoForge，需要一个有效的本地 Java 路径（点「自动检测」或手动填写）。"), Loc.T("Str_Status_Tip", "提示"));
            return;
        }

        var minecraftDir = _owner.ConfigService.Config.Folders
            .FirstOrDefault(f => f.Path == _owner.ConfigService.Config.SelectedFolderPath)?.Path;
        if (string.IsNullOrEmpty(minecraftDir))
        {
            MessageBoxDialog.ShowWarning(Loc.T("Str_Cs_The_Selected_Minecraft_Folder_Couldn_T_B", "没有找到当前选中的 .minecraft 文件夹，请先在「版本选择」页选择/添加一个文件夹。"), Loc.T("Str_Status_Tip", "提示"));
            return;
        }

        var authorizationId = TokenGateService.AuthorizationId("multi-loader");
        _isInstalling = true;
        InstallBtn.IsEnabled = false;
        var installedIds = new List<string>();
        var failed = new List<string>();
        var javaPath = JavaEnvironmentPaths.ResolveExecutable(JavaPathBox.Text, preferConsole: true) ?? JavaPathBox.Text;
        var summary_MergeFailureNote = "";
        string? mergedVersionId = null;
        ProgressStageText.Text = XCL2.App.Services.Loc.T("Str_Legacy_dc11ea2c0e6ce362", "已加入右上角下载任务栏");

        try
        {
            await DownloadQueueService.Instance.RunAndWaitAsync(
                XCL2.App.Services.Loc.F("Str_Legacy_c34050356c0e7496", "安装 {0}（多加载器）", (mcVersion)), async (item, ct) =>
                {
                    using var authorization = new ExperimentalActionAuthorization("multi-loader", authorizationId, ct);
                    ct = authorization.Token;
                    var queueProgress = item.CreateProgress();
                    IProgress<ProgressInfo> progress = new Progress<ProgressInfo>(p =>
                    {
                        queueProgress.Report(p);
                        if (_overlayClosed) return;
                        ProgressStageText.Text = p.Stage;
                        ProgressDetailText.Text = p.CurrentFile;
                        ProgressBarCtl.Maximum = Math.Max(p.Total, 1);
                        ProgressBarCtl.Value = p.Done;
                    });
                    void RegisterTarget(string id) => item.RegisterInstallationTarget(id);
                    _loaderService.InstallationTargetResolved += RegisterTarget;
                    try
                    {
                        foreach (var loader in loaders)
                        {
                            authorization.ThrowIfRevoked();
                            progress.Report(new ProgressInfo($"正在安装 {loader}…", 0, 1, mcVersion));
                            try
                            {
                                var versionId = loader switch
                                {
                                    ServerCoreType.Fabric => await InstallFabricLatestAsync(minecraftDir, mcVersion, progress, ct),
                                    ServerCoreType.Quilt => await InstallQuiltLatestAsync(minecraftDir, mcVersion, progress, ct),
                                    ServerCoreType.Forge => await InstallForgeLatestAsync(minecraftDir, mcVersion, javaPath, progress, ct),
                                    ServerCoreType.NeoForge => await InstallNeoForgeLatestAsync(minecraftDir, mcVersion, javaPath, progress, ct),
                                    _ => throw new InvalidOperationException(XCL2.App.Services.Loc.F("Str_Legacy_2207bf358a0d58e7", "未知加载器类型：{0}", (loader)))
                                };
                                item.RegisterInstallationTarget(versionId);
                                installedIds.Add(versionId);
                                InstalledVersionIds.Add(versionId);
                                if (!_overlayClosed) EasterEggText.Text = EasterEggLines[Random.Shared.Next(EasterEggLines.Length)];
                            }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception ex) { failed.Add($"{loader}：{ex.Message}"); }
                        }

                        authorization.ThrowIfRevoked();
                        if (installedIds.Count == 0)
                            throw new InvalidOperationException(string.Join('\n', failed));
                        try
                        {
                            mergedVersionId = await MergeIntoOnePlateOfMixedStewAsync(minecraftDir, mcVersion, installedIds, authorization);
                            item.RegisterInstallationTarget(mergedVersionId);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception mergeEx) when (!ct.IsCancellationRequested)
                        {
                            summary_MergeFailureNote = XCL2.App.Services.Loc.F("Str_Legacy_5c481717d3f608ff", "\n\n（整活拼盘这一步失败了，不影响各加载器各自的安装结果：{0}）", (mergeEx.Message));
                        }
                        if (failed.Count > 0) item.CompletionText = XCL2.App.Services.Loc.F("Str_Legacy_bbb4214f0681ac35", "已安装 {0} 个，另有 {1} 个失败", (installedIds.Count), (failed.Count));
                        return true;
                    }
                    finally { _loaderService.InstallationTargetResolved -= RegisterTarget; }
                }, targetFolderPath: minecraftDir);
        }
        catch (OperationCanceledException)
        {
            if (!_overlayClosed) ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_55f099af8413c564", "安装已取消，已经完成的加载器版本会保留。"));
            return;
        }
        catch (Exception ex)
        {
            if (!_overlayClosed) ErrorPresenter.ShowDownloadFailure(XCL2.App.Services.Loc.T("Str_Legacy_3bfebe91cb015f25", "加载器安装未完成，请查看右上角下载任务栏中的失败原因。"), XCL2.App.Services.Loc.F("Str_Legacy_3ebf9c046396891a", "[多加载器安装失败] {0}", (ex)), XCL2.App.Services.Loc.T("Str_Cs_Installation_Failed", "安装失败"));
            return;
        }
        finally
        {
            _isInstalling = false;
            _owner.RefreshVersionsPageIfActive();
            if (_overlayClosed) _loaderService.Dispose();
            else _accessWatcher?.Refresh();
        }
        if (_overlayClosed) return;

        var summary = $"合装完成。\n\n成功安装 {installedIds.Count} 个：\n" +
            (installedIds.Count > 0 ? string.Join('\n', installedIds) : "（无）");
        if (failed.Count > 0)
        {
            summary += $"\n\n失败 {failed.Count} 个：\n" + string.Join('\n', failed);
        }
        if (mergedVersionId != null)
        {
            summary += $"\n\n🍲 整活拼盘完成：已经把上面这 {installedIds.Count} 个加载器版本目录里的所有文件" +
                $"（version json、加载器自带的 jar 等）原样拷贝进了同一个新版本文件夹「{mergedVersionId}」，" +
                "在「版本选择」页可以看到它。\n" +
                "再强调一遍：该「拼盘」版本大概率没法正常启动——几份 mainClass 不同的 json 堆进同一个" +
                "目录，最终生效的只会是最后写入的那一份，其余加载器根本不会被真正执行到，这是 Minecraft" +
                "版本文件格式本身的限制，不是没拼好。纯粹图一乐，能不能进游戏随缘。";
        }
        summary += summary_MergeFailureNote;
        MessageBoxDialog.ShowWarning(summary, installedIds.Count > 0 ? Loc.T("Str_Common_Finish", "完成") : Loc.T("Str_Cs_All_Failed", "全部失败"));

        // 修复核心：只要成功装上了至少一个加载器，就把 DialogResult 设为 true。
        // 之前这里从不设置 DialogResult，ShowDialog() 调用方拿到的永远是 null/false，
        // 于是没人知道"该去重新扫描 versions/ 目录了"——这才是"装完了但启动器找不到
        // 该版本"的真正原因：文件确实已经落盘，只是列表没刷新。
        // 全部失败时不设置，让调用方保持"什么都没变"的语义，用户也可以继续留在该窗口重试。
        if (installedIds.Count > 0)
        {
            CloseWith(true);
        }
    }

    /// <summary>Fabric：自动取推荐的 Loader 版本（列表里第一个 IsRecommended，没有就取第一个），
    /// 合装功能不想再让用户对着每个加载器各选一次构建版本，直接用官方推荐版本。</summary>
    private async Task<string> InstallFabricLatestAsync(string minecraftDir, string mcVersion, IProgress<ProgressInfo> progress, CancellationToken ct)
    {
        var builds = await _loaderService.GetFabricLoaderVersionsAsync(mcVersion, ct);
        var loaderVersion = builds.FirstOrDefault(b => b.IsRecommended)?.DisplayVersion ?? builds.FirstOrDefault()?.DisplayVersion
            ?? throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_dc51814ce6a37d41", "没有可用的 Fabric Loader 版本。"));
        return await _loaderService.InstallFabricClientAsync(minecraftDir, mcVersion, loaderVersion, progress, ct);
    }

    private async Task<string> InstallQuiltLatestAsync(string minecraftDir, string mcVersion, IProgress<ProgressInfo> progress, CancellationToken ct)
    {
        var builds = await _loaderService.GetQuiltLoaderVersionsAsync(mcVersion, ct);
        var loaderVersion = builds.FirstOrDefault(b => b.IsRecommended)?.DisplayVersion ?? builds.FirstOrDefault()?.DisplayVersion
            ?? throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_cf23e8f90f9f5520", "没有可用的 Quilt Loader 版本。"));
        return await _loaderService.InstallQuiltClientAsync(minecraftDir, mcVersion, loaderVersion, progress, ct);
    }

    private async Task<string> InstallForgeLatestAsync(string minecraftDir, string mcVersion, string javaPath, IProgress<ProgressInfo> progress, CancellationToken ct)
    {
        var builds = await _loaderService.GetForgeInstallerVersionsAsync(mcVersion, ct);
        var installerVersion = builds.FirstOrDefault(b => b.IsRecommended)?.DisplayVersion ?? builds.FirstOrDefault()?.DisplayVersion
            ?? throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_fca764801a20fb9c", "没有可用的 Forge 安装器版本。"));
        return await _loaderService.InstallForgeOrNeoForgeClientAsync(
            minecraftDir, ServerCoreType.Forge, installerVersion, javaPath, progress, ct);
    }

    private async Task<string> InstallNeoForgeLatestAsync(string minecraftDir, string mcVersion, string javaPath, IProgress<ProgressInfo> progress, CancellationToken ct)
    {
        var allBuilds = await _loaderService.GetNeoForgeVersionsAsync(ct);
        // NeoForge 的版本号格式是 "{MC次版本}.{MC补丁版本}.{构建号}"（例如 MC 1.20.1 对应
        // 21.1.x），不像 Forge 安装器列表那样自带"只返回匹配该 MC 版本的构建"的过滤，
        // 这里按 mcVersion 的 "主.次" 段过滤一遍，避免选到其他 MC 版本的 NeoForge 构建。
        var mcParts = mcVersion.Split('.');
        var mcPrefix = mcParts.Length >= 2 ? $"{mcParts[1]}.{(mcParts.Length >= 3 ? mcParts[2] : "0")}" : null;
        var matched = mcPrefix != null
            ? allBuilds.Where(v => v.StartsWith(mcPrefix + ".", StringComparison.Ordinal)).ToList()
            : allBuilds;
        // GetNeoForgeVersionsAsync 返回的列表已经是"从新到旧"排好序的（内部做过 Reverse），
        // 取第一个就是该 MC 版本目前最新的 NeoForge 构建，不能用 LastOrDefault（那样反而会
        // 选到最旧、很可能已经过时甚至不兼容当前 MC 版本细节的构建）。
        var fullVersion = (matched.Count > 0 ? matched : allBuilds).FirstOrDefault()
            ?? throw new InvalidOperationException(XCL2.App.Services.Loc.F("Str_Legacy_29fd024d80ec4ba2", "没有找到 MC {0} 对应的 NeoForge 版本。", (mcVersion)));
        return await _loaderService.InstallForgeOrNeoForgeClientAsync(
            minecraftDir, ServerCoreType.NeoForge, fullVersion, javaPath, progress, ct);
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        CloseWith(null);
    }

    private async Task<string> MergeIntoOnePlateOfMixedStewAsync(string minecraftDir, string mcVersion,
        List<string> installedVersionIds, ExperimentalActionAuthorization authorization)
    {
        authorization.ThrowIfRevoked();
        var ct = authorization.Token;
        var mergedVersionId = $"multiloader-mix-{mcVersion}-{DateTime.Now:yyyyMMdd-HHmmss}";
        var mergedDir = Path.Combine(minecraftDir, "versions", mergedVersionId);
        Directory.CreateDirectory(mergedDir);

        foreach (var sourceVersionId in installedVersionIds)
        {
            authorization.ThrowIfRevoked();
            var sourceDir = Path.Combine(minecraftDir, "versions", sourceVersionId);
            if (!Directory.Exists(sourceDir)) continue;

            foreach (var sourceFile in Directory.GetFiles(sourceDir))
            {
                authorization.ThrowIfRevoked();
                var fileName = Path.GetFileName(sourceFile);
                // 跟源目录同名的主 json（比如 versions/fabric-loader-xxx/fabric-loader-xxx.json）
                // 原样保留文件名，方便肉眼辨认这是哪个加载器的；其余文件加前缀避免互相覆盖。
                var isMainJson = fileName.Equals($"{sourceVersionId}.json", StringComparison.OrdinalIgnoreCase);
                var destFileName = isMainJson ? fileName : $"{sourceVersionId}__{fileName}";
                var destPath = Path.Combine(mergedDir, destFileName);
                // Publish only a fully copied file. A rotation during a large copy
                // cancels the stream; previously completed files remain available.
                var partialPath = destPath + ".xcl-part-" + Guid.NewGuid().ToString("N");
                try
                {
                    await using (var source = new FileStream(sourceFile, FileMode.Open, FileAccess.Read,
                                     FileShare.Read, 81920, useAsync: true))
                    await using (var target = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write,
                                     FileShare.None, 81920, useAsync: true))
                        await source.CopyToAsync(target, 81920, ct);
                    authorization.ThrowIfRevoked();
                    File.Move(partialPath, destPath, overwrite: true);
                }
                finally
                {
                    try { if (File.Exists(partialPath)) File.Delete(partialPath); }
                    catch { /* Preserve the original failure; the suffix marks any interrupted copy. */ }
                }
            }
        }

        authorization.ThrowIfRevoked();
        return mergedVersionId;
    }
}
