using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal sealed class NotificationButtonLayoutEditor : OverlayDialogControl
{
    internal NotificationButtonLayout Layout { get; private set; }

    internal NotificationButtonLayoutEditor(NotificationButtonLayout initial)
    {
        Layout = initial.Normalize();
        var panel = new DockPanel { Margin = new Thickness(20), MinWidth = 280, MaxWidth = 540 };
        var heading = new TextBlock { Text = "通知按钮高级设置", FontSize = 19, FontWeight = FontWeights.SemiBold };
        DockPanel.SetDock(heading, Dock.Top); panel.Children.Add(heading);
        var hint = new TextBlock { Text = "拖动按钮调整位置，拉动四周边缘调整大小。主界面中的通知按钮也可直接拖动和缩放。方向键移动，Shift + 方向键调整大小。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        DockPanel.SetDock(hint, Dock.Top); panel.Children.Add(hint);
        var canvas = new Canvas { Height = 240, ClipToBounds = true, Focusable = true };
        canvas.SetResourceReference(Panel.BackgroundProperty, "SideBrush");
        var sample = new Grid(); canvas.Children.Add(sample);
        var face = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            Child = new TextBlock { Text = "通知 · 3", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        face.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        face.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        sample.Children.Add(face);
        void Render()
        {
            Layout = Layout.Normalize();
            sample.Width = Math.Min(Layout.Width, Math.Max(72, canvas.ActualWidth));
            sample.Height = Math.Min(Layout.Height, canvas.ActualHeight);
            Canvas.SetLeft(sample, Layout.X * Math.Max(0, canvas.ActualWidth - sample.Width));
            Canvas.SetTop(sample, Layout.Y * Math.Max(0, canvas.ActualHeight - sample.Height));
        }
        void Adjust(double dx, double dy, int horizontalEdge = 0, int verticalEdge = 0)
        {
            double left = Canvas.GetLeft(sample), top = Canvas.GetTop(sample);
            double width = sample.Width, height = sample.Height;
            if (horizontalEdge == 0 && verticalEdge == 0) { left += dx; top += dy; }
            else
            {
                double newWidth = Math.Clamp(width + horizontalEdge * dx, 72, Math.Min(360, Math.Max(72, canvas.ActualWidth)));
                double newHeight = Math.Clamp(height + verticalEdge * dy, 30, 140);
                if (horizontalEdge < 0) left += width - newWidth;
                if (verticalEdge < 0) top += height - newHeight;
                width = newWidth; height = newHeight;
            }
            Layout = new(true, Math.Clamp(left / Math.Max(1, canvas.ActualWidth - width), 0, 1),
                Math.Clamp(top / Math.Max(1, canvas.ActualHeight - height), 0, 1), width, height);
            Render();
        }
        var thumbTemplate = new ControlTemplate(typeof(Thumb));
        var hit = new FrameworkElementFactory(typeof(Border));
        hit.SetValue(Border.BackgroundProperty, Brushes.Transparent); thumbTemplate.VisualTree = hit;
        void Handle(int horizontal, int vertical, Cursor cursor)
        {
            var thumb = new Thumb { Template = thumbTemplate, Cursor = cursor,
                HorizontalAlignment = horizontal < 0 ? HorizontalAlignment.Left : horizontal > 0 ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
                VerticalAlignment = vertical < 0 ? VerticalAlignment.Top : vertical > 0 ? VerticalAlignment.Bottom : VerticalAlignment.Stretch };
            if (horizontal != 0) thumb.Width = 9;
            if (vertical != 0) thumb.Height = 9;
            thumb.DragDelta += (_, e) => Adjust(e.HorizontalChange, e.VerticalChange, horizontal, vertical);
            sample.Children.Add(thumb);
        }
        Handle(0, 0, Cursors.SizeAll);
        Handle(-1, 0, Cursors.SizeWE); Handle(1, 0, Cursors.SizeWE);
        Handle(0, -1, Cursors.SizeNS); Handle(0, 1, Cursors.SizeNS);
        Handle(-1, -1, Cursors.SizeNWSE); Handle(1, 1, Cursors.SizeNWSE);
        Handle(1, -1, Cursors.SizeNESW); Handle(-1, 1, Cursors.SizeNESW);
        canvas.SizeChanged += (_, _) => Render();
        canvas.PreviewMouseDown += (_, _) => canvas.Focus();
        canvas.PreviewKeyDown += (_, e) =>
        {
            double dx = e.Key == Key.Left ? -4 : e.Key == Key.Right ? 4 : 0;
            double dy = e.Key == Key.Up ? -4 : e.Key == Key.Down ? 4 : 0;
            if (dx == 0 && dy == 0) return;
            bool resize = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            Adjust(dx, dy, resize ? 1 : 0, resize ? 1 : 0); e.Handled = true;
        };
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var label in new[] { "恢复默认", "取消", "确定" })
        {
            var button = new Button { Content = label, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 5, 10, 5) };
            button.Click += (_, _) =>
            {
                if (label == "恢复默认") { Layout = new(false, 1, 1, 118, 38); Render(); }
                else CloseWith(label == "确定");
            };
            actions.Children.Add(button);
        }
        DockPanel.SetDock(actions, Dock.Bottom); panel.Children.Add(actions);
        panel.Children.Add(canvas); Content = panel;
    }
}
