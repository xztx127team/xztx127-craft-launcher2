using System.IO;
using System.Text.Json;
using XCL2.App.Models;

namespace XCL2.App.Services;

public partial class AiAssistantService
{
    private sealed record ToolboxOutcome(AiToolResult Result, bool Denied, bool UsedWorkspace);

    private async Task<ToolboxOutcome> DispatchToolboxAsync(JsonElement request, AiWorkModeContext mode,
        string recipient, Action<AiAssistantActivity> report, CancellationToken ct,
        bool tokenSaving, ISet<string> disclosedDetails, IReadOnlySet<string> seenByModel)
    {
        var action = AiControlProtocol.String(request, "action");
        bool searching = action == AiToolboxProtocol.Search;
        var name = AiControlProtocol.String(request, "name") ?? "";
        var activity = new AiAssistantActivity
        {
            Kind = AiActivityKind.Tool, Status = AiActivityStatus.Running,
            Title = searching ? "查找 AI 工具" : action == AiToolboxProtocol.Detail ? "读取工具说明 · " + name : "AI 工具 · " + name
        };
        // Invocation data remains inside the collapsed activity card, not normal chat.
        var invocation = request.GetRawText();
        activity.Command = invocation.Length > 12000 ? invocation[..12000] + "…" : invocation;
        report(activity);
        bool approvedWorkspace = false;
        ToolboxOutcome Finish(AiToolResult result, AiActivityStatus status)
        {
            activity.Details = result.Message.Length <= 1800 ? result.Message : result.Message[..1800] + "\n（结果预览已截断）";
            activity.Status = status;
            activity.CompletedUtc = DateTime.UtcNow;
            report(activity);
            return new(result, status == AiActivityStatus.Denied, approvedWorkspace);
        }
        AiAssistantConfig LiveConfig() => _persistUsage ? ConfigService.Active?.Config.AiAssistant ?? _config : _config;
        try
        {
            ct.ThrowIfCancellationRequested();
            AiRequestEndpointScope.Current.Value?.DemandUnchanged(_config);
            using var authority = AiAuthorizationSnapshot.EnterToolScope(LiveConfig);
            var config = LiveConfig();
            if (mode.EffectiveMode == AiWorkMode.Chat) throw new UnauthorizedAccessException(mode.DeniedMessage);
            if (!config.Enabled || config.EffectivePseudoAiMode || config.CommandPermissions?.Post == false)
                throw new UnauthorizedAccessException("AI 工具权限已关闭。");
            if (searching)
            {
                int Number(string key, int fallback) => request.TryGetProperty(key, out var v) ? v.GetInt32() : fallback;
                return Finish(AiToolResult.Text(AiToolRegistry.Default.Search(AiControlProtocol.String(request, "query"),
                    AiControlProtocol.String(request, "category"), Number("offset", 0), Number("limit", 12), compact: tokenSaving, config: config)), AiActivityStatus.Completed);
            }
            if (!AiToolRegistry.Default.TryGet(name, out var tool)) throw new ArgumentException("未找到工具：" + name);
            if (!AiToolPreferences.IsEnabled(config, name))
                throw new UnauthorizedAccessException("工具已在工具列表中禁用：" + name);
            if (action == AiToolboxProtocol.Detail)
            {
                // Reading tool documentation never grants permission to execute it.
                var fullDescription = AiToolRegistry.Default.Detail(name);
                disclosedDetails.Add(name);
                return Finish(AiToolResult.Text(fullDescription), AiActivityStatus.Completed);
            }
            if (!seenByModel.Contains(name))
                return Finish(AiToolResult.Text("工具尚未获取完整说明。请先调用 xcl2_tool_details（或 tool_detail），name=" + name + "，确认参数与权限后再执行。"), AiActivityStatus.Failed);
            var args = request.GetProperty("arguments");
            tool.ValidateArguments(args);
            void DemandMode()
            {
                var current = mode.EffectiveMode;
                if (current == AiWorkMode.Chat || current == AiWorkMode.Plan && tool.Scope is not (AiToolScope.Pure or AiToolScope.WorkspaceRead))
                    throw new UnauthorizedAccessException(mode.DeniedMessage);
                if (!AiToolPreferences.IsEnabled(LiveConfig(), name))
                    throw new UnauthorizedAccessException("工具已在工具列表中禁用：" + name);
                AiAuthorizationSnapshot.DemandCurrent();
            }
            DemandMode();
            string? root = null;
            AiMediaTools.CaptureTarget? captureTarget = null;
            bool usesWorkspace = tool.Scope != AiToolScope.Pure;
            if (usesWorkspace)
            {
                var roots = AiFileAccessService.GetApprovedRoots();
                var selection = AiControlProtocol.String(request, "workspace");
                root = selection == null ? roots.FirstOrDefault() : roots.FirstOrDefault(candidate =>
                    string.Equals(Path.TrimEndingDirectorySeparator(candidate), Path.TrimEndingDirectorySeparator(selection), StringComparison.OrdinalIgnoreCase));
                if (root == null) throw new ArgumentException("请在 AI 设置中选择工作目录，或从已批准的工作目录中选择 workspace。");
                if ((tool.Scope is AiToolScope.Workspace or AiToolScope.Media) && config.CommandPermissions?.Create == false)
                    throw new UnauthorizedAccessException("创建文件权限已关闭。");
                if (config.CommandPermissions?.Read == false)
                    throw new UnauthorizedAccessException("读取文件权限已关闭。");

                var impact = name switch
                {
                    "capture_screenshot" => "截取指定目标的当前画面，保存截图，并将截图像素发送给下面的模型。",
                    "record_screen" => "录制指定目标的画面，在工作目录内保存无声 MP4；模型将收到视频路径。",
                    "view_image" => "读取指定图片，并将图片像素发送给下面的模型。",
                    _ when tool.Scope == AiToolScope.WorkspaceRead => "读取工作目录内的数据，并将工具结果发送给下面的模型。",
                    _ => "在工作目录中生成新文件，并将工具结果发送给下面的模型。"
                };
                if (tool.Scope == AiToolScope.Media && !args.TryGetProperty("target", out _)) impact += " 默认目标为启动器窗口。";
                var detail = $"{impact}\n\n工具：{name}\n用途：{tool.Description}\n模型：{recipient}\n工作目录：{root}\n参数：\n{ApprovalArguments(args)}";
                activity.Status = AiActivityStatus.Pending;
                activity.Details = impact;
                report(activity);
                var ui = System.Windows.Application.Current?.Dispatcher;
                bool Confirm()
                {
                    if (tool.Scope == AiToolScope.Media)
                    {
                        captureTarget = AiMediaTools.ResolveCaptureTarget(args);
                        detail += "\n实际捕获目标：" + captureTarget.Label;
                    }
                    return ConfirmAccessRequest?.Invoke("允许 AI 使用 " + name + "？", detail) == true;
                }
                bool accepted = ui != null && !ui.CheckAccess()
                    ? await ui.InvokeAsync(Confirm, System.Windows.Threading.DispatcherPriority.Normal, ct) : Confirm();
                ct.ThrowIfCancellationRequested();
                DemandMode();
                if (!accepted) throw new UnauthorizedAccessException("用户未批准 " + name + "，本轮工具调用已停止。");
                approvedWorkspace = true;
                activity.Status = AiActivityStatus.Running;
                report(activity);
            }

            // Capture can run for many seconds. Revoke its token when grants change during recording.
            using var running = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using var monitor = tool.Scope == AiToolScope.Media ? new Timer(_ =>
            {
                try { DemandMode(); }
                catch { try { running.Cancel(); } catch (ObjectDisposedException) { } catch (AggregateException) { } }
            }, null, TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(250)) : null;
            AiToolResult result;
            try { result = await tool.ExecuteAsync(new AiToolContext(root, captureTarget), args, running.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && running.IsCancellationRequested)
            { throw new UnauthorizedAccessException(AiAuthorizationSnapshot.ChangedMessage); }
            ct.ThrowIfCancellationRequested();
            DemandMode();
            return Finish(result, AiActivityStatus.Completed);
        }
        catch (OperationCanceledException) { throw; }
        catch (UnauthorizedAccessException ex) { return Finish(AiToolResult.Text(ex.Message), AiActivityStatus.Denied); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { return Finish(AiToolResult.Text("工具执行失败：" + ex.Message), AiActivityStatus.Failed); }
    }

    private static string ApprovalArguments(JsonElement args)
    {
        var lines = args.EnumerateObject().Select(p =>
        {
            var value = JsonSerializer.Serialize(p.Value, AiToolResult.JsonOptions);
            // These fields contain text for the transformation, never a file, directory or archive member name.
            if (p.Name is ("find" or "replacement" or "text" or "query") && value.Length > 500)
                value = value[..500] + $"…（文本共 {value.Length} 字符）";
            return p.Name + " = " + value;
        });
        var detail = string.Join("\n", lines.DefaultIfEmpty("（使用默认参数）"));
        if (detail.Length > 12_000)
            throw new ArgumentException("参数过多，无法完整显示本次涉及的路径。请拆分成较小的工具调用。");
        return detail;
    }
}
