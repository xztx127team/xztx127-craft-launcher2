using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>原生 WPF 房间控制台。通过陶瓦本地 API 管理房间；服务与页面具有独立生命周期。</summary>
public partial class MultiplayerPage : UserControl
{
    private readonly MainWindow _owner;
    private readonly TerracottaService _terracotta = new();
    private readonly SemaphoreSlim _requestGate = new(1, 1);
    private TerracottaService.Session? _session;
    private TerracottaRoomState? _state;
    private CancellationTokenSource? _lifetime;
    private CancellationTokenSource? _operation;
    private Task? _pollTask;
    private bool _busy;
    private bool _stopPending;
    private int _activityUpdateQueued;
    private bool _stateFresh;
    private bool _pollFailed;
    private string? _rememberedJoinCode;
    private string? _shareCode;
    private string? _membersSignature;
    private long? _joinedGeneration;

    private sealed record MemberCard(string Name, string Details, string Status);

    public MultiplayerPage(MainWindow owner)
    {
        _owner = owner;
        InitializeComponent();
        CloseOnLeave.IsChecked = owner.ConfigService.Config.CloseTerracottaOnLeave;
        PlayerNameBox.Text = owner.ConfigService.Config.TerracottaPlayerName ?? "";
        PublicNodesBox.Text = owner.ConfigService.Config.TerracottaPublicNodes ?? "";
        Loaded += Page_Loaded;
        Unloaded += Page_Unloaded;
        UpdateControls();
    }

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        if (_lifetime != null) return;
        var lifetime = new CancellationTokenSource();
        _lifetime = lifetime;
        _busy = _stopPending;
        _stateFresh = false;
        TerracottaService.ActivityChanged -= OnServiceActivityChanged;
        TerracottaService.ActivityChanged += OnServiceActivityChanged;
        if (_session?.IsOwnedByLauncher == true && !TerracottaService.IsKnownSession(_session.Endpoint)) ResetConnectionView();
        if (_session != null)
        {
            LastUpdatedText.Text = XCL2.App.Services.Loc.T("Str_Legacy_80dc2ae9b29bb5b7", "正在重新读取房间状态…");
            SetNotice(XCL2.App.Services.Loc.T("Str_Legacy_40017ea152a87056", "正在同步陶瓦当前状态…"));
        }
        UpdateControls();
        _pollTask = PollStateAsync(lifetime);
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        TerracottaService.ActivityChanged -= OnServiceActivityChanged;
        var lifetime = _lifetime;
        _lifetime = null;
        _operation?.Cancel();
        // guest-ok 不返回分享码；离开页面后不能假定后台仍停留在同一房间。
        _rememberedJoinCode = null;
        _shareCode = null;
        _joinedGeneration = null;
        if (lifetime == null) return;
        lifetime.Cancel();
        _ = DisposeLifetimeAsync(lifetime, _pollTask);
        // 页面离开仅停止请求和刷新，不断开可能由其他启动器共用的联机服务。
    }

    private static async Task DisposeLifetimeAsync(CancellationTokenSource lifetime, Task? polling)
    {
        try { if (polling != null) await polling; }
        catch (OperationCanceledException) { }
        finally { lifetime.Dispose(); }
    }

    private bool IsCurrent(CancellationTokenSource lifetime)
        => ReferenceEquals(_lifetime, lifetime) && IsLoaded && !lifetime.IsCancellationRequested;

    private async Task PollStateAsync(CancellationTokenSource lifetime)
    {
        var token = lifetime.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var session = _session;
                if (session != null && !_busy && !TerracottaService.IsStoppingSoftware && await _requestGate.WaitAsync(0, token))
                {
                    try
                    {
                        var state = await _terracotta.GetStateAsync(session.Endpoint, token);
                        if (IsCurrent(lifetime) && ReferenceEquals(_session, session))
                        {
                            RenderState(state);
                            if (_pollFailed && state.Mode != TerracottaRoomMode.Exception) SetNotice(state.StatusText);
                            _pollFailed = false;
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        if (IsCurrent(lifetime) && ReferenceEquals(_session, session))
                        {
                            if (TerracottaApiClient.IsConnectionRefused(ex))
                            {
                                _terracotta.ForgetUnavailableSession(session.Endpoint);
                                ResetConnectionView();
                                SetNotice(Loc.T("Str_Multiplayer_ServiceExited", "联机服务已退出。"));
                                UpdateControls();
                                continue;
                            }
                            _stateFresh = false;
                            _pollFailed = true;
                            SetNotice(XCL2.App.Services.Loc.F("Str_Legacy_04f4e398a1bac597", "暂时无法读取联机状态：{0}。正在重试，也可以点击“刷新状态”。", (ex.Message)), true);
                            LastUpdatedText.Text = XCL2.App.Services.Loc.T("Str_Legacy_a80324586ff9bf27", "当前显示上次成功读取的状态，请等待重新连接。");
                            UpdateControls();
                        }
                    }
                    finally { _requestGate.Release(); }
                }
                await Task.Delay(TimeSpan.FromSeconds(2), token);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task RunOperationAsync(string progress, Func<CancellationToken, Task> action, string? success = null)
    {
        var lifetime = _lifetime;
        if (_busy || _stopPending || TerracottaService.IsStoppingSoftware || lifetime == null || !IsCurrent(lifetime)) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        _operation = operation;
        _busy = true;
        SetNotice(progress);
        UpdateControls();
        var entered = false;
        try
        {
            await _requestGate.WaitAsync(operation.Token);
            entered = true;
            await action(operation.Token);
            if (IsCurrent(lifetime) && success != null && _state?.Mode != TerracottaRoomMode.Exception)
                SetNotice(success);
        }
        catch (OperationCanceledException)
        {
            if (IsCurrent(lifetime))
            {
                _stateFresh = false;
                SetNotice(XCL2.App.Services.Loc.T("Str_Legacy_92101d23f1baca3b", "已取消等待。已经提交的房间操作可能仍在进行，请刷新确认实际状态。"));
            }
        }
        catch (Exception ex)
        {
            if (IsCurrent(lifetime))
            {
                _stateFresh = false;
                SetNotice(XCL2.App.Services.Loc.F("Str_Legacy_20d3c639d1538823", "操作未完成：{0}", (ex.Message)), true);
            }
            LauncherLogService.AppendLine("[陶瓦原生联机] " + ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            if (entered) _requestGate.Release();
            if (ReferenceEquals(_operation, operation)) _operation = null;
            if (IsCurrent(lifetime)) { _busy = false; UpdateControls(); }
        }
    }

    private async void StartService_Click(object sender, RoutedEventArgs e)
        => await RunOperationAsync(XCL2.App.Services.Loc.T("Str_Legacy_ab183e53fd5006fb", "正在启动或连接陶瓦服务…"), async token =>
        {
            var session = await _terracotta.LaunchNativeAsync(_owner.ConfigService.Config.TerracottaExecutablePath, token);
            token.ThrowIfCancellationRequested();
            if (_session?.Endpoint != session.Endpoint)
            {
                _rememberedJoinCode = null;
                _joinedGeneration = null;
            }
            _session = session;
            VersionText.Text = $"Terracotta {session.Version} · EasyTier {session.EasyTierVersion}";
            var state = await _terracotta.GetStateAsync(session.Endpoint, token);
            token.ThrowIfCancellationRequested();
            RenderState(state, announce: true);
        });

    private async void RefreshState_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null) return;
        await RunOperationAsync(XCL2.App.Services.Loc.T("Str_Legacy_bbd8cde565d064d3", "正在刷新联机状态…"), async token =>
        {
            var state = await _terracotta.GetStateAsync(_session.Endpoint, token);
            token.ThrowIfCancellationRequested();
            RenderState(state, announce: true);
        });
    }

    private async void CreateRoom_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null) return;
        SaveAdvancedOptions();
        var code = EmptyToNull(CreateCodeBox.Text);
        if (code != null)
        {
            if (!TerracottaProtocol.TryNormalizeRoomCode(code, out var normalized))
            { SetNotice(XCL2.App.Services.Loc.T("Str_Legacy_a565767007233bde", "自定义房间码无效，请填写完整的 U/XXXX-XXXX-XXXX-XXXX 分享码，或留空自动生成。"), true); CreateCodeBox.Focus(); return; }
            code = normalized;
        }
        var player = EmptyToNull(PlayerNameBox.Text);
        var nodes = ReadPublicNodes();
        await RunOperationAsync(XCL2.App.Services.Loc.T("Str_Legacy_eed5ace4cb6c40b6", "正在创建房间并扫描局域网世界…"), async token =>
        {
            var state = await _terracotta.CreateRoomAsync(_session.Endpoint, code, player, nodes, token);
            token.ThrowIfCancellationRequested();
            _rememberedJoinCode = null;
            RenderState(state, announce: true);
        });
    }

    private async void JoinRoom_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null) return;
        if (!TerracottaProtocol.TryNormalizeRoomCode(JoinCodeBox.Text, out var code))
        { SetNotice(XCL2.App.Services.Loc.T("Str_Legacy_fc011b412351f894", "房间码无效，请粘贴完整的 U/XXXX-XXXX-XXXX-XXXX 分享码或邀请信息。"), true); JoinCodeBox.Focus(); return; }
        JoinCodeBox.Text = code;
        SaveAdvancedOptions();
        var player = EmptyToNull(PlayerNameBox.Text);
        var nodes = ReadPublicNodes();
        await RunOperationAsync(XCL2.App.Services.Loc.T("Str_Legacy_fd3a6bb28e5f2649", "正在加入房间…"), async token =>
        {
            var state = await _terracotta.JoinRoomAsync(_session.Endpoint, code, player, nodes, token);
            token.ThrowIfCancellationRequested();
            if (state.IsGuest) { _rememberedJoinCode = code; _joinedGeneration = null; }
            RenderState(state, announce: true);
        });
    }

    private void CloseOnLeave_Click(object sender, RoutedEventArgs e)
    {
        var config = _owner.ConfigService;
        var old = config.Config.CloseTerracottaOnLeave;
        config.Config.CloseTerracottaOnLeave = CloseOnLeave.IsChecked == true;
        try { config.Save(); }
        catch (Exception ex) { CloseOnLeave.IsChecked = config.Config.CloseTerracottaOnLeave = old; SetNotice(ex.Message,true); }
    }

    private async void LeaveRoom_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null) return;
        bool left = false;
        await RunOperationAsync(XCL2.App.Services.Loc.T("Str_Legacy_dfee0dfc38e751e4", "正在断开联机…"), async token =>
        {
            var state = await _terracotta.LeaveRoomAsync(_session.Endpoint, token);
            token.ThrowIfCancellationRequested();
            _rememberedJoinCode = null;
            left = state.Mode == TerracottaRoomMode.Waiting;
            RenderState(state, announce: true);
        });
        if (left && CloseOnLeave.IsChecked == true && TerracottaService.HasOwnedSoftware)
            await StopOwnedAsync();
    }

    private void RenderState(TerracottaRoomState state, bool announce = false)
    {
        _state = state;
        _stateFresh = true;
        CurrentRoomPanel.Visibility = Visibility.Visible;
        RoomStateTitle.Text = ShortStatus(state.Mode);
        RoomStateDescription.Text = state.Mode switch
        {
            TerracottaRoomMode.Waiting => XCL2.App.Services.Loc.T("Str_Legacy_631649eb24f73cfd", "服务已就绪。创建房间，或使用朋友分享的房间码加入。"),
            TerracottaRoomMode.HostScanning => XCL2.App.Services.Loc.T("Str_Legacy_f32361923a0ff8fd", "正在寻找局域网世界。请启动 Minecraft 并在暂停菜单选择“对局域网开放”。"),
            TerracottaRoomMode.HostStarting => XCL2.App.Services.Loc.T("Str_Legacy_e5bda0544d43de0b", "已找到局域网世界，正在启动联机网络。连接就绪后即可邀请朋友。"),
            TerracottaRoomMode.Hosting => XCL2.App.Services.Loc.T("Str_Legacy_418c0528e5c919d3", "房间已开放。复制下方房间码发给朋友，保持游戏世界和陶瓦运行。"),
            TerracottaRoomMode.GuestConnecting => XCL2.App.Services.Loc.T("Str_Legacy_ff83cd3b2bf59820", "正在连接房主，请稍候。双方需要使用兼容的游戏版本和模组。"),
            TerracottaRoomMode.GuestStarting => XCL2.App.Services.Loc.F("Str_Legacy_2090d305f31f01f9", "正在建立联机网络。{0}", ((string.IsNullOrWhiteSpace(state.DifficultyText) ? "" : "\n" + state.DifficultyText))),
            TerracottaRoomMode.Joined => XCL2.App.Services.Loc.T("Str_Legacy_a71c8f2767e87ee3", "已连接房间。在游戏多人游戏列表寻找世界，也可使用下方地址直接连接。"),
            TerracottaRoomMode.Exception => state.Failure == null ? XCL2.App.Services.Loc.T("Str_Legacy_dd45e797f2debd7e", "陶瓦报告了异常，请查看联机日志。") : XCL2.App.Services.Loc.F("Str_Legacy_df59ae48ab7636ee", "{0}\n修复建议：{1}", (state.Failure.Message), (state.Failure.RepairSteps)),
            _ => XCL2.App.Services.Loc.F("Str_Legacy_214efab324ff11a8", "当前陶瓦版本返回了暂不支持的状态（{0}）。可以刷新或打开程序查看。", (state.StateName))
        };
        if (state.Mode == TerracottaRoomMode.Joined)
        {
            // index-profile_index 在同一已连接房间中保持不变；核心被其他客户端切换房间后不能复用旧码。
            var generation = state.Index - (state.ProfileIndex ?? 0);
            if (_joinedGeneration.HasValue && _joinedGeneration.Value != generation) _rememberedJoinCode = null;
            _joinedGeneration = generation;
        }
        else _joinedGeneration = null;
        if (state.Mode == TerracottaRoomMode.Waiting) _rememberedJoinCode = null;
        if (state.IsGuest && !string.IsNullOrWhiteSpace(state.RoomCode)) _rememberedJoinCode = state.RoomCode;
        _shareCode = EmptyToNull(state.RoomCode) ?? (state.IsGuest ? _rememberedJoinCode : null);
        ShareCodeBox.Text = _shareCode ?? "";
        ShareCodePanel.Visibility = _shareCode == null ? Visibility.Collapsed : Visibility.Visible;
        ConnectAddressBox.Text = state.ConnectAddress ?? "";
        ConnectAddressPanel.Visibility = string.IsNullOrWhiteSpace(state.ConnectAddress) ? Visibility.Collapsed : Visibility.Visible;
        var memberSignature = string.Join("\n", state.Members.Select(member => member.MachineId + "|" + member.Name + "|" + member.Vendor + "|" + member.Role));
        if (_membersSignature != memberSignature)
        {
            _membersSignature = memberSignature;
            MembersList.ItemsSource = state.Members.Select(member => new MemberCard(
                string.IsNullOrWhiteSpace(member.Name) ? "未命名玩家" : member.Name,
                string.IsNullOrWhiteSpace(member.Vendor) ? XCL2.App.Services.Loc.T("Str_Legacy_2564c33886ed326d", "陶瓦联机成员") : XCL2.App.Services.Loc.F("Str_Legacy_26154b967650b33d", "客户端：{0}", (member.Vendor)),
                member.RoleText)).ToArray();
        }
        MembersTitle.Text = XCL2.App.Services.Loc.F("Str_Legacy_e809327d7d06516a", "房间成员 · {0}", (state.Members.Count));
        MembersSection.Visibility = state.Members.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        LastUpdatedText.Text = XCL2.App.Services.Loc.F("Str_Legacy_d225cdfc99f29aad", "{0:HH:mm:ss} 更新 · 每 2 秒自动刷新", (DateTime.Now));
        if (state.Mode == TerracottaRoomMode.Exception)
            SetNotice(state.Failure?.Title ?? XCL2.App.Services.Loc.T("Str_Legacy_0e44cb8866cf1d64", "陶瓦服务报告了异常。"), true);
        else if (announce) SetNotice(state.StatusText);
        UpdateControls();
    }

    private void UpdateControls()
    {
        var stopping = _stopPending || TerracottaService.IsStoppingSoftware;
        var busy = _busy || stopping;
        var configured = _owner.ConfigService.Config.TerracottaExecutablePath;
        var customExists = !string.IsNullOrWhiteSpace(configured) && File.Exists(configured);
        var executableReady = customExists || TerracottaService.HasEmbeddedExecutable;
        ExecutableStatusText.Text = customExists ? XCL2.App.Services.Loc.F("Str_Legacy_672124464b7f5458", "当前程序：{0}", (configured)) : TerracottaService.HasEmbeddedExecutable
            ? XCL2.App.Services.Loc.T("Str_Legacy_0cfa96c1953c50c6", "使用内置陶瓦 0.4.2，可直接在此管理联机房间。")
            : XCL2.App.Services.Loc.T("Str_Legacy_586629ebd9f85a87", "当前构建未携带陶瓦程序，请从“程序选项”选择官方可执行文件。");
        StartServiceButton.Content = _session == null ? XCL2.App.Services.Loc.T("Str_Legacy_32504f6eb896de9e", "启动联机") : XCL2.App.Services.Loc.T("Str_Legacy_ed470407c4046d93", "重新连接服务");
        StartServiceButton.IsEnabled = !busy && executableReady;
        OpenProgramButton.IsEnabled = !busy && executableReady;
        ExecutableOptionsButton.IsEnabled = !busy;
        RefreshStateButton.IsEnabled = !busy && _session != null;
        ReadLogButton.IsEnabled = !busy && _session != null;
        StopSoftwareButton.IsEnabled = !busy && TerracottaService.HasOwnedSoftware;
        StopSoftwareButton.Content = stopping ? Loc.T("Str_Multiplayer_Stopping", "正在停止联机软件…")
            : "关闭陶瓦联机程序";
        AttachedServiceHint.Visibility = _session is { IsOwnedByLauncher: false } ? Visibility.Visible : Visibility.Collapsed;
        CancelOperationButton.Visibility = busy && !stopping ? Visibility.Visible : Visibility.Collapsed;
        RoomForms.IsEnabled = !busy && _session != null && _stateFresh && _state?.Mode == TerracottaRoomMode.Waiting;
        LeaveRoomButton.IsEnabled = !busy && _session != null && _stateFresh && _state?.Mode is not (null or TerracottaRoomMode.Waiting or TerracottaRoomMode.Unknown);
        LeaveRoomButton.Content = _state?.Mode == TerracottaRoomMode.HostScanning ? XCL2.App.Services.Loc.T("Str_Legacy_fb199baf39310d60", "停止扫描") : _state?.IsHost == true ? XCL2.App.Services.Loc.T("Str_Legacy_f78ef61ae7ee6b0c", "关闭房间") : XCL2.App.Services.Loc.T("Str_Legacy_1d9de6122f323856", "断开联机");
        ShareCodePanel.IsEnabled = _stateFresh && !busy;
        ConnectAddressPanel.IsEnabled = _stateFresh && !busy;
        ServiceStatusText.Text = busy ? XCL2.App.Services.Loc.T("Str_Legacy_60244296ad9c638a", "正在处理…") : _session == null ? XCL2.App.Services.Loc.T("Str_Legacy_2f4df5f644754fd3", "尚未启动") : !_stateFresh ? XCL2.App.Services.Loc.T("Str_Legacy_e3acb01213f49765", "状态待刷新") : !_session.IsOwnedByLauncher ? Loc.T("Str_Multiplayer_AttachedService", "已连接外部服务") : ShortStatus(_state?.Mode ?? TerracottaRoomMode.Unknown);
    }

    private static string ShortStatus(TerracottaRoomMode mode) => mode switch
    {
        TerracottaRoomMode.Waiting => XCL2.App.Services.Loc.T("Str_Legacy_3cfac9074eb14617", "服务已就绪"),
        TerracottaRoomMode.HostScanning => XCL2.App.Services.Loc.T("Str_Legacy_02f9b924d1cb2000", "正在扫描世界"),
        TerracottaRoomMode.HostStarting => XCL2.App.Services.Loc.T("Str_Legacy_4bb40bea28e6f825", "正在创建房间"),
        TerracottaRoomMode.Hosting => XCL2.App.Services.Loc.T("Str_Legacy_534326d880193709", "房间已开放"),
        TerracottaRoomMode.GuestConnecting => XCL2.App.Services.Loc.T("Str_Legacy_d31fe6e98d9ab9a5", "正在连接房主"),
        TerracottaRoomMode.GuestStarting => XCL2.App.Services.Loc.T("Str_Legacy_1d1546bd26f1d250", "正在建立通道"),
        TerracottaRoomMode.Joined => XCL2.App.Services.Loc.T("Str_Legacy_35f218e534bf171f", "已加入房间"),
        TerracottaRoomMode.Exception => XCL2.App.Services.Loc.T("Str_Legacy_d636d08be211e3db", "联机异常"),
        _ => XCL2.App.Services.Loc.T("Str_Legacy_7886e4324e95894a", "状态待确认")
    };

    private void SetNotice(string text, bool warning = false)
    {
        NoticeText.Text = text;
        NoticeText.SetResourceReference(TextBlock.ForegroundProperty, warning ? "DangerBrush" : "TextSecondaryBrush");
    }

    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private IReadOnlyList<string> ReadPublicNodes() => PublicNodesBox.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Trim()).Where(line => line.Length > 0).Distinct(StringComparer.Ordinal).ToArray();

    private void SaveAdvancedOptions()
    {
        var config = _owner.ConfigService.Config;
        if (config.TerracottaPlayerName == PlayerNameBox.Text && config.TerracottaPublicNodes == PublicNodesBox.Text) return;
        config.TerracottaPlayerName = PlayerNameBox.Text;
        config.TerracottaPublicNodes = PublicNodesBox.Text;
        PersistConfig();
    }

    private void PersistConfig()
    {
        try { _owner.ConfigService.Save(); }
        catch (Exception ex)
        {
            ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_f9fe717210205682", "设置已在当前会话应用，但未能保存：{0}", (ex.Message)));
            LauncherLogService.AppendLine("[陶瓦设置保存] " + ex.GetType().Name);
        }
    }

    private void AdvancedOptions_LostFocus(object sender, RoutedEventArgs e) => SaveAdvancedOptions();
    private void ResetPublicNodes_Click(object sender, RoutedEventArgs e) { PublicNodesBox.Clear(); SaveAdvancedOptions(); SetNotice(XCL2.App.Services.Loc.T("Str_Legacy_e7858b8d746c1888", "已恢复默认节点，下次创建或加入房间时生效。")); }
    private void CancelOperation_Click(object sender, RoutedEventArgs e) { _operation?.Cancel(); SetNotice(XCL2.App.Services.Loc.T("Str_Legacy_a5fcdd3a683a3b47", "正在取消等待…")); }

    private void PasteRoomCode_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!Clipboard.ContainsText()) return;
            var pasted = Clipboard.GetText().Trim();
            var inviteCode = pasted.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(line => line.StartsWith("房间码：", StringComparison.Ordinal) || line.StartsWith("房间码:", StringComparison.Ordinal));
            JoinCodeBox.Text = inviteCode == null ? pasted : inviteCode[4..].Trim();
        }
        catch (Exception ex) { SetNotice(XCL2.App.Services.Loc.F("Str_Legacy_1d4f46de251c4d24", "读取剪贴板失败：{0}", (ex.Message)), true); }
    }

    private void CopyText(string? text, string success)
    {
        if (string.IsNullOrWhiteSpace(text)) { SetNotice(XCL2.App.Services.Loc.T("Str_Legacy_c485744e893d0919", "当前没有可复制的内容。")); return; }
        try { Clipboard.SetText(text); ToastService.ShowSuccess(success); }
        catch (Exception ex) { SetNotice(XCL2.App.Services.Loc.F("Str_Legacy_68bee5e32a81c13c", "复制失败：{0}", (ex.Message)), true); }
    }
    private void CopyRoomCode_Click(object sender, RoutedEventArgs e) => CopyText(_shareCode, "已复制房间码");
    private void CopyInvitation_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_shareCode)) { SetNotice(XCL2.App.Services.Loc.T("Str_Legacy_5c3a3294978ed6d6", "当前还没有可分享的房间码。")); return; }
        CopyText(XCL2.App.Services.Loc.F("Str_Legacy_085d88e2a53d35c7", "一起加入陶瓦联机房间！\n房间码：{0}\n在启动器的陶瓦联机页面选择“加入房间”，请保持游戏版本和模组兼容。", (_shareCode)), "已复制邀请信息");
    }
    private void CopyAddress_Click(object sender, RoutedEventArgs e) => CopyText(ConnectAddressBox.Text, "已复制连接地址");
    private void CopyLog_Click(object sender, RoutedEventArgs e) => CopyText(LogTextBox.Text, "已复制日志");

    private async void ReadLog_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null) return;
        LogPanel.IsExpanded = true;
        await RunOperationAsync(XCL2.App.Services.Loc.T("Str_Legacy_465e58bf5d3a5ccc", "正在读取联机日志…"), async token =>
        {
            var log = await _terracotta.ReadLogAsync(_session.Endpoint, token);
            token.ThrowIfCancellationRequested();
            LogTextBox.Text = DiagnosticRedactionService.Sanitize(log, 60000);
            LogTextBox.ScrollToEnd();
        }, XCL2.App.Services.Loc.T("Str_Legacy_549206455b4a3829", "联机日志已更新。"));
    }

    private async void OpenProgram_Click(object sender, RoutedEventArgs e)
    {
        var executable = _owner.ConfigService.Config.TerracottaExecutablePath;
        await RunOperationAsync(Loc.T("Str_Legacy_e1bef2c0b0442024", "正在打开陶瓦程序…"), async token =>
        {
            await Task.Run(() => _terracotta.Launch(executable), token);
            try
            {
                // Also obtain the official control endpoint so a delegated background core remains manageable.
                var session = await _terracotta.LaunchNativeAsync(executable, token);
                token.ThrowIfCancellationRequested();
                _session = session;
                VersionText.Text = $"Terracotta {session.Version} · EasyTier {session.EasyTierVersion}";
                var state = await _terracotta.GetStateAsync(session.Endpoint, token);
                token.ThrowIfCancellationRequested();
                RenderState(state, announce: true);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                SetNotice(Loc.F("Str_Multiplayer_ProgramOnly", "已打开陶瓦程序，但尚未连接房间接口：{0}", ex.Message), true);
            }
        });
    }

    private void OnServiceActivityChanged()
    {
        if (Dispatcher.HasShutdownStarted || Interlocked.Exchange(ref _activityUpdateQueued, 1) != 0) return;
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            Interlocked.Exchange(ref _activityUpdateQueued, 0);
            if (!IsLoaded) return;
            if (_session?.IsOwnedByLauncher == true && !TerracottaService.IsKnownSession(_session.Endpoint))
            {
                ResetConnectionView();
                if (!_stopPending && !TerracottaService.IsStoppingSoftware) SetNotice(Loc.T("Str_Multiplayer_ServiceExited", "联机服务已退出。"));
            }
            UpdateControls();
        }));
    }

    private void ResetConnectionView()
    {
        _session = null; _state = null; _stateFresh = false; _pollFailed = false;
        _rememberedJoinCode = _shareCode = _membersSignature = null;
        _joinedGeneration = null;
        CurrentRoomPanel.Visibility = Visibility.Collapsed;
        MembersList.ItemsSource = null;
        ShareCodeBox.Clear(); ConnectAddressBox.Clear(); LogTextBox.Clear();
        LastUpdatedText.Text = "";
        VersionText.SetResourceReference(TextBlock.TextProperty, "Str_Legacy_65b7cc2b273a3810");
    }

    private async void StopSoftware_Click(object sender, RoutedEventArgs e) => await StopOwnedAsync();

    private async Task StopOwnedAsync()
    {
        if (_busy || _stopPending || TerracottaService.IsStoppingSoftware) return;
        if (!TerracottaService.HasOwnedSoftware)
        {
            SetNotice(Loc.T("Str_Multiplayer_StopUnavailable", "没有可停止的自有联机服务或程序窗口。"));
            return;
        }
        _stopPending = true; _busy = true;
        SetNotice(Loc.T("Str_Multiplayer_Stopping", "正在停止联机软件…"));
        UpdateControls();
        var entered = false;
        try
        {
            // An explicit stop survives navigation; page cancellation only stops polling and ordinary requests.
            await _requestGate.WaitAsync();
            entered = true;
            var result = await _terracotta.StopOwnedSoftwareAsync();
            if (_session?.IsOwnedByLauncher == true && !TerracottaService.IsKnownSession(_session.Endpoint)) ResetConnectionView();
            if (!IsLoaded) return;
            if (!result.Completed)
            {
                var message = Loc.F("Str_Multiplayer_StopIncomplete", "部分联机软件尚未停止：\n{0}", string.Join("\n", result.Errors));
                SetNotice(message, true);
                await MessageBoxDialog.ShowWarningAsync(message, Loc.T("Str_Multiplayer_StopSoftware", "停止联机软件"));
            }
            else SetNotice(result.HadOwnedTargets ? Loc.T("Str_Multiplayer_Stopped", "本启动器管理的联机软件已停止。")
                : Loc.T("Str_Multiplayer_StopUnavailable", "没有可停止的自有联机服务或程序窗口。"));
        }
        catch (Exception ex)
        {
            LauncherLogService.AppendLine("[陶瓦停止] " + ex);
            if (IsLoaded)
            {
                var message = Loc.F("Str_Multiplayer_StopFailed", "停止联机软件失败：{0}", ex.Message);
                SetNotice(message, true);
                await MessageBoxDialog.ShowWarningAsync(message, Loc.T("Str_Multiplayer_StopSoftware", "停止联机软件"));
            }
        }
        finally
        {
            if (entered) _requestGate.Release();
            _stopPending = false; _busy = false;
            if (IsLoaded) UpdateControls();
        }
    }

    private void ExecutableOptions_Click(object sender, RoutedEventArgs e)
    {
        if (ExecutableOptionsButton.ContextMenu == null) return;
        ExecutableOptionsButton.ContextMenu.PlacementTarget = ExecutableOptionsButton;
        ExecutableOptionsButton.ContextMenu.IsOpen = true;
    }

    private void BrowseExecutable_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = XCL2.App.Services.Loc.T("Str_Legacy_6f82e40f4f0e154a", "选择陶瓦联机可执行文件"), Filter = XCL2.App.Services.Loc.T("Str_Legacy_7654f36f837d0f58", "可执行文件|*.exe") };
        if (dialog.ShowDialog() != true) return;
        _owner.ConfigService.Config.TerracottaExecutablePath = dialog.FileName;
        PersistConfig();
        InvalidateSession();
    }

    private void ResetExecutable_Click(object sender, RoutedEventArgs e)
    {
        _owner.ConfigService.Config.TerracottaExecutablePath = null;
        PersistConfig();
        InvalidateSession();
    }

    private void InvalidateSession()
    {
        _session = null;
        _state = null;
        _stateFresh = false;
        _shareCode = _rememberedJoinCode = null;
        _membersSignature = null;
        _joinedGeneration = null;
        CurrentRoomPanel.Visibility = Visibility.Collapsed;
        SetNotice(XCL2.App.Services.Loc.T("Str_Legacy_7b57c592c1482b85", "程序选项已更新。点击“启动联机”连接所选程序。已有房间不会因切换程序选项而自动断开。"));
        UpdateControls();
    }
}
