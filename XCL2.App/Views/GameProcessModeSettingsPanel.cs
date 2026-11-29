using System.Windows;
using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>The process choice has its own explicit save; it applies to future launches only.</summary>
internal sealed class GameProcessModeSettingsPanel : UserControl
{
    private readonly MainWindow _owner;
    private readonly CheckBox _embedded;
    private readonly TextBlock _state;
    private readonly Button _save;
    internal event EventHandler? Saved;

    internal GameProcessModeSettingsPanel(MainWindow owner)
    {
        _owner = owner;
        var body = new StackPanel { Margin = new Thickness(8, 10, 8, 6) };
        body.Children.Add(Label(XCL2.App.Services.Loc.T("Str_Legacy_b16023bd1f8058f8", "默认使用独立游戏进程：关闭启动器后游戏继续运行。只有触屏模式中明确选择“启动器和游戏一起关闭”才同时结束对应游戏。")));
        _embedded = new CheckBox
        {
            Content = Label(XCL2.App.Services.Loc.T("Str_Legacy_e4561e1fb521341f", "在启动器进程内运行 JVM（实验性，默认关闭）")),
            IsChecked = owner.ConfigService.Config.GameProcessMode == GameProcessMode.InProcessJvm,
            Margin = new Thickness(0, 8, 0, 8)
        };
        body.Children.Add(_embedded);
        System.Windows.Automation.AutomationProperties.SetName(_embedded, XCL2.App.Services.Loc.T("Str_Legacy_c46b32db003fddf5", "在启动器进程内运行 JVM，实验性，默认关闭"));
        body.Children.Add(Label(XCL2.App.Services.Loc.T("Str_Legacy_26b4915d7eb44801", "进程内模式直接在启动器中加载 JVM，不创建独立 Java 进程。游戏与启动器共用生存期：退出启动器、JVM 原生崩溃或游戏直接终止 JVM，可能一起结束双方并丢失未保存数据。需要匹配启动器架构的 Java；一个启动器进程只尝试创建一次 JVM，再次游玩需重启启动器。")));
        body.Children.Add(Label(XCL2.App.Services.Loc.T("Str_Legacy_26611e8fe6f41aaa", "更改只影响下一次启动，不能把已经运行的游戏转换成独立进程。迁移后的验证测试使用独立进程，以便失败后仍能查看记录和回退。")));
        body.Children.Add(Label(XCL2.App.Services.Loc.T("Str_Legacy_992163926d15bd4d", "暂不支持 Java 代理（包括部分皮肤/认证补丁）、启动前命令、插件独立环境变量和旧版触屏兼容层。遇到这些设置时会提示改用独立进程；请选择真实 Java 安装目录中的可执行文件。原生工作目录与环境仍属于启动器。")));
        _state = Label(DescribeSaved());
        body.Children.Add(_state);
        _save = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_ccc36821cad02d21", "保存游戏启动方式"), Padding = new Thickness(12, 7, 12, 7), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), IsEnabled = false };
        _save.Click += Save;
        System.Windows.Automation.AutomationProperties.SetName(_save, XCL2.App.Services.Loc.T("Str_Legacy_ccc36821cad02d21", "保存游戏启动方式"));
        _embedded.Checked += (_, _) => DraftChanged();
        _embedded.Unchecked += (_, _) => DraftChanged();
        body.Children.Add(_save);
        Content = body;
        DraftChanged();
    }

    private string DescribeSaved() => _owner.ConfigService.Config.GameProcessMode switch
    {
        GameProcessMode.InProcessJvm => XCL2.App.Services.Loc.T("Str_Legacy_bd38c7681dfc6ac0", "已保存：进程内 JVM。退出时会提示共同终止与数据风险。"),
        GameProcessMode.Detached => XCL2.App.Services.Loc.T("Str_Legacy_63bbd2cb94c68183", "已保存：独立游戏进程（默认）。普通退出启动器保留游戏。"),
        _ => XCL2.App.Services.Loc.T("Str_Legacy_c8d51729ae88c65f", "配置中的游戏进程模式无效，请保存为独立进程。")
    };

    private void DraftChanged()
    {
        var draft = _embedded.IsChecked == true ? GameProcessMode.InProcessJvm : GameProcessMode.Detached;
        _save.IsEnabled = draft != _owner.ConfigService.Config.GameProcessMode;
        _state.Text = _save.IsEnabled ? XCL2.App.Services.Loc.T("Str_Legacy_eade0551f0f2fe75", "有尚未保存的启动方式调整。") : DescribeSaved();
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        var next = _embedded.IsChecked == true ? GameProcessMode.InProcessJvm : GameProcessMode.Detached;
        var previous = _owner.ConfigService.Config.GameProcessMode;
        if (next == previous) return;
        if (next == GameProcessMode.InProcessJvm && !MessageBoxDialog.ShowDangerConfirm(
            XCL2.App.Services.Loc.T("Str_Legacy_d2d130053c3c3f93", "启用后，游戏和启动器会共用进程。关闭启动器会终止游戏，未保存的世界可能丢失或损坏；游戏原生崩溃也可能终止启动器。\n\n建议保留独立进程模式。进程内模式还要求 Java 与启动器架构一致，且每次启动器运行只允许创建一次 JVM。确定启用吗？"),
            XCL2.App.Services.Loc.T("Str_Legacy_3071e7d8d663b5ee", "确认启用进程内 JVM"), XCL2.App.Services.Loc.T("Str_Legacy_61a7437227749bec", "保留当前设置"), XCL2.App.Services.Loc.T("Str_Legacy_d1e1aeaccfdc329a", "了解风险，启用进程内 JVM"))) return;
        try
        {
            _owner.ConfigService.Config.GameProcessMode = next;
            _owner.ConfigService.Save();
            _state.Text = DescribeSaved();
            _save.IsEnabled = false;
        }
        catch (Exception ex)
        {
            _owner.ConfigService.Config.GameProcessMode = previous;
            _state.Text = XCL2.App.Services.Loc.F("Str_Legacy_5d4a61e42ec09d1b", "设置未保存，原启动方式不变：{0}", (ex.Message));
            return;
        }
        Saved?.Invoke(this, EventArgs.Empty);
    }

    private static TextBlock Label(string text) => new()
    { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 7) };
}
