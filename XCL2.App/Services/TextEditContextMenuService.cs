using System.Windows;
using System.Windows.Controls;

namespace XCL2.App.Services;

/// <summary>WPF's built-in editor menus use private control subclasses and bypass implicit type styles.</summary>
public static class TextEditContextMenuService
{
    private static bool _initialized;

    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent,
            new RoutedEventHandler(OnMenuOpened));
    }

    private static void OnMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu || !ReferenceEquals(menu, e.OriginalSource)) return;
        var type = menu.GetType();
        if (type == typeof(ContextMenu) || type.Assembly != typeof(ContextMenu).Assembly)
        {
            // Preserve explicitly styled items. Template lookups for an unattached menu
            // need a dynamic foreground even if the control existed before a theme change.
            if (menu.ReadLocalValue(Control.ForegroundProperty) == DependencyProperty.UnsetValue)
                menu.SetResourceReference(Control.ForegroundProperty, "PopupForegroundBrush");
            return;
        }

        // Keep the original commands, spelling suggestions and IME actions. Only the
        // visual styles use the application's public base types for resource lookup.
        menu.SetResourceReference(FrameworkElement.StyleProperty, typeof(ContextMenu));
        menu.SetResourceReference(Control.ForegroundProperty, "PopupForegroundBrush");
        menu.SetResourceReference(Control.BackgroundProperty, "PopupSurfaceBrush");
        ApplyItemStyles(menu);
    }

    private static void ApplyItemStyles(ItemsControl parent)
    {
        foreach (var entry in parent.Items)
        {
            if (entry is MenuItem item)
            {
                item.SetResourceReference(FrameworkElement.StyleProperty, typeof(MenuItem));
                if (item.HasItems) ApplyItemStyles(item);
            }
            else if (entry is Separator separator)
                separator.SetResourceReference(FrameworkElement.StyleProperty, typeof(Separator));
        }
    }
}
