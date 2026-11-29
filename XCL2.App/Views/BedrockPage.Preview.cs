using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class BedrockPage
{
    private readonly PreviewLayoutOverrides _previewBedrockValues = new();
    private bool _compactPreviewBedrock;
    private readonly PreviewLayoutOverrides _previewBedrockViewportValues = new();
    private DataTemplate? _previewWrappedButtonContent;
    private DispatcherOperation? _previewBedrockLayoutRequest;

    private void InitializePreviewBedrock()
    {
        SizeChanged += (_, _) => QueuePreviewBedrockLayout();
        Loaded += (_, _) =>
        {
            _owner.NativePreviewStateChanged -= ApplyPreviewBedrockLayout;
            _owner.NativePreviewStateChanged += ApplyPreviewBedrockLayout;
            ApplyPreviewBedrockLayout();
        };
        Unloaded += (_, _) =>
        {
            _owner.NativePreviewStateChanged -= ApplyPreviewBedrockLayout;
            if (_previewBedrockLayoutRequest?.Status == DispatcherOperationStatus.Pending) _previewBedrockLayoutRequest.Abort();
            _previewBedrockLayoutRequest = null;
        };
    }

    private void QueuePreviewBedrockLayout()
    {
        if (!IsLoaded || _previewBedrockLayoutRequest?.Status == DispatcherOperationStatus.Pending) return;
        _previewBedrockLayoutRequest = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _previewBedrockLayoutRequest = null;
            if (IsLoaded && IsVisible) ApplyPreviewBedrockLayout();
        }));
    }

    private void ApplyPreviewBedrockLayout()
    {
        ApplyPreviewBedrockViewport();
        bool compact = _owner.IsNativePreviewOpen && ActualWidth > 0 && ActualWidth < 620;
        if (_compactPreviewBedrock == compact) return;
        _compactPreviewBedrock = compact;
        if (!compact) { _previewBedrockValues.Restore(); return; }

        _previewBedrockValues.TrySet(BedrockPageHeader, StackPanel.OrientationProperty, Orientation.Vertical);
        _previewBedrockValues.TrySet(BedrockPageSubtitle, MarginProperty, new Thickness(0, 6, 0, 0));
        _previewBedrockValues.TrySet(BedrockPageSubtitle, TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        foreach (var row in new[] { BedrockProcessActions, BedrockClientDirectoryRow, BedrockClientVersionRow,
                     BedrockServerDirectoryRow, BedrockServerChannelRow })
        {
            _previewBedrockValues.TrySet(row, StackPanel.OrientationProperty, Orientation.Vertical);
            foreach (var child in row.Children.OfType<FrameworkElement>())
            {
                _previewBedrockValues.TrySet(child, MarginProperty, new Thickness(0, 0, 0, 8));
                _previewBedrockValues.TrySet(child, HorizontalAlignmentProperty,
                    child is Button ? HorizontalAlignment.Left : HorizontalAlignment.Stretch);
                if (child is TextBox or ComboBox)
                    _previewBedrockValues.TrySet(child, WidthProperty, double.NaN);
            }
        }
        foreach (var combo in new[] { ClientFavoriteCombo, ServerFavoriteCombo, BedrockServerVersionCombo, BedrockClientChannelCombo })
        {
            _previewBedrockValues.TrySet(combo, WidthProperty, double.NaN);
            _previewBedrockValues.TrySet(combo, MinWidthProperty, 0d);
            _previewBedrockValues.TrySet(combo, HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        }
        foreach (var button in new[] { ClientMarketplaceButton, ServerMarketplaceButton })
        {
            _previewBedrockValues.TrySet(button, DockPanel.DockProperty, Dock.Bottom);
            _previewBedrockValues.TrySet(button, HorizontalAlignmentProperty, HorizontalAlignment.Left);
            _previewBedrockValues.TrySet(button, MarginProperty, new Thickness(0, 8, 0, 0));
        }
    }
    private void ApplyPreviewBedrockViewport()
    {
        if (!_owner.IsNativePreviewOpen) { _previewBedrockViewportValues.Restore(); return; }
        var padding = Math.Min(16, PreviewResponsiveLayoutPolicy.PagePadding(ActualWidth, ActualHeight));
        if (Content is Border surface) _previewBedrockViewportValues.TrySet(surface, Border.PaddingProperty, new Thickness(padding));
        var width = Math.Max(80, ActualWidth - padding * 2 - 24);
        foreach (var element in EnumeratePreviewBedrockElements(this))
        {
            if (element is Button button && button.Content is string)
            {
                _previewBedrockViewportValues.TrySet(button, MaxWidthProperty, width);
                if (button.ContentTemplate == null || ReferenceEquals(button.ContentTemplate, _previewWrappedButtonContent))
                {
                    if (_previewWrappedButtonContent == null)
                    {
                        var text = new FrameworkElementFactory(typeof(TextBlock));
                        text.SetBinding(TextBlock.TextProperty, new Binding());
                        text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
                        text.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
                        _previewWrappedButtonContent = new DataTemplate { VisualTree = text };
                    }
                    _previewBedrockViewportValues.TrySet(button, ContentControl.ContentTemplateProperty, _previewWrappedButtonContent);
                }
            }
            if (element is TextBlock label && label.FontSize < 12)
                _previewBedrockViewportValues.TrySet(label, TextBlock.FontSizeProperty, 12d);
        }
    }
    private static IEnumerable<DependencyObject> EnumeratePreviewBedrockElements(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var descendant in EnumeratePreviewBedrockElements(child)) yield return descendant;
        }
    }

}
