using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal sealed class SharedEditionsDialog : OverlayDialogControl
{
    public SharedEditionsDialog(MainWindow owner)
    {
        MinWidth = 420; MaxWidth = 600; MaxHeight = 600;
        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_83421855e5acf99a", "实验性功能三 · 双版本共用目录"), FontSize = 20, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_054ccecc52e2affe", "选择父目录后创建一个新的双版本工作区。Java 使用 Java/.minecraft，基岩版下载与安装使用 Bedrock。两个版本的文件放在同一父目录下，存档格式彼此独立；现有游戏不会被搬移或合并。此操作不会安装游戏或修改微软商店应用目录。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 14) });
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12) };
        var create = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_800a8f995e0c25f1", "选择父目录并创建"), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 8, 12, 8) };
        create.Click += (_, _) =>
        {
            if (!ExperimentalAccessDialog.EnsureAccess("shared-editions")) return;
            var authorization = TokenGateService.AuthorizationId("shared-editions");
            var chooser = new CompatibleFolderDialog { Title = XCL2.App.Services.Loc.T("Str_Legacy_e3dda6a8a8a00abd", "选择双版本工作区的父目录") };
            if (chooser.ShowDialog() != true) return;
            try
            {
                var current = TokenGateService.GetStatus("shared-editions");
                if (!current.IsUnlocked || authorization.Length == 0 || current.AuthorizationId != authorization)
                {
                    status.Text = XCL2.App.Services.Loc.T("Str_Legacy_998b7cc8040a9f46", "选择目录期间授权已过期或更换，请重新解锁后再创建。");
                    return;
                }
                var paths = SharedEditionsWorkspace.Create(chooser.FolderName);
                var cfg = owner.ConfigService.Config;
                var previousBedrockDirectory = cfg.BedrockClientDefaultDownloadDir;
                var addedFolder = new GameFolder { Name = "双版本工作区 · Java", Path = paths.Java };
                cfg.Folders.Add(addedFolder); cfg.BedrockClientDefaultDownloadDir = paths.Bedrock;
                try { owner.ConfigService.Save(); }
                catch
                {
                    cfg.Folders.Remove(addedFolder); cfg.BedrockClientDefaultDownloadDir = previousBedrockDirectory;
                    throw;
                }
                owner.RefreshVersionsPageIfActive();
                status.Text = XCL2.App.Services.Loc.F("Str_Legacy_b802f28846073c19", "已创建：{0}\nJava 目录已添加到版本列表；基岩版后续下载默认放入 Bedrock。", (paths.Root));
                var open = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_90f1cac909d9c055", "打开工作区"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 8) };
                open.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(paths.Root) { UseShellExecute = true }); } catch (Exception ex) { status.Text = ex.Message; } };
                panel.Children.Insert(panel.Children.Count - 1, open); create.IsEnabled = false;
            }
            catch (Exception ex) { status.Text = XCL2.App.Services.Loc.F("Str_Legacy_928ec5fa7d667d74", "创建未完成：{0}", (ex.Message)); }
        };
        panel.Children.Add(create); panel.Children.Add(status);
        var close = new Button { Content = XCL2.App.Services.Loc.T("Str_Common_Close", "关闭"), HorizontalAlignment = HorizontalAlignment.Right }; close.Click += (_, _) => Close(); panel.Children.Add(close);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}
