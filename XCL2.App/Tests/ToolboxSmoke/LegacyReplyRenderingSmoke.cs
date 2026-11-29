using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using XCL2.App.Models;
using XCL2.App.Services;
using XCL2.App.Views;

internal static class LegacyReplyRenderingSmoke
{
    internal static void Run()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { CheckTemplates(); }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) throw new InvalidOperationException("Legacy reply rendering failed", failure);
    }

    private static void CheckTemplates()
    {
        var resources = new ResourceDictionary
        {
            Source = new Uri("/XCL2;component/Resources/Themes/AiConversation.xaml", UriKind.Relative)
        };
        var template = (DataTemplate)resources[new DataTemplateKey(typeof(AiReplyTextVm))];
        var reply = new AiReplyTextVm();
        var host = (ContentControl)template.LoadContent();
        var window = new Window { Content = host, Width = 320, Height = 160, ShowInTaskbar = false, ShowActivated = false };
        var win7 = new Version(6, 1, 7601);
        window.Resources["LegacyPlainTextReplies"] = WindowsCompatibilityService.Evaluate(win7, WindowsCompatibilityMode.Auto).UseLegacyTextRendering;
        host.DataContext = reply;
        try
        {
            window.Show();
            foreach (var (text, streaming) in new[] { ("你", true), ("你好\r\n```cs\r\n1\r\n```", true), ("你好\r\n```cs\r\n1\r\n```", false) })
            {
                reply.Set(text, streaming);
                Settle();
                var box = FindEditor(host);
                if (host.ContentTemplate != resources["ReplyLegacyText"] || box == null || !box.IsReadOnly || box.Text != text)
                    throw new InvalidOperationException("Legacy output changed renderer or lost reply text.");
                box.Select(0, 1);
                if (box.SelectedText != "你") throw new InvalidOperationException("Legacy reply selection failed.");
            }
            window.Resources["LegacyPlainTextReplies"] = WindowsCompatibilityService.Evaluate(win7, WindowsCompatibilityMode.Disabled).UseLegacyTextRendering;
            Settle();
            if (host.ContentTemplate != resources["ReplyMarkdown"])
                throw new InvalidOperationException("Completed reply did not restore Markdown after switching modes.");
            reply.Set("more", true);
            Settle();
            if (host.ContentTemplate != resources["ReplyStreamingText"])
                throw new InvalidOperationException("Streaming reply did not restore Markdown after switching modes.");
        }
        finally { window.Close(); }

        void Settle()
        {
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(window.UpdateLayout));
        }
    }

    private static TextBox? FindEditor(DependencyObject parent)
    {
        if (parent is TextBox editor) return editor;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (FindEditor(VisualTreeHelper.GetChild(parent, i)) is { } child) return child;
        return null;
    }
}
