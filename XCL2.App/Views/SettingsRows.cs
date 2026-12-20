using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace XCL2.App.Views;

/// <summary>Keep draft editors in the logical tree. Only viewport rows get visual containers and templates.</summary>
public sealed class SettingsRows : ItemsControl
{
    protected override bool IsItemItsOwnContainerOverride(object item) => false;
    protected override DependencyObject GetContainerForItemOverride() => new ContentPresenter();

    internal void Realize(FrameworkElement row)
    {
        var index = Items.IndexOf(row);
        if (index < 0 || ItemContainerGenerator.ContainerFromIndex(index) != null) return;
        ApplyTemplate();
        var panel = FindPanel(this);
        if (panel == null)
        {
            UpdateLayout();
            panel = FindPanel(this);
        }
        panel?.BringIndexIntoViewPublic(index);
    }

    private static VirtualizingStackPanel? FindPanel(DependencyObject node)
    {
        if (node is VirtualizingStackPanel panel && panel.IsItemsHost) return panel;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            if (FindPanel(VisualTreeHelper.GetChild(node, i)) is { } found) return found;
        return null;
    }
}

public partial class SettingsPage
{
    internal void RealizeSettingsRow(FrameworkElement target)
    {
        if (ResolveTopLevelRow(target) is { } row) SettingsRootPanel.Realize(row);
    }
}
