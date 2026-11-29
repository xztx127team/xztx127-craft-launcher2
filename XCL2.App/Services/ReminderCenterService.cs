using System.Windows;

namespace XCL2.App.Services;

public sealed record LauncherReminder(string Key, string Title, string Description,
    string? ActionLabel, Func<Task>? Action, DateTime CreatedAt, bool IsRead = false,
    string? SecondaryLabel = null, Func<Task>? SecondaryAction = null)
{
    // Identity survives read-state copies; old cards cannot execute a replacement's action.
    public Guid Id { get; init; } = Guid.NewGuid();
    public bool IsFloating { get; init; }
    internal Action? OnRemoved { get; init; }
    public bool IsTransient { get; init; }
    public ToastService.ToastKind Kind { get; init; }
    public double LifetimeSeconds { get; init; } = 3;
}

/// <summary>先显示非模态提示，未处理的提示收进现有通知中心；动作只允许领取一次。</summary>
public static class ReminderCenterService
{
    private static readonly List<LauncherReminder> Messages = new();
    private static readonly HashSet<string> Dismissed = new(StringComparer.Ordinal);
    private static readonly Queue<string> DismissedOrder = new();
    public static event Action? Changed;
    public static IReadOnlyList<LauncherReminder> Items => Messages.Where(message => !message.IsFloating).ToArray();
    public static int UnreadCount => Messages.Count(message => !message.IsFloating && !message.IsRead);

    public static void Publish(string key, string title, string description,
        string? actionLabel = null, Func<Task>? action = null,
        string? secondaryLabel = null, Func<Task>? secondaryAction = null, bool initiallyRead = false,
        bool showToast = true, ToastService.ToastKind kind = ToastService.ToastKind.Info, Action? onRemoved = null) => OnUi(() =>
        PublishCore(new(key, title, description, actionLabel, action, DateTime.Now, initiallyRead, secondaryLabel, secondaryAction)
            { Kind = kind, OnRemoved = onRemoved }, showToast));

    internal static void PublishToast(string key, string title, string description, ToastService.ToastKind kind,
        double lifetimeSeconds, string? actionLabel = null, Func<Task>? action = null,
        string? secondaryLabel = null, Func<Task>? secondaryAction = null) => OnUi(() =>
        PublishCore(new(key, title, description, actionLabel, action, DateTime.Now, false, secondaryLabel, secondaryAction)
            { Kind = kind, LifetimeSeconds = lifetimeSeconds, IsTransient = true }, showToast: true));

    private static void PublishCore(LauncherReminder reminder, bool showToast)
    {
        if (string.IsNullOrWhiteSpace(reminder.Key) || Dismissed.Contains(reminder.Key)) return;
        var previous = Messages.Find(message => message.Key == reminder.Key);
        if (previous != null)
        {
            if (previous.Title == reminder.Title && previous.Description == reminder.Description &&
                previous.Action == reminder.Action && previous.SecondaryAction == reminder.SecondaryAction &&
                previous.ActionLabel == reminder.ActionLabel && previous.SecondaryLabel == reminder.SecondaryLabel &&
                previous.Kind == reminder.Kind) return;
            Messages.Remove(previous);
            ToastService.RemoveReminder(previous.Id);
        }
        reminder = reminder with { IsFloating = showToast };
        Messages.Insert(0, reminder);
        while (Messages.Count > 80)
        {
            var expired = Messages[^1];
            Messages.RemoveAt(Messages.Count - 1);
            ToastService.RemoveReminder(expired.Id);
            expired.OnRemoved?.Invoke();
        }
        // A closed/not-yet-ready host still retains the message in the center.
        if (showToast && !ToastService.ShowReminder(reminder)) Archive(reminder.Id);
        Changed?.Invoke();
    }

    internal static void Archive(Guid id) => OnUi(() =>
    {
        var index = Messages.FindIndex(message => message.Id == id);
        if (index < 0 || !Messages[index].IsFloating) return;
        Messages[index] = Messages[index] with { IsFloating = false };
        Changed?.Invoke();
    });

    public static async Task<bool> ExecuteAsync(Guid id, bool secondary = false)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            if (dispatcher.HasShutdownStarted) return false;
            return await dispatcher.InvokeAsync(() => ExecuteAsync(id, secondary)).Task.Unwrap();
        }
        var index = Messages.FindIndex(message => message.Id == id);
        if (index < 0) return false;
        var reminder = Messages[index];
        var action = secondary ? reminder.SecondaryAction : reminder.Action;
        if (action == null) return false;
        // Invalidate both choices before any callback, await or reentrant UI event.
        Messages[index] = reminder with { Action = null, SecondaryAction = null, IsRead = true, IsFloating = false };
        ToastService.RemoveReminder(id);
        Changed?.Invoke();
        try { await action(); }
        catch (Exception ex)
        {
            LauncherLogService.AppendLine("[通知操作] " + ex);
            ToastService.ShowWarning("操作未完成：" + ex.Message);
        }
        return true;
    }

    public static void MarkRead() => OnUi(() =>
    {
        for (var i = 0; i < Messages.Count; i++)
            if (!Messages[i].IsFloating) Messages[i] = Messages[i] with { IsRead = true };
        Changed?.Invoke();
    });

    public static void Dismiss(string key) => OnUi(() =>
    {
        var message = Messages.Find(item => item.Key == key);
        if (message?.IsTransient != true) RememberDismissal(key);
        RemoveCore(key);
    });

    /// <summary>撤销消息及其悬浮卡片；历史按钮也立即失效。</summary>
    public static void Remove(string key) => OnUi(() => RemoveCore(key));

    private static void RemoveCore(string key)
    {
        var removed = Messages.Where(message => message.Key == key).ToArray();
        Messages.RemoveAll(message => message.Key == key);
        foreach (var message in removed) { ToastService.RemoveReminder(message.Id); message.OnRemoved?.Invoke(); }
        Changed?.Invoke();
    }

    public static void AllowAgain(string key) => OnUi(() =>
    {
        Dismissed.Remove(key);
        var retained = DismissedOrder.Where(item => item != key).ToArray();
        DismissedOrder.Clear();
        foreach (var item in retained) DismissedOrder.Enqueue(item);
    });

    public static void ClearRead() => OnUi(() =>
    {
        var removed = Messages.Where(message => message.IsRead && !message.IsFloating).ToArray();
        foreach (var message in removed)
        {
            if (!message.IsTransient) RememberDismissal(message.Key);
            Messages.Remove(message);
            ToastService.RemoveReminder(message.Id);
            message.OnRemoved?.Invoke();
        }
        Changed?.Invoke();
    });

    private static void RememberDismissal(string key)
    {
        if (!Dismissed.Add(key)) return;
        DismissedOrder.Enqueue(key);
        // The center and suppression history must not retain an unbounded session.
        while (DismissedOrder.Count > 256) Dismissed.Remove(DismissedOrder.Dequeue());
    }

    private static void OnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess()) action();
        else if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(action);
    }
}
