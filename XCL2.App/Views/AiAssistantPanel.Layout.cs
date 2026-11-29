using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace XCL2.App.Views;

public partial class AiAssistantPanel
{
    private bool _workspaceInitialized;
    private bool _wideWorkspace;
    private bool _showDockedHistory = true;
    private bool _showDockedPlan = true;
    private ToggleButton? _openWorkspacePanel;

    private void InitializeWorkspace()
    {
        if (IsFloatingBetaView || _workspaceInitialized) return;
        _workspaceInitialized = true;

        // Keep special model terms visible even when conversation options are tucked away.
        FloatingModelOptions.Children.Remove(ChatSpecialTermsNoticeText);
        var terms = new ScrollViewer
        {
            Content = ChatSpecialTermsNoticeText,
            MaxHeight = 64,
            Margin = new Thickness(12, 0, 12, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        ConversationGrid.Children.Add(terms);
        _compactConversation = ConversationGrid;
        BuildCompactComposer();
        BuildCompactEmptyState(ConversationGrid);

        ConversationOptions.Child = null;
        ConversationOptions.Child = new ScrollViewer
        {
            Content = FloatingModelOptions,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(ConversationOptions, 1);
        Panel.SetZIndex(ConversationOptions, 4);
        ConversationOptions.VerticalAlignment = VerticalAlignment.Top;
        ConversationOptions.SetResourceReference(Border.BackgroundProperty, "PopupSurfaceBrush");
        ConversationOptions.Margin = new Thickness(12, 4, 12, 8);
        ConversationOptions.Padding = new Thickness(14);
        ConversationOptions.Visibility = Visibility.Collapsed;

        FloatingConversationLayout.SizeChanged += (_, _) => UpdateWorkspaceLayout();
        InputArea.SizeChanged += (_, _) => UpdateCompactLayout();
        MessagesScroll.SizeChanged += (_, _) =>
        {
            ConversationOptions.MaxHeight = Math.Max(0, MessagesScroll.ActualHeight - 12);
            UpdateCompactLayout();
        };
        PreviewMouseDown += (_, e) =>
        {
            if (_openWorkspacePanel != ChatOptionsToggle) return;
            var source = e.OriginalSource as DependencyObject;
            if (IsInside(source, MessagesItemsControl) || IsInside(source, InputArea)
                || (_compactEmptyState != null && IsInside(source, _compactEmptyState))) CloseWorkspacePanel();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || _openWorkspacePanel == null) return;
            var opener = _openWorkspacePanel;
            CloseWorkspacePanel();
            opener.Focus();
            e.Handled = true;
        };
        Unloaded += (_, _) => CloseWorkspacePanel();
        UpdateWorkspaceLayout();
        UpdateCompactLayout();
    }

    private void WorkspacePane_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton toggle) return;
        if (_wideWorkspace && (toggle == HistoryToggle || toggle == PlanToggle))
        {
            _openWorkspacePanel = null;
            if (toggle == HistoryToggle) _showDockedHistory = toggle.IsChecked == true;
            else _showDockedPlan = toggle.IsChecked == true;
        }
        else _openWorkspacePanel = toggle.IsChecked == true ? toggle : null;

        UpdateWorkspaceLayout();
        if (_openWorkspacePanel == HistoryToggle) HistoryListBox.Focus();
        else if (_openWorkspacePanel == ChatOptionsToggle) RoutingModeCombo.Focus();
    }

    private void CloseWorkspacePanel()
    {
        if (_openWorkspacePanel == null) return;
        _openWorkspacePanel = null;
        UpdateWorkspaceLayout();
    }

    private void RailBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        CloseWorkspacePanel();
        InputTextBox.Focus();
        e.Handled = true;
    }

    private void UpdateWorkspaceLayout()
    {
        var wide = FloatingConversationLayout.ActualWidth >= 970;
        if (wide != _wideWorkspace && _openWorkspacePanel != ChatOptionsToggle) _openWorkspacePanel = null;
        _wideWorkspace = wide;

        bool historyVisible = wide ? _showDockedHistory : _openWorkspacePanel == HistoryToggle;
        bool planVisible = wide ? _showDockedPlan : _openWorkspacePanel == PlanToggle;
        PositionRail(HistoryPane, HistoryDivider, 0, 204, historyVisible, HorizontalAlignment.Left);
        PositionRail(PlanPane, PlanDivider, 4, 218, planVisible, HorizontalAlignment.Right);
        RailBackdrop.Visibility = !wide && (historyVisible || planVisible) ? Visibility.Visible : Visibility.Collapsed;
        ConversationOptions.Visibility = _openWorkspacePanel == ChatOptionsToggle ? Visibility.Visible : Visibility.Collapsed;
        QuickNewChatButton.Visibility = historyVisible ? Visibility.Collapsed : Visibility.Visible;
        HistoryToggle.IsChecked = historyVisible;
        PlanToggle.IsChecked = planVisible;
        ChatOptionsToggle.IsChecked = _openWorkspacePanel == ChatOptionsToggle;
    }

    private void PositionRail(Border pane, Border divider, int column, double width, bool visible, HorizontalAlignment edge)
    {
        var docked = _wideWorkspace && visible;
        FloatingConversationLayout.ColumnDefinitions[column].Width = new GridLength(docked ? width : 0);
        FloatingConversationLayout.ColumnDefinitions[Grid.GetColumn(divider)].Width = new GridLength(docked ? 1 : 0);
        Grid.SetColumn(pane, _wideWorkspace ? column : 2);
        pane.Width = _wideWorkspace ? double.NaN : Math.Min(width + 42, Math.Max(0, FloatingConversationLayout.ActualWidth - 20));
        pane.HorizontalAlignment = _wideWorkspace ? HorizontalAlignment.Stretch : edge;
        pane.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }
}
