using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace XCL2.App.Services;

/// <summary>
/// AI-output-only context menu. It deliberately has no selection/mouse-up popup handler:
/// dragging text selects it; left-clicking an action, link or copy button keeps its native action.
/// </summary>
internal static class AiTextSelectionMenu
{
    internal static void Attach(TextBoxBase editor, Func<string> selection, Action selectAll,
        Func<string>? allCode = null)
    {
        var menu = new ContextMenu { PlacementTarget = editor };
        var copy = CreateItem("复制", "Ctrl+C");
        var all = CreateItem("全选", "Ctrl+A");
        string selectedAtOpen = string.Empty;
        copy.Click += (_, _) => AiTextClipboard.TryCopy(selectedAtOpen);
        all.Click += (_, _) => { editor.Focus(); selectAll(); };
        menu.Items.Add(copy);
        if (allCode != null)
        {
            var copyCode = CreateItem("复制全部代码", string.Empty);
            copyCode.Click += (_, _) => AiTextClipboard.TryCopy(allCode());
            menu.Items.Add(copyCode);
        }
        menu.Items.Add(all);
        menu.Opened += (_, _) =>
        {
            selectedAtOpen = selection();
            copy.IsEnabled = selectedAtOpen.Length > 0;
        };
        editor.ContextMenu = menu;
        editor.ContextMenuOpening += (_, e) =>
        {
            // An outer RichTextBox must not lend its menu to embedded controls. Checking the
            // original source also leaves code-box menus bound to their own selection.
            var source = e.OriginalSource as DependencyObject;
            // A nested code editor has already supplied its own menu; do not cancel it.
            if (FindTextEditor(source) is { } owner && !ReferenceEquals(owner, editor)) return;
            if (!OwnsTextInput(editor, source)) e.Handled = true;
        };
        editor.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy,
            (_, e) =>
            {
                if (!OwnsTextInput(editor, e.OriginalSource as DependencyObject)) return;
                AiTextClipboard.TryCopy(selection());
                e.Handled = true;
            },
            (_, e) =>
            {
                if (!OwnsTextInput(editor, e.OriginalSource as DependencyObject)) return;
                e.CanExecute = selection().Length > 0;
                e.Handled = true;
            }));
        editor.Unloaded += (_, _) => menu.IsOpen = false;
    }

    internal static bool OwnsTextInput(TextBoxBase editor, DependencyObject? source)
    {
        for (var current = source; current != null; current = Parent(current))
        {
            if (current is ButtonBase or ScrollBar or Thumb or Hyperlink or BlockUIContainer or InlineUIContainer) return false;
            if (current is TextBoxBase text) return ReferenceEquals(text, editor);
        }
        return false;
    }

    private static TextBoxBase? FindTextEditor(DependencyObject? source)
    {
        for (var current = source; current != null; current = Parent(current))
            if (current is TextBoxBase editor) return editor;
        return null;
    }

    private static DependencyObject? Parent(DependencyObject current)
    {
        if (current is ContentElement content)
            return ContentOperations.GetParent(content) ?? (content as FrameworkContentElement)?.Parent;
        if (current is FrameworkElement element && element.Parent != null) return element.Parent;
        if (current is Visual or Visual3D) return VisualTreeHelper.GetParent(current);
        return LogicalTreeHelper.GetParent(current);
    }

    private static MenuItem CreateItem(string label, string gesture) => new()
    {
        Header = label,
        InputGestureText = gesture,
        MinWidth = 174
    };
}
