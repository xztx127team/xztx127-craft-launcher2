using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>An explicit Java -jar entry point, separate from Minecraft instance launch/repair.</summary>
internal sealed class DirectJarLaunchDialog : OverlayDialogControl
{
    internal enum RequestedAction { Start, Export }
    internal DirectJarRequest? Request { get; private set; }
    internal RequestedAction? Action { get; private set; }

    private readonly TextBox _java = new(), _jar = new(), _workingDirectory = new();
    private readonly TextBox _jvmArguments = new(), _jarArguments = new();
    private readonly TextBlock _validation = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 8) };
    private bool _changingDefaultDirectory, _directoryChosenByUser;

    internal DirectJarLaunchDialog(string? initialDirectory, string? selectedJava)
    {
        Width = 640;
        var body = new StackPanel { Margin = new Thickness(24) };
        body.Children.Add(new TextBlock
        {
            Text = XCL2.App.Services.Loc.T("Str_Legacy_3b80798511804776", "直接运行可执行 JAR"), FontSize = 22, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });
        var description = new TextBlock
        {
            Text = XCL2.App.Services.Loc.T("Str_Legacy_a9e8e80477b98605", "自行选择 Java 和 JAR，使用独立 Java 进程运行。此入口执行 java -jar，不读取 Minecraft 版本描述、不检查或下载游戏依赖，也不需要选择游戏账号。"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0)
        };
        description.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        body.Children.Add(description);
        var note = new TextBlock
        {
            Text = XCL2.App.Services.Loc.T("Str_Legacy_ec753c6db6ee3199", "JAR 必须提供可执行的 Main-Class。普通 Minecraft 客户端 JAR 可能没有这个入口，不能保证直接运行；选中文件不会自动执行，点击下方启动按钮才会运行。"),
            TextWrapping = TextWrapping.Wrap
        };
        var noteCard = new Border { Child = note, CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0, 12, 0, 4) };
        noteCard.SetResourceReference(Border.BackgroundProperty, "SideBrush");
        body.Children.Add(noteCard);

        _java.Text = selectedJava ?? "";
        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
            _workingDirectory.Text = initialDirectory;
        AddPathField(body, XCL2.App.Services.Loc.T("Str_Legacy_d256cc3172ee01b4", "Java 程序"), _java, "选择 Java", () => PickFile(_java,
            XCL2.App.Services.Loc.T("Str_Legacy_10ffa3c090b98f87", "选择 java.exe 或 javaw.exe"), "Java 程序 (java.exe;javaw.exe)|java.exe;javaw.exe|Windows 程序 (*.exe)|*.exe"));
        AddPathField(body, XCL2.App.Services.Loc.T("Str_Legacy_3ddd0be3a9e1f410", "可执行 JAR"), _jar, "选择 JAR", () => PickFile(_jar,
            XCL2.App.Services.Loc.T("Str_Legacy_890b348a6e085a38", "选择要运行的可执行 JAR"), "Java 程序包 (*.jar)|*.jar"));
        AddPathField(body, XCL2.App.Services.Loc.T("Str_Legacy_ced04ad775dc7f28", "工作目录"), _workingDirectory, "选择目录", PickWorkingDirectory);
        _workingDirectory.TextChanged += (_, _) => { if (!_changingDefaultDirectory) _directoryChosenByUser = true; };
        _jar.TextChanged += (_, _) => UpdateDefaultWorkingDirectory();
        var directoryHint = new TextBlock
        {
            Text = XCL2.App.Services.Loc.T("Str_Legacy_5a63307efa9150e2", "选择 JAR 后默认使用它所在的目录；也可以指定其他已有目录。"),
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 4, 0, 10)
        };
        directoryHint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        body.Children.Add(directoryHint);

        var advanced = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        AddArguments(advanced, XCL2.App.Services.Loc.T("Str_Legacy_0e6f89d132003a99", "JVM 参数（位于 -jar 前）"), _jvmArguments);
        AddArguments(advanced, XCL2.App.Services.Loc.T("Str_Legacy_c16291dd4408e99a", "JAR 程序参数（位于 JAR 路径后）"), _jarArguments);
        advanced.Children.Add(new TextBlock
        {
            Text = XCL2.App.Services.Loc.T("Str_Legacy_6eed48dd12494aa2", "参数中的空格值请用双引号包围。这里填写 Java 参数，不是命令提示符命令。"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), FontSize = 12
        });
        body.Children.Add(new Expander
        {
            Header = new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_07fc6ad510176255", "高级参数（可选）"), TextWrapping = TextWrapping.Wrap },
            Content = advanced
        });
        _validation.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        body.Children.Add(_validation);

        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = ActionButton(XCL2.App.Services.Loc.T("Str_Legacy_d1a0fa0d9708fa2b", "取消"), "SecondaryButton", () => CloseWith(false));
        var export = ActionButton(XCL2.App.Services.Loc.T("Str_Legacy_3f29043be13a64fd", "只导出启动脚本"), "SecondaryButton", () => Submit(RequestedAction.Export));
        var start = ActionButton(XCL2.App.Services.Loc.T("Str_Legacy_b2d6f4819563097d", "启动选中的 JAR"), "PrimaryButton", () => Submit(RequestedAction.Start));
        actions.Children.Add(cancel); actions.Children.Add(export); actions.Children.Add(start); body.Children.Add(actions);
        Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        if (Application.Current?.MainWindow is { } owner)
            OverlayViewportSizing.Observe(this, owner, viewport =>
            {
                Width = Math.Min(640, viewport.Width); MaxHeight = viewport.Height;
                foreach (var button in new[] { cancel, export, start }) button.MaxWidth = Math.Max(24, Width - 56);
            });
    }

    private static Button ActionButton(string title, string style, System.Action action)
    {
        var button = new Button { Content = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(4), Padding = new Thickness(12, 8, 12, 8) };
        button.SetResourceReference(StyleProperty, style);
        button.Click += (_, _) => action();
        return button;
    }

    private static void AddPathField(Panel body, string label, TextBox input, string buttonTitle, System.Action browse)
    {
        body.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 5) });
        input.MinHeight = 34; input.VerticalContentAlignment = VerticalAlignment.Center;
        System.Windows.Automation.AutomationProperties.SetName(input, label);
        var row = new Grid(); row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        input.Margin = new Thickness(0, 0, 8, 0); row.Children.Add(input);
        var button = ActionButton(buttonTitle, "SecondaryButton", browse); button.Margin = new Thickness(0); Grid.SetColumn(button, 1); row.Children.Add(button);
        body.Children.Add(row);
    }

    private static void AddArguments(Panel parent, string title, TextBox input)
    {
        parent.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 5) });
        input.AcceptsReturn = true; input.TextWrapping = TextWrapping.Wrap; input.MinHeight = 58; input.MaxHeight = 120;
        input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        System.Windows.Automation.AutomationProperties.SetName(input, title);
        parent.Children.Add(input);
    }

    private void PickFile(TextBox target, string title, string filter)
    {
        try
        {
            var chooser = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true, Multiselect = false };
            if (Directory.Exists(_workingDirectory.Text)) chooser.InitialDirectory = _workingDirectory.Text;
            if (chooser.ShowDialog() == true) target.Text = chooser.FileName;
        }
        catch (Exception error) { _validation.Text = XCL2.App.Services.Loc.F("Str_Legacy_0cd43f09d6067d4c", "无法打开文件选择器：{0}", (error.Message)); }
    }

    private void PickWorkingDirectory()
    {
        try
        {
            var chooser = new CompatibleFolderDialog { Title = XCL2.App.Services.Loc.T("Str_Legacy_bd2ac0f55d452796", "选择 Java 程序的工作目录") };
            if (Directory.Exists(_workingDirectory.Text)) chooser.InitialDirectory = _workingDirectory.Text;
            if (chooser.ShowDialog() == true)
            {
                _directoryChosenByUser = true;
                _workingDirectory.Text = chooser.FolderName;
            }
        }
        catch (Exception error) { _validation.Text = XCL2.App.Services.Loc.F("Str_Legacy_7348e62fc3a727fd", "无法打开目录选择器：{0}", (error.Message)); }
    }

    private void UpdateDefaultWorkingDirectory()
    {
        if (_directoryChosenByUser || string.IsNullOrWhiteSpace(_jar.Text)) return;
        try
        {
            if (!Path.IsPathFullyQualified(_jar.Text.Trim())) return;
            _changingDefaultDirectory = true;
            _workingDirectory.Text = Path.GetDirectoryName(Path.GetFullPath(_jar.Text.Trim())) ?? "";
        }
        catch { }
        finally { _changingDefaultDirectory = false; }
    }

    private void Submit(RequestedAction action)
    {
        try
        {
            var java = JavaEnvironmentPaths.ResolveExecutable(_java.Text) ?? _java.Text.Trim(); var jar = _jar.Text.Trim(); var directory = _workingDirectory.Text.Trim();
            if (!Path.IsPathFullyQualified(java) || !File.Exists(java)) throw new InvalidDataException(XCL2.App.Services.Loc.T("Str_Legacy_67a184e5b3b6614d", "请选择实际存在的 Java 程序。"));
            if (!Path.IsPathFullyQualified(jar) || !File.Exists(jar) || !Path.GetExtension(jar).Equals(".jar", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(XCL2.App.Services.Loc.T("Str_Legacy_6bc065f4a5fa02ae", "请选择实际存在的 .jar 文件。"));
            if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory)) throw new InvalidDataException(XCL2.App.Services.Loc.T("Str_Legacy_df5f1da921582bf4", "请选择实际存在的工作目录。"));
            Request = new DirectJarRequest(Path.GetFullPath(java), Path.GetFullPath(jar), Path.GetFullPath(directory),
                string.IsNullOrWhiteSpace(_jvmArguments.Text) ? null : _jvmArguments.Text,
                string.IsNullOrWhiteSpace(_jarArguments.Text) ? null : _jarArguments.Text);
            Action = action;
            CloseWith(true);
        }
        catch (Exception error) { _validation.Text = error.Message; }
    }
}
