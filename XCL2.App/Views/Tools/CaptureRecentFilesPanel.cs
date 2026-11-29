using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using XCL2.App.Services;

namespace XCL2.App.Views.Tools;

internal sealed class CaptureRecentFilesPanel : UserControl
{
    private readonly CaptureCoordinator _coordinator;
    private readonly ComboBox _files = new() { MinWidth = 160, HorizontalContentAlignment = HorizontalAlignment.Stretch, DisplayMemberPath = nameof(Entry.Label) };
    private readonly Image _preview = new() { Stretch = Stretch.Uniform, MaxHeight = 240, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _details = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private readonly WrapPanel _actions = new();
    private readonly Button _copy;
    private readonly Button _open;
    private readonly SemaphoreSlim _decoder = new(1, 1);
    private int _version;

    private sealed record Entry(string Path)
    {
        internal bool Video => System.IO.Path.GetExtension(Path).ToLowerInvariant() is ".mp4" or ".mkv" or ".avi";
        public string Label => System.IO.Path.GetFileName(Path);
    }

    internal CaptureRecentFilesPanel(CaptureCoordinator coordinator)
    {
        _coordinator = coordinator;
        var layout = new StackPanel { Margin = new Thickness(12), MaxWidth = 880 };
        Content = new ScrollViewer { Content = layout, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        layout.Children.Add(new TextBlock { Text = Loc.T("Str_Capture_RecentHeading", "本次启动中最近保存的文件"), Margin = new Thickness(0, 0, 0, 6), FontWeight = FontWeights.SemiBold });
        layout.Children.Add(_files);
        layout.Children.Add(_details);
        layout.Children.Add(_actions);
        layout.Children.Add(_preview);
        _files.SelectionChanged += async (_, _) => await PreviewAsync();
        _open = Action(Loc.T("Str_Capture_OpenFile", "打开文件"), entry =>
        {
            Process.Start(new ProcessStartInfo(entry.Path) { UseShellExecute = true });
            return Task.CompletedTask;
        });
        _copy = Action(Loc.T("Str_Capture_CopyPicture", "复制图片"), async entry =>
        {
            if (entry.Video) await CaptureCoordinator.CopyFilesAsync(new[] { entry.Path });
            else await CaptureCoordinator.CopyScreenshotAsync(entry.Path);
            ToastService.ShowSuccess(entry.Video ? Loc.T("Str_Capture_MovieCopied", "已复制视频文件") : Loc.T("Str_Capture_ImageCopied", "已复制图片"));
        });
        Action(Loc.T("Str_Capture_Reveal", "在文件夹中定位"), entry =>
        {
            ShellLocationService.SelectFile(entry.Path);
            return Task.CompletedTask;
        });
        Loaded += (_, _) => { coordinator.RecentFilesChanged += Reload; Reload(); };
        Unloaded += (_, _) => { coordinator.RecentFilesChanged -= Reload; _version++; _preview.Source = null; };
    }

    private Button Action(string title, Func<Entry, Task> run)
    {
        var button = new Button { Content = title, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 5, 10, 5) };
        _actions.Children.Add(button);
        button.Click += async (_, _) =>
        {
            if (_files.SelectedItem is not Entry entry) return;
            try
            {
                var ext = System.IO.Path.GetExtension(entry.Path).ToLowerInvariant();
                if (ext is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".tif" or ".tiff" or ".mp4" or ".mkv" or ".avi"))
                    throw new IOException(Loc.T("Str_Capture_UnknownFile", "无法识别此捕获文件的格式。"));
                if (!File.Exists(entry.Path)) throw new FileNotFoundException(Loc.T("Str_Legacy_25f5d1d1ca005027", "文件已移动或删除。"));
                await run(entry);
            }
            catch (Exception ex) { MessageBoxDialog.ShowWarning(ex.Message, title); }
        };
        return button;
    }

    private void Reload()
    {
        var selected = _files.SelectedItem as Entry;
        var entries = _coordinator.RecentFiles.Select(path => new Entry(path)).ToArray();
        _files.ItemsSource = entries;
        _files.SelectedItem = entries.FirstOrDefault(e => e == selected) ?? entries.FirstOrDefault();
        if (_files.SelectedIndex < 0) _ = PreviewAsync();
    }

    private async Task PreviewAsync()
    {
        int version = ++_version;
        _preview.Source = null;
        var entry = _files.SelectedItem as Entry;
        _files.IsEnabled = entry != null;
        _actions.IsEnabled = entry != null;
        _details.Text = entry?.Path ?? Loc.T("Str_Capture_RecentEmpty", "完成截屏或录屏后，可以在这里查看、复制和打开文件。");
        if (entry == null) return;
        _open.Content = entry.Video ? Loc.T("Str_Capture_PlayMovie", "播放视频") : Loc.T("Str_Capture_OpenPicture", "打开原图");
        _copy.Content = entry.Video ? Loc.T("Str_Capture_CopyMovieFile", "复制视频文件") : Loc.T("Str_Capture_CopyPicture", "复制图片");
        if (entry.Video) return;
        await _decoder.WaitAsync();
        try
        {
            if (version != _version || !IsLoaded) return;
            var image = await Task.Run(() => CaptureImagePreview.Read(entry.Path, 640, 320));
            if (version == _version && IsLoaded) _preview.Source = image;
        }
        catch (Exception ex)
        {
            if (version == _version && IsLoaded) _details.Text = entry.Path + Environment.NewLine + Loc.F("Str_Capture_PreviewError", "无法预览：{0}", ex.Message);
        }
        finally { _decoder.Release(); }
    }
}
