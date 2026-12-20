using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private Point? _notificationDragStart;
    private Rect _notificationDragBounds;
    private int _notificationResizeX;
    private int _notificationResizeY;
    private NotificationButtonLayout? _notificationDragLayout;
    private NotificationButtonLayout? _notificationLayoutBeforeDrag;

    private void InitializeNotificationButtonGestures()
    {
        ReminderBadgeButton.PreviewMouseLeftButtonDown += NotificationButtonPointerDown;
        ReminderBadgeButton.PreviewMouseMove += NotificationButtonPointerMove;
        ReminderBadgeButton.PreviewMouseLeftButtonUp += NotificationButtonPointerUp;
        ReminderBadgeButton.LostMouseCapture += (_, _) =>
        {
            if (_notificationDragStart == null) return;
            _notificationDragStart = null;
            _notificationDragLayout = null;
            RefreshReminderBadge();
        };
        AppBodyGrid.SizeChanged += (_, _) => ApplyNotificationButtonLayout();
        ContentAreaBorder.SizeChanged += (_, _) => ApplyNotificationButtonLayout();
        var menu = new ContextMenu();
        var advanced = new MenuItem { Header = "通知按钮高级设置" };
        advanced.Click += (_, _) =>
        {
            var editor = new NotificationButtonLayoutEditor(NotificationButtonLayout.FromConfig(ConfigService.Config));
            if (OverlayDialogService.ShowModal(editor, forceVisible: true) != true) return;
            var previous = NotificationButtonLayout.FromConfig(ConfigService.Config);
            try { editor.Layout.Apply(ConfigService.Config); ConfigService.Save(); }
            catch (Exception ex)
            {
                previous.Apply(ConfigService.Config); RefreshReminderBadge();
                ErrorPresenter.LogFallback("保存通知按钮布局失败", ex);
                ToastService.ShowWarning("未能保存通知按钮布局，请重试。");
            }
        };
        menu.Items.Add(advanced); ReminderBadgeButton.ContextMenu = menu;
    }

    private Rect NotificationButtonArea()
    {
        int column = Grid.GetColumn(ReminderBadgeButton), row = Grid.GetRow(ReminderBadgeButton);
        double x = AppBodyGrid.ColumnDefinitions.Take(column).Sum(item => item.ActualWidth);
        double y = AppBodyGrid.RowDefinitions.Take(row).Sum(item => item.ActualHeight);
        return new Rect(x, y, Math.Max(0, AppBodyGrid.ColumnDefinitions[column].ActualWidth),
            Math.Max(0, AppBodyGrid.RowDefinitions[row].ActualHeight));
    }

    private void ApplyNotificationButtonLayout()
    {
        var layout = (_notificationDragLayout ?? NotificationButtonLayout.FromConfig(ConfigService.Config)).Normalize();
        if (!layout.Custom)
        {
            ReminderBadgeButton.ClearValue(WidthProperty);
            ReminderBadgeButton.ClearValue(HeightProperty);
            return;
        }
        var area = NotificationButtonArea();
        if (area.Width < 1 || area.Height < 1) return;
        ReminderBadgeButton.ClearValue(LayoutTransformProperty);
        ReminderBadgeButton.Width = Math.Min(layout.Width, area.Width);
        ReminderBadgeButton.Height = Math.Min(layout.Height, area.Height);
        ReminderBadgeButton.HorizontalAlignment = HorizontalAlignment.Left;
        ReminderBadgeButton.VerticalAlignment = VerticalAlignment.Top;
        ReminderBadgeButton.Margin = new Thickness(layout.X * Math.Max(0, area.Width - ReminderBadgeButton.Width),
            layout.Y * Math.Max(0, area.Height - ReminderBadgeButton.Height), 0, 0);
    }

    private void NotificationButtonPointerDown(object sender, MouseButtonEventArgs e)
    {
        var point = e.GetPosition(ReminderBadgeButton);
        var area = NotificationButtonArea();
        var origin = ReminderBadgeButton.TranslatePoint(new Point(), AppBodyGrid);
        var opposite = ReminderBadgeButton.TranslatePoint(new Point(ReminderBadgeButton.ActualWidth, ReminderBadgeButton.ActualHeight), AppBodyGrid);
        _notificationDragBounds = new Rect(origin.X - area.Left, origin.Y - area.Top,
            Math.Max(1, opposite.X - origin.X), Math.Max(1, opposite.Y - origin.Y));
        _notificationResizeX = point.X < 7 ? -1 : point.X > ReminderBadgeButton.ActualWidth - 7 ? 1 : 0;
        _notificationResizeY = point.Y < 7 ? -1 : point.Y > ReminderBadgeButton.ActualHeight - 7 ? 1 : 0;
        _notificationLayoutBeforeDrag = NotificationButtonLayout.FromConfig(ConfigService.Config);
        if (!ReminderBadgeButton.CaptureMouse()) return;
        _notificationDragStart = e.GetPosition(AppBodyGrid);
        ReminderBadgeButton.Focus();
        e.Handled = true;
    }

    private void NotificationButtonPointerMove(object sender, MouseEventArgs e)
    {
        if (_notificationDragStart is not Point start || e.LeftButton != MouseButtonState.Pressed)
        {
            var point = e.GetPosition(ReminderBadgeButton);
            bool horizontal = point.X < 7 || point.X > ReminderBadgeButton.ActualWidth - 7;
            bool vertical = point.Y < 7 || point.Y > ReminderBadgeButton.ActualHeight - 7;
            ReminderBadgeButton.Cursor = horizontal && vertical ? Cursors.SizeNWSE : horizontal ? Cursors.SizeWE : vertical ? Cursors.SizeNS : Cursors.Hand;
            return;
        }
        var current = e.GetPosition(AppBodyGrid);
        double dx = current.X - start.X, dy = current.Y - start.Y;
        if (_notificationDragLayout == null && Math.Abs(dx) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(dy) < SystemParameters.MinimumVerticalDragDistance) return;
        var area = NotificationButtonArea();
        double left = _notificationDragBounds.Left, top = _notificationDragBounds.Top;
        double width = _notificationDragBounds.Width, height = _notificationDragBounds.Height;
        if (_notificationResizeX == 0 && _notificationResizeY == 0) { left += dx; top += dy; }
        else
        {
            double nextWidth = Math.Clamp(width + _notificationResizeX * dx, 72, Math.Max(72, Math.Min(360, area.Width)));
            double nextHeight = Math.Clamp(height + _notificationResizeY * dy, 30, Math.Max(30, Math.Min(140, area.Height)));
            if (_notificationResizeX < 0) left += width - nextWidth;
            if (_notificationResizeY < 0) top += height - nextHeight;
            width = nextWidth; height = nextHeight;
        }
        _notificationDragLayout = new(true, Math.Clamp(left / Math.Max(1, area.Width - width), 0, 1),
            Math.Clamp(top / Math.Max(1, area.Height - height), 0, 1), width, height);
        ApplyNotificationButtonLayout();
        e.Handled = true;
    }

    private void NotificationButtonPointerUp(object sender, MouseButtonEventArgs e)
    {
        if (_notificationDragStart == null) return;
        var layout = _notificationDragLayout;
        _notificationDragStart = null;
        _notificationDragLayout = null;
        ReminderBadgeButton.ReleaseMouseCapture();
        e.Handled = true;
        if (layout == null)
        {
            ReminderBadge_Click(sender, new RoutedEventArgs());
            return;
        }
        try
        {
            layout.Apply(ConfigService.Config);
            ConfigService.Save();
        }
        catch (Exception ex)
        {
            _notificationLayoutBeforeDrag?.Apply(ConfigService.Config);
            RefreshReminderBadge();
            ErrorPresenter.LogFallback("保存通知按钮布局失败", ex);
            ToastService.ShowWarning("未能保存通知按钮布局，请重试。");
        }
        finally { _notificationLayoutBeforeDrag = null; }
    }
}
