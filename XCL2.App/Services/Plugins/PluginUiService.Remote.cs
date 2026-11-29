using System.Collections.Immutable;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace XCL2.App.Services.Plugins;

/// <summary>Serializable UI: text or a text button. Callback code stays in the plugin process.</summary>
public sealed record PluginDeclarativeUiNode(string Text, Func<CancellationToken, Task>? OnClick = null);

public sealed partial class PluginUiService
{
    private void RequireInProcessUi(string operation)
    {
        if (_context.Remote != null)
            throw new PluginOperationException("UnsupportedAcrossProcess", operation +
                " 使用 WPF 对象或任意 UI 委托，无法跨进程共享。请改用 RegisterDeclarativePanel / RegisterDeclarativeDialog / RegisterDeclarativePage、按钮或选项接口。");
    }

    private async Task InvokeRemoteUiAsync(Func<Task> callback, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); _context.EnsureActive();
        if (Dispatcher.CheckAccess()) await callback();
        else await Dispatcher.InvokeAsync(callback).Task.Unwrap().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }

    private IDisposable RegisterRemoteButton(PluginRemoteClient remote, PluginButtonDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition); ArgumentNullException.ThrowIfNull(definition.OnClick);
        var callbackId = remote.RegisterCallback(async (payload, ct) =>
        {
            var target = payload.TryGetProperty("target", out var supplied) ? supplied.GetString() ?? definition.Target : definition.Target;
            await InvokeRemoteUiAsync(() => definition.OnClick(new PluginUiContext(_context, target)), ct).ConfigureAwait(false);
            return true;
        });
        return _context.Track(remote.RegisterRemote("ui.registerButton", new
        { definition.Id, definition.Text, definition.Target, definition.Description, definition.Order, callbackId }, callbackId));
    }

    private IDisposable RegisterRemoteOption(PluginRemoteClient remote, string method, PluginOptionDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Validate != null || definition.OnChanged != null)
            throw new PluginOperationException("UnsupportedAcrossProcess", "带 Validate / OnChanged 委托的旧选项不可直接跨进程。请使用内置类型/范围校验，并通过 Config 读取保存值或用按钮提交修改。");
        if (!Enum.IsDefined(definition.Kind) || !double.IsFinite(definition.Minimum) ||
            !double.IsFinite(definition.Maximum) || definition.Minimum > definition.Maximum)
            throw new ArgumentException("选项类型或数值范围无效。", nameof(definition));
        ArgumentNullException.ThrowIfNull(definition.Choices);
        var choices = definition.Choices.ToArray();
        if (choices.Any(choice => choice == null || string.IsNullOrWhiteSpace(choice.Value) || string.IsNullOrWhiteSpace(choice.Label)) ||
            choices.Select(choice => choice.Value).Distinct(StringComparer.Ordinal).Count() != choices.Length ||
            definition.Kind == PluginOptionKind.Choice && choices.Length == 0)
            throw new ArgumentException("下拉选项必须具有不重复的非空 Value 和 Label。", nameof(definition));
        definition = definition with { Choices = Array.AsReadOnly(choices) };
        var value = DefaultValue(definition);
        if (ValueError(definition, value) is { } error) throw new ArgumentException(error, nameof(definition));
        return _context.Track(remote.RegisterRemote(method, new
        {
            definition.Id, definition.Title, definition.Target, definition.Description, definition.Order,
            definition.ConfigKey, definition.Kind, DefaultValue = value, definition.Choices,
            definition.Minimum, definition.Maximum
        }));
    }

    public IDisposable RegisterDeclarativePanel(string id, IReadOnlyList<PluginDeclarativeUiNode> content,
        string target = PluginUiTargets.PluginSettings, int order = 0)
    {
        var nodes = FreezeContent(content);
        if (_context.Remote is { } remote)
            return RegisterDeclarativeRemote(remote, "ui.registerPanel", nodes, data => new { id, target, order, content = data });
        return RegisterPanel(new PluginPanelDefinition { Id = id, Target = target, Order = order, CreateContent = _ => LocalContent(nodes) });
    }

    public IDisposable RegisterDeclarativeDialog(string id, string title, IReadOnlyList<PluginDeclarativeUiNode> content,
        double width = 560, bool dismissOnEscape = true, bool dismissOnBackgroundClick = false)
    {
        var nodes = FreezeContent(content);
        if (_context.Remote is { } remote)
            return RegisterDeclarativeRemote(remote, "ui.registerDialog", nodes,
                data => new { id, title, content = data, width, dismissOnEscape, dismissOnBackgroundClick });
        return RegisterDialog(new PluginDialogDefinition
        { Id = id, Title = title, Width = width, DismissOnEscape = dismissOnEscape, DismissOnBackgroundClick = dismissOnBackgroundClick, CreateContent = _ => LocalContent(nodes) });
    }

    public IDisposable RegisterDeclarativePage(string id, string title, IReadOnlyList<PluginDeclarativeUiNode> content,
        bool showInSimplifiedMode = false, ImmutableArray<string> languages = default, int order = 0)
    {
        var nodes = FreezeContent(content);
        if (_context.Remote is { } remote)
            return RegisterDeclarativeRemote(remote, "ui.registerPage", nodes,
                data => new { id, title, content = data, showInSimplifiedMode, languages = languages.IsDefault ? ImmutableArray<string>.Empty : languages, order });
        return RegisterNavigationPage(new(id, title, _ => LocalContent(nodes), showInSimplifiedMode, languages, order));
    }

    private static PluginDeclarativeUiNode[] FreezeContent(IReadOnlyList<PluginDeclarativeUiNode> content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Count > 64) throw new ArgumentException("声明式界面最多包含 64 项。", nameof(content));
        var nodes = content.ToArray();
        if (nodes.Any(node => node == null || node.Text == null || node.Text.Length > 16384))
            throw new ArgumentException("声明式界面文字不能为空或超过 16384 字符。", nameof(content));
        return nodes;
    }

    private IDisposable RegisterDeclarativeRemote(PluginRemoteClient remote, string method,
        PluginDeclarativeUiNode[] nodes, Func<object[], object> arguments)
    {
        var callbacks = new List<string>();
        try
        {
            var data = nodes.Select(node =>
            {
                if (node.OnClick == null) return (object)new { type = "text", text = node.Text };
                var callbackId = remote.RegisterCallback(async (_, ct) =>
                {
                    await InvokeRemoteUiAsync(() => node.OnClick(ct), ct).ConfigureAwait(false);
                    return true;
                });
                callbacks.Add(callbackId);
                return new { type = "button", text = node.Text, callbackId };
            }).ToArray();
            return _context.Track(remote.RegisterRemote(method, arguments(data), callbacks.ToArray()));
        }
        catch { foreach (var callback in callbacks) remote.RemoveCallback(callback); throw; }
    }

    private FrameworkElement LocalContent(IEnumerable<PluginDeclarativeUiNode> nodes)
    {
        var panel = new StackPanel();
        foreach (var node in nodes)
        {
            if (node.OnClick == null)
                panel.Children.Add(new TextBlock { Text = node.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) });
            else
            {
                var button = new Button { Content = node.Text, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 8) };
                button.Click += async (_, _) =>
                {
                    try { await node.OnClick(_context.Stopping); }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { _context.Log("DeclarativeUiCallbackFailed: " + ex.GetType().Name); }
                };
                panel.Children.Add(button);
            }
        }
        return panel;
    }
}
