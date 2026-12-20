using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using XCL2.App.Services;
using XCL2.App.Services.Worlds;

namespace XCL2.App.Views.Tools;

internal sealed class NbtEditorTool : StackPanel
{
    private readonly MainWindow _owner;
    private readonly Button _open = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };

    internal NbtEditorTool(MainWindow owner)
    {
        _owner = owner;
        Margin = new Thickness(8, 12, 8, 12);
        Children.Add(new TextBlock { Text = Loc.T("Str_Nbt_Title", "NBT 文件编辑器"), FontSize = 20, FontWeight = FontWeights.SemiBold });
        Children.Add(new TextBlock { Text = Loc.T("Str_Nbt_Help", "打开 Java 版 NBT 文件以编辑现有标签。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 14) });
        _open.Content = Loc.T("Str_Nbt_Open", "打开 NBT 文件…"); _open.HorizontalAlignment = HorizontalAlignment.Left;
        _open.Click += async (_, _) => await OpenAsync();
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        Children.Add(_open); Children.Add(_status);
    }

    private async Task OpenAsync()
    {
        var picker = new OpenFileDialog { Title = Loc.T("Str_Nbt_Open", "打开 NBT 文件…"), Filter = "NBT (*.dat, *.nbt, *.dat_old)|*.dat;*.nbt;*.dat_old|*.*|*.*", CheckFileExists = true };
        if (picker.ShowDialog(_owner) != true) return;
        _open.IsEnabled = false; _status.Text = "";
        try
        {
            var file = await Task.Run(() => NbtFileEditor.Open(picker.FileName));
            new NbtEditorWindow(_owner, file).ShowDialog();
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        { _status.Text = Loc.T("Str_Nbt_Unsupported", "请选择完整的 Java 版 NBT 文件，最大 64 MiB。"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { _status.Text = Loc.F("Str_Nbt_Failed", "无法处理文件：{0}", ex.Message); }
        finally { _open.IsEnabled = true; }
    }
}

internal sealed class NbtEditorWindow : Window
{
    private const int PageSize = 96;
    private readonly MainWindow _launcher;
    private readonly NbtFileEditor _file;
    private readonly TreeView _tree = new();
    private readonly Button _edit = new(), _save = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 72 };
    private bool _saving;

    internal NbtEditorWindow(MainWindow owner, NbtFileEditor file)
    {
        _launcher = owner; _file = file; Owner = owner;
        Title = Loc.T("Str_Nbt_Title", "NBT 文件编辑器") + " — " + Path.GetFileName(file.FilePath);
        Width = 730; Height = 590; MinWidth = 360; MinHeight = 270;
        MaxWidth = SystemParameters.WorkArea.Width; MaxHeight = SystemParameters.WorkArea.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; FlowDirection = owner.FlowDirection;
        SetResourceReference(BackgroundProperty, "PanelBrush"); SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        var body = new DockPanel { Margin = new Thickness(18) }; Content = body;
        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 10) }; DockPanel.SetDock(heading, Dock.Top); body.Children.Add(heading);
        heading.Children.Add(new TextBlock { Text = file.FilePath, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = file.FilePath, FlowDirection = FlowDirection.LeftToRight, FontWeight = FontWeights.SemiBold });
        string compression = file.Document.Compression switch { 1 => "GZip", 2 => "zlib", _ => Loc.T("Str_Nbt_Raw", "未压缩") };
        heading.Children.Add(new TextBlock { Text = Loc.F("Str_Nbt_Heading", "根标签：{0} · {1}", file.Root.TypeName, compression) });
        var footer = new StackPanel { Margin = new Thickness(0, 10, 0, 0) }; DockPanel.SetDock(footer, Dock.Bottom); body.Children.Add(footer);
        var buttons = new WrapPanel(); footer.Children.Add(buttons);
        _edit.Content = Loc.T("Str_Nbt_Edit", "编辑所选值…"); _save.Content = Loc.T("Str_Nbt_Save", "保存并备份原文件"); _save.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(_edit); buttons.Children.Add(_save); _edit.IsEnabled = false; _save.IsEnabled = false;
        _edit.Click += (_, _) => EditValue(); _save.Click += async (_, _) => await SaveAsync();
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite); footer.Children.Add(_status);
        _tree.SetResourceReference(Control.BackgroundProperty, SystemColors.WindowBrushKey);
        _tree.SetResourceReference(Control.ForegroundProperty, SystemColors.WindowTextBrushKey);
        var headerText = new Style(typeof(TextBlock));
        headerText.Setters.Add(new Setter(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(TreeViewItem), 1)
        }));
        _tree.Resources[typeof(TextBlock)] = headerText;
        AutomationProperties.SetName(_tree, Loc.T("Str_Nbt_Tree", "NBT 标签树"));
        _tree.SelectedItemChanged += (_, _) => _edit.IsEnabled = !_saving && _tree.SelectedItem is TreeViewItem { Tag: NbtField { CanEdit: true } };
        _tree.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && _edit.IsEnabled) { e.Handled = true; EditValue(); } };
        body.Children.Add(_tree);
        var root = Item(file.Root); _tree.Items.Add(root); root.IsExpanded = true; root.IsSelected = true;
        Closing += OnClosing;
    }

    private static string Header(NbtField node)
    {
        string name = node.Name.Length == 0 ? Loc.T("Str_Nbt_EmptyRoot", "无名称") : node.Name;
        if (!node.CanEdit) return $"{name}  ·  {node.TypeName} [{node.Count}]";
        string value = node.ValueText;
        if (value.Length > 90) value = value[..90] + "…";
        return $"{name}  ·  {node.TypeName}   {value.Replace('\r', ' ').Replace('\n', ' ')}";
    }

    private TreeViewItem Item(NbtField node)
    {
        var item = new TreeViewItem { Header = Header(node), Tag = node };
        if (node.Count > 0) Lazy(item, () => Populate(item, node, 0, node.Count));
        if (node.CanEdit) item.MouseDoubleClick += (_, e) => { e.Handled = true; item.IsSelected = true; EditValue(); };
        return item;
    }

    private static void Lazy(TreeViewItem node, Action populate)
    {
        node.Items.Add(new TreeViewItem());
        void Expand(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource != node) return;
            node.Expanded -= Expand; node.Items.Clear(); populate();
        }
        node.Expanded += Expand;
    }

    private void Populate(TreeViewItem target, NbtField field, int start, int length)
    {
        if (length <= PageSize)
        {
            foreach (var child in field.Children(start, length)) target.Items.Add(Item(child));
            return;
        }
        int step = PageSize;
        while ((length + (long)step - 1) / step > PageSize) step *= PageSize;
        for (int i = start; i < start + length; i += step)
        {
            int first = i, count = Math.Min(step, start + length - i);
            var range = new TreeViewItem { Header = $"[{first}…{first + count - 1}]" };
            Lazy(range, () => Populate(range, field, first, count)); target.Items.Add(range);
        }
    }

    private void EditValue()
    {
        if (_saving || _tree.SelectedItem is not TreeViewItem { Tag: NbtField { CanEdit: true } field } row) return;
        var dialog = new Window { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, SizeToContent = SizeToContent.Height,
            Width = Math.Min(540, ActualWidth), MinWidth = 260, ResizeMode = ResizeMode.CanResizeWithGrip, MaxHeight = MaxHeight,
            Title = Loc.T("Str_Nbt_Edit", "编辑所选值…"), FlowDirection = FlowDirection };
        dialog.SetResourceReference(BackgroundProperty, "PanelBrush"); dialog.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        var panel = new StackPanel { Margin = new Thickness(16) }; dialog.Content = panel;
        var box = new TextBox { Text = field.ValueText, MaxLength = ushort.MaxValue, AcceptsReturn = field.TypeName == "String", MinHeight = 30,
            MaxHeight = 240, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(new TextBlock { Text = (field.Name.Length > 0 ? field.Name + " · " : "") + field.TypeName, TextWrapping = TextWrapping.Wrap });
        var label = new Label { Content = Loc.T("Str_Nbt_Value", "新值"), Target = box }; panel.Children.Add(label); panel.Children.Add(box);
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap }; AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite); panel.Children.Add(error);
        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) }; panel.Children.Add(actions);
        var ok = new Button { Content = Loc.T("Str_Common_Ok", "确定"), IsDefault = true };
        var cancel = new Button { Content = Loc.T("Str_Common_Cancel", "取消"), IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        actions.Children.Add(ok); actions.Children.Add(cancel);
        ok.Click += (_, _) =>
        {
            if (!field.TrySet(box.Text)) { error.Text = Loc.F("Str_Nbt_Invalid", "输入值不符合 {0} 类型或超出范围。", field.TypeName); return; }
            dialog.DialogResult = true;
        };
        dialog.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        if (dialog.ShowDialog() == true) { row.Header = Header(field); _save.IsEnabled = _file.IsDirty; _status.Text = ""; }
    }

    private async Task SaveAsync()
    {
        if (_saving || !_file.IsDirty) return;
        _saving = true; _tree.IsEnabled = _edit.IsEnabled = _save.IsEnabled = false;
        try
        {
            if (_file.WorldDirectory is string world && await WorldRunningState.IsRunningAsync(_launcher, world))
            { _status.Text = Loc.T("Str_Legacy_bbe2f95330353517", "请先退出使用此存档的游戏或停止服务器，再修改或生成副本。"); return; }
            string backup = await Task.Run(_file.Save);
            _status.Text = Loc.F("Str_Nbt_Saved", "已保存。原文件备份：{0}", backup); _status.ToolTip = backup;
        }
        catch (NbtFileChangedException) { _status.Text = Loc.T("Str_Nbt_Changed", "文件已被其他程序更改。请重新打开后再编辑。"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        { _status.Text = Loc.F("Str_Nbt_Failed", "无法处理文件：{0}", ex.Message); }
        finally { _saving = false; _save.IsEnabled = _file.IsDirty; _tree.IsEnabled = true; _edit.IsEnabled = _tree.SelectedItem is TreeViewItem { Tag: NbtField { CanEdit: true } }; }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_saving) { e.Cancel = true; return; }
        if (_file.IsDirty) e.Cancel = OwnedMessageDialog.Show(this, Loc.T("Str_Nbt_Discard", "放弃此文件中尚未保存的修改？"),
            Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes;
    }
}
