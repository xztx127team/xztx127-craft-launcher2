using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using XCL2.App.Models;

namespace XCL2.App.Services;

internal static partial class WindowPinService
{
    private const int UnpinId = 0x586A;
    private static readonly Dictionary<IntPtr, SavedWindowPin> Bindings = new();
    private static readonly DispatcherTimer RestoreTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(4) };
    private static readonly Dictionary<IntPtr, KnownWindowInfo> NormalPins = new();
    private static HwndSource? _source;
    private static bool _registered, _scanning;
    internal static bool ShortcutUnavailable { get; private set; }
    internal static event Action? RulesChanged;
    internal static IReadOnlyList<SavedWindowPin> SavedRules => ConfigService.Active?.Config.SavedWindowPins ?? new List<SavedWindowPin>();
    internal static bool IsRemembered(KnownWindowInfo window) => Bindings.ContainsKey(window.Handle)
        && Pins.TryGetValue(window.Handle, out var pin) && IsSameWindow(pin.Target);

    private sealed record WindowIdentities(IntPtr Launcher, Dictionary<int, GameProcessInfo> Games);

    private static WindowIdentities CaptureIdentities()
    {
        var games = _owner is XCL2.App.Views.MainWindow main
            ? main.ProcessManager.OwnedRunning.Where(g => g.AllowsCustomWindowTitle && !g.IsExternal)
                .GroupBy(g => g.Pid).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single())
            : new Dictionary<int, GameProcessInfo>();
        return new(_source?.Handle ?? IntPtr.Zero, games);
    }

    private sealed record RuleChoice(SavedWindowPin Rule, bool Existing);

    private static async Task<RuleChoice?> RuleForChoiceAsync(KnownWindowInfo window)
    {
        var identities = CaptureIdentities();
        var existing = SavedRules.Where(r => !Bindings.Any(b => b.Value == r && b.Key != window.Handle)).ToArray();
        return await Task.Run(() =>
        {
            var current = RuleFor(window, identities);
            if (current == null) return null;
            var equivalent = existing.Where(rule => rule.MatchRank(current) > 0).ToArray();
            if (equivalent.Contains(current)) return new RuleChoice(current, true);
            if (equivalent.Length > 0)
            {
                // A restarted WPF window or retitled game may already have a rule.
                // Reuse it only when the same scan used for automatic restoration
                // identifies this exact handle among the other open documents.
                var match = FindRestoreMatches(equivalent, identities).FirstOrDefault(pair => pair.Window.Handle == window.Handle);
                if (match.Rule != null) return new RuleChoice(match.Rule, true);
            }
            return new RuleChoice(current, false);
        });
    }

    private static SavedWindowPin? RuleFor(KnownWindowInfo window, WindowIdentities identities)
    {
        var process = OpenProcess(0x1000, false, (uint)window.Pid);
        if (process == IntPtr.Zero) return null;
        try
        {
            int capacity = 32768;
            var path = new StringBuilder(capacity);
            if (!QueryFullProcessImageName(process, 0, path, ref capacity)) return null;
            // Swing/AWT frames can also be a mod's auxiliary or settings window.
            // Only known Minecraft sessions with a render-window class get title-independent matching.
            var game = WindowTitlePolicy.IsGameWindowClass(window.WindowClass) && window.WindowClass != "SunAwtFrame"
                ? identities.Games.GetValueOrDefault(window.Pid) : null;
            return new SavedWindowPin(path.ToString(), window.WindowClass, window.Title)
            {
                IsLauncherMain = window.Pid == Environment.ProcessId && window.Handle == identities.Launcher,
                MinecraftDirectory = string.IsNullOrEmpty(game?.GameDir) ? null : game.GameDir,
                MinecraftVersion = game?.VersionId
            };
        }
        finally { CloseHandle(process); }
    }

    private static void RememberChoice(KnownWindowInfo window, WindowPinMode mode, RuleChoice? choice)
    {
        var config = ConfigService.Active;
        if (config == null) return;
        var rules = config.Config.SavedWindowPins ??= new();
        if (choice is { Existing: true } && !rules.Contains(choice.Rule))
        {
            // A removal made while this manual operation was awaiting HWND validation wins.
            if (Pins.TryGetValue(window.Handle, out var pin)) Release(pin);
            return;
        }
        var newRule = choice?.Rule;
        Bindings.TryGetValue(window.Handle, out var oldRule);
        if (newRule != null && oldRule != null && rules.Contains(oldRule)) newRule = oldRule;
        if (newRule != null)
        {
            if (!rules.Contains(newRule))
            {
                rules.Add(newRule);
                try { config.Save(); } catch { rules.Remove(newRule); throw; }
            }
            Bindings[window.Handle] = newRule;
        }
        else if (mode != WindowPinMode.Forced && oldRule != null)
        {
            if (rules.Remove(oldRule))
            {
                try { config.Save(); } catch { rules.Add(oldRule); throw; }
            }
            Bindings.Remove(window.Handle);
        }
        SetRestoreTimer();
        RulesChanged?.Invoke();
    }

    internal static async Task ForgetAsync(SavedWindowPin rule)
    {
        var config = ConfigService.Active;
        if (config?.Config.SavedWindowPins?.Contains(rule) != true) return;
        foreach (var pair in Bindings.Where(pair => pair.Value == rule).ToArray())
        {
            if (Pins.TryGetValue(pair.Key, out var pin) && IsSameWindow(pin.Target))
            {
                if (await ApplyAsync(pin.Target, WindowPinMode.Off) != WindowPinResult.Applied)
                    throw new InvalidOperationException(Loc.T("Str_WindowPin_Failed", "无法更改窗口置顶状态，请刷新后重试。"));
            }
            Bindings.Remove(pair.Key);
        }
        var rules = config.Config.SavedWindowPins;
        if (rules.Remove(rule))
        {
            try { config.Save(); } catch { rules.Add(rule); throw; }
        }
        SetRestoreTimer();
        RulesChanged?.Invoke();
    }

    private static void SetRestoreTimer() => RestoreTimer.IsEnabled = _owner != null && SavedRules.Count != 0;

    private static void StartPersistence(Window owner)
    {
        owner.SourceInitialized += OnSourceReady;
        if (PresentationSource.FromVisual(owner) is HwndSource) OnSourceReady(owner, EventArgs.Empty);
        RestoreTimer.Tick += RestoreWindows;
        SetRestoreTimer();
    }

    private static void OnSourceReady(object? sender, EventArgs e)
    {
        if (_source != null || _owner == null) return;
        _source = PresentationSource.FromVisual(_owner) as HwndSource;
        _source?.AddHook(HotkeyHook);
    }

    private static (SavedWindowPin Rule, KnownWindowInfo Window)[] FindRestoreMatches(
        IReadOnlyCollection<SavedWindowPin> missing, WindowIdentities identities)
    {
        var classes = missing.Select(r => SavedWindowPin.StableClass(r.WindowClass)).ToHashSet(StringComparer.Ordinal);
        // Include minimized documents when counting candidates, so minimizing one
        // window cannot make a different document appear uniquely identifiable.
        var candidates = KnownWindowCatalog.Read(includeUntitledApps: true)
            .Where(w => !KnownWindowCatalog.IsShellWindowClass(w.WindowClass) && classes.Contains(SavedWindowPin.StableClass(w.WindowClass)))
            .Select(w => (Window: w, Identity: RuleFor(w, identities))).Where(p => p.Identity != null).ToArray();
        var unique = new List<(SavedWindowPin Rule, KnownWindowInfo Window, int Rank)>();
        foreach (var rule in missing)
        {
            var best = candidates.Select(p => (p.Window, Rank: rule.MatchRank(p.Identity!)))
                .Where(p => p.Rank > 0).GroupBy(p => p.Rank).MaxBy(group => group.Key);
            if (best != null && best.Count() == 1) unique.Add((rule, best.Single().Window, best.Key));
        }
        return unique.GroupBy(p => p.Window.Handle)
            .Select(w => w.GroupBy(p => p.Rank).MaxBy(rank => rank.Key)!)
            .Where(best => best.Count() == 1).Select(best => (best.Single().Rule, best.Single().Window)).ToArray();
    }

    private static async void RestoreWindows(object? sender, EventArgs args)
    {
        if (_scanning || _owner == null) return;
        _scanning = true;
        try
        {
            foreach (var handle in Bindings.Keys.ToArray())
                if (!Pins.TryGetValue(handle, out var pin) || !IsSameWindow(pin.Target)) Bindings.Remove(handle);
            var missing = SavedRules.Except(Bindings.Values).ToHashSet();
            if (missing.Count == 0) return;
            var identities = CaptureIdentities();
            var matches = await Task.Run(() => FindRestoreMatches(missing, identities));
            if (_owner == null) return;
            foreach (var (rule, window) in matches)
            {
                if (!SavedRules.Contains(rule) || Bindings.ContainsValue(rule) || Bindings.ContainsKey(window.Handle) || IsIconic(window.Handle)) continue;
                if (await ApplyAsync(window, WindowPinMode.Forced) != WindowPinResult.Applied) continue;
                if (SavedRules.Contains(rule)) Bindings[window.Handle] = rule;
                else if (Pins.TryGetValue(window.Handle, out var unneeded))
                {
                    Release(unneeded);
                    ForcedTopmostService.Refresh();
                }
            }
        }
        catch (Exception ex) { ErrorPresenter.LogFallback("Restore saved window pins", ex); }
        finally { _scanning = false; }
    }

    private static KnownWindowInfo? ShortcutTarget(IntPtr handle)
    {
        var target = Pins.TryGetValue(handle, out var pin) ? pin.Target : NormalPins.GetValueOrDefault(handle);
        return target != null && IsSameWindow(target) ? target : null;
    }

    private static void UpdateUnpinShortcut()
    {
        if (_source == null) return;
        var hwnd = GetForegroundWindow();
        bool wanted = ShortcutTarget(hwnd) != null;
        if (wanted && !_registered) _registered = RegisterHotKey(_source.Handle, UnpinId, 0x4000, 0x72);
        if (!wanted && _registered) { UnregisterHotKey(_source.Handle, UnpinId); _registered = false; }
        if (wanted && !_registered && !ShortcutUnavailable)
        {
            ShortcutUnavailable = true;
            RulesChanged?.Invoke();
        }
        else if (wanted && _registered && ShortcutUnavailable)
        {
            ShortcutUnavailable = false;
            RulesChanged?.Invoke();
        }
    }

    internal static bool TryUnpinForeground()
    {
        if (ShortcutTarget(GetForegroundWindow()) is not { } target) return false;
        _ = UnpinAsync(target);
        return true;
    }

    private static IntPtr HotkeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x312 && wParam.ToInt32() == UnpinId) handled = TryUnpinForeground();
        return IntPtr.Zero;
    }

    private static async Task UnpinAsync(KnownWindowInfo target)
    {
        try
        {
            if (await ApplyAsync(target, WindowPinMode.Off) != WindowPinResult.Applied)
                ToastService.ShowInfo(Loc.T("Str_WindowPin_Failed", "无法更改窗口置顶状态，请刷新后重试。"));
        }
        catch (Exception ex) { ErrorPresenter.LogFallback("Cancel foreground window pin", ex); }
    }

    private static void StopPersistence()
    {
        RestoreTimer.Stop();
        RestoreTimer.Tick -= RestoreWindows;
        if (_owner != null) _owner.SourceInitialized -= OnSourceReady;
        if (_source != null)
        {
            if (_registered) UnregisterHotKey(_source.Handle, UnpinId);
            _source.RemoveHook(HotkeyHook);
        }
        _source = null;
        _registered = ShortcutUnavailable = false;
        Bindings.Clear();
        NormalPins.Clear();
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
