using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace XCL2.App.Services;

/// <summary>
/// Old display drivers can leave WPF glyph surfaces blank. The full profile requests
/// software rendering and grayscale text. Menus preserve the editor's IME context;
/// this never activates a keyboard layout or globally forces Chinese/English.
/// </summary>
public static class LegacyWindowsUiCompatibility
{
    private sealed class EditorState
    {
        public ContextMenu? Menu;
        public bool Captured;
        public InputMethodState ImeState;
        public ImeConversionModeValues Conversion;
        public ImeSentenceModeValues Sentence;
        public CultureInfo? Language;
    }
    private static readonly ConditionalWeakTable<TextBoxBase, EditorState> Editors = new();
    private static bool _initialized;
    private static bool _changedRenderMode;
    private static RenderMode _previousRenderMode;

    public static void Initialize()
    {
        if (!_initialized)
        {
            _initialized = true;
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler(WindowLoaded), true);
            EventManager.RegisterClassHandler(typeof(TextBoxBase), FrameworkElement.LoadedEvent,
                new RoutedEventHandler(EditorLoaded), true);
            EventManager.RegisterClassHandler(typeof(TextBoxBase), ContextMenuService.ContextMenuOpeningEvent,
                new ContextMenuEventHandler(MenuOpening), true);
            EventManager.RegisterClassHandler(typeof(ContextMenu), FrameworkElement.LoadedEvent,
                new RoutedEventHandler(MenuLoaded), true);
        }
        ApplyCurrentSettings();
    }

    public static void ApplyCurrentSettings()
    {
        var legacy = WindowsCompatibilityService.Current.UseLegacyTextRendering;
        var plainReplies = WindowsCompatibilityService.Current.IsEnabled;
        if (Application.Current is { } app && !Equals(app.TryFindResource("LegacyPlainTextReplies"), plainReplies))
            app.Resources["LegacyPlainTextReplies"] = plainReplies;
        if (legacy)
        {
            if (!_changedRenderMode) _previousRenderMode = RenderOptions.ProcessRenderMode;
            _changedRenderMode = true;
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            if (Application.Current != null)
                foreach (Window window in Application.Current.Windows) ApplyTextRendering(window);
        }
        else if (_changedRenderMode)
        {
            RenderOptions.ProcessRenderMode = _previousRenderMode;
            _changedRenderMode = false;
        }
    }

    private static void WindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Window window && ReferenceEquals(e.OriginalSource, window) &&
            WindowsCompatibilityService.Current.UseLegacyTextRendering) ApplyTextRendering(window);
    }

    private static void ApplyTextRendering(FrameworkElement element)
    {
        element.SetCurrentValue(FrameworkElement.UseLayoutRoundingProperty, true);
        element.SetCurrentValue(UIElement.SnapsToDevicePixelsProperty, true);
        TextOptions.SetTextFormattingMode(element, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(element, TextRenderingMode.Grayscale);
    }

    private static void EditorLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBoxBase editor || !ReferenceEquals(e.OriginalSource, editor) ||
            !WindowsCompatibilityService.Current.UseLegacyTextRendering || editor.IsReadOnly) return;
        // Output editors inherit window text rendering. Only an editable field needs input adaptation.
        ApplyTextRendering(editor);
        // Microsoft YaHei UI is absent on Windows 7. Preserve the configured font first,
        // then add fonts available on older Chinese/English Windows installations.
        var stack = editor.FontFamily.Source;
        if (!string.IsNullOrWhiteSpace(stack) && !stack.Contains("SimSun", StringComparison.OrdinalIgnoreCase))
            editor.SetCurrentValue(Control.FontFamilyProperty,
                new FontFamily(stack + ", Microsoft YaHei, SimSun, Arial, Global User Interface"));
        PrepareEditor(editor);
    }

    private static void PrepareEditor(TextBoxBase editor)
    {
        if (editor.IsReadOnly) return;
        // Leave explicit input restrictions (e.g. credential editors) alone.
        if (!InputMethod.GetIsInputMethodEnabled(editor)) return;
        InputMethod.SetPreferredImeState(editor, InputMethodState.DoNotCare);
        InputMethod.SetPreferredImeConversionMode(editor, ImeConversionModeValues.DoNotCare);
        InputMethod.SetPreferredImeSentenceMode(editor, ImeSentenceModeValues.DoNotCare);
        InputLanguageManager.SetRestoreInputLanguage(editor, false);
    }

    private static void MenuLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu || !ReferenceEquals(e.OriginalSource, menu) ||
            !WindowsCompatibilityService.Current.PreserveImeAcrossMenus || menu.PlacementTarget is not TextBoxBase editor || editor.IsReadOnly) return;
        ApplyTextRendering(menu);
        // WPF menus must suspend text services, not disable the editor's IME. Disabling
        // input methods on the popup can close legacy Sogou's shared IME context.
        InputMethod.SetIsInputMethodSuspended(menu, true);
        InputLanguageManager.SetRestoreInputLanguage(menu, false);
        AttachMenu(editor, menu);
    }

    private static void MenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (e.Handled || sender is not TextBoxBase editor || editor.IsReadOnly ||
            !editor.IsKeyboardFocusWithin || !WindowsCompatibilityService.Current.PreserveImeAcrossMenus ||
            !InputMethod.GetIsInputMethodEnabled(editor)) return;
        PrepareEditor(editor);
        var state = Editors.GetValue(editor, _ => new EditorState());
        try
        {
            state.Language = InputLanguageManager.Current.CurrentInputLanguage;
            state.ImeState = InputMethod.Current.ImeState;
            state.Conversion = InputMethod.Current.ImeConversionMode;
            state.Sentence = InputMethod.Current.ImeSentenceMode;
            state.Captured = true;
        }
        catch (InvalidOperationException) { state.Captured = false; }
        catch (System.Runtime.InteropServices.COMException) { state.Captured = false; }
        if (editor.ContextMenu is { } menu) AttachMenu(editor, menu);
    }

    private static void AttachMenu(TextBoxBase editor, ContextMenu menu)
    {
        var state = Editors.GetValue(editor, _ => new EditorState());
        if (ReferenceEquals(state.Menu, menu)) return;
        state.Menu = menu;
        // The weak editor reference prevents a replaced menu from retaining an unloaded page.
        var weakEditor = new WeakReference<TextBoxBase>(editor);
        menu.Closed += (_, _) =>
        {
            if (!weakEditor.TryGetTarget(out var target)) return;
            target.Dispatcher.BeginInvoke(new Action(() => RestoreEditor(target)), DispatcherPriority.Background);
        };
    }

    private static void RestoreEditor(TextBoxBase editor)
    {
        if (!Editors.TryGetValue(editor, out var state) || !state.Captured) return;
        state.Captured = false;
        // Never steal focus from another field/window or undo a deliberate keyboard-layout change.
        if (!WindowsCompatibilityService.Current.PreserveImeAcrossMenus || !editor.IsLoaded ||
            !editor.IsKeyboardFocusWithin || Window.GetWindow(editor)?.IsActive != true) return;
        try
        {
            if (!Equals(state.Language, InputLanguageManager.Current.CurrentInputLanguage)) return;
            if (state.ImeState != InputMethodState.DoNotCare) InputMethod.Current.ImeState = state.ImeState;
            if (state.Conversion != ImeConversionModeValues.DoNotCare) InputMethod.Current.ImeConversionMode = state.Conversion;
            if (state.Sentence != ImeSentenceModeValues.DoNotCare) InputMethod.Current.ImeSentenceMode = state.Sentence;
            editor.InvalidateVisual();
        }
        catch (InvalidOperationException) { /* An IME may have unloaded while the menu closed. */ }
        catch (System.Runtime.InteropServices.COMException) { /* Third-party text services can disconnect during focus changes. */ }
    }
}
