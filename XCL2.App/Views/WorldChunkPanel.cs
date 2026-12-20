using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using XCL2.App.Services;
using XCL2.App.Services.Worlds;

namespace XCL2.App.Views;

internal sealed class WorldChunkPanel : UserControl
{
    private readonly ComboBox _dimension = new() { DisplayMemberPath = nameof(WorldMapDimension.DisplayName), MinWidth = 130 };
    private readonly TextBox _cx = new() { Text = "0", Width = 100 }, _cz = new() { Text = "0", Width = 100 };
    private readonly TextBox _lx = new() { Text = "0", Width = 65 }, _ly = new() { Text = "64", Width = 65 }, _lz = new() { Text = "0", Width = 65 };
    private readonly ComboBox _block = new() { ItemsSource = WorldArchiveService.EditableBlocks, SelectedIndex = 1, MinWidth = 180 };
    private readonly TextBlock _status = new() { Text = XCL2.App.Services.Loc.T("Str_Legacy_80e1692c3f625964", "选择存档后输入区块坐标。区块坐标 = 方块坐标 ÷ 16，向下取整。"), TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _details = new() { IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("Consolas"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly StackPanel _controls = new();
    private readonly Func<string, Task<bool>> _ensureStopped;
    private WorldArchive? _world;
    private bool _busy;
    public event Action? Changed;
    public WorldChunkPanel(Func<string, Task<bool>> ensureStopped)
    {
        _ensureStopped = ensureStopped;
        var grid = new Grid { Margin = new Thickness(12) };
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto }); grid.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) }); grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var selection = new WrapPanel(); Field(selection, XCL2.App.Services.Loc.T("Str_Legacy_a32392b43c2ec7c1", "维度"), _dimension); Field(selection, XCL2.App.Services.Loc.T("Str_Legacy_6426c9e92945002d", "区块 X"), _cx); Field(selection, "Z", _cz); _controls.Children.Add(selection);
        var actions = new WrapPanel(); _controls.Children.Add(actions);
        Button(actions, XCL2.App.Services.Loc.T("Str_Legacy_05db48d12c8e996d", "读取区块"), InspectAsync); Button(actions, XCL2.App.Services.Loc.T("Str_Legacy_25925773530ac9b9", "导出区块包"), ExportAsync); Button(actions, XCL2.App.Services.Loc.T("Str_Legacy_59c9ecea02212ba3", "导入区块数据"), ImportAsync); Button(actions, XCL2.App.Services.Loc.T("Str_Legacy_7ef86620b355f4d9", "删除区块"), DeleteAsync); Button(actions, XCL2.App.Services.Loc.T("Str_Legacy_2a8a0408004a18fa", "恢复区块备份"), RestoreAsync);
        var edit = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        Field(edit, XCL2.App.Services.Loc.T("Str_Legacy_4808eab94e9859b4", "局部 X"), _lx); Field(edit, XCL2.App.Services.Loc.T("Str_Legacy_c52026711aad6563", "绝对 Y"), _ly); Field(edit, XCL2.App.Services.Loc.T("Str_Legacy_09a407389761a7c5", "局部 Z"), _lz); Field(edit, XCL2.App.Services.Loc.T("Str_Legacy_efbb7e831d540174", "新方块"), _block); Button(edit, XCL2.App.Services.Loc.T("Str_Legacy_fcb67d30d8db46dc", "修改此方块"), EditAsync); _controls.Children.Add(edit);
        _controls.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_c3619f6c57d22940", "局部 X/Z 为 0–15。修改前自动备份并锁定存档；请退出游戏或服务器。删除包括地形、实体、兴趣点，游戏下次进入会重新生成。区块包保留原坐标和维度；原始 .nbt / .mca 仅导入地形，导入时会清除目标实体/POI。可在地图双击位置选择区块。"), TextWrapping = TextWrapping.Wrap, Opacity = .7, Margin = new Thickness(0, 8, 0, 10) });
        grid.Children.Add(_controls); Grid.SetRow(_details, 1); grid.Children.Add(_details); Grid.SetRow(_status, 2); _status.Margin = new Thickness(0, 8, 0, 0); grid.Children.Add(_status); Content = grid;
        _controls.IsEnabled = false;
    }
    private static void Field(Panel panel, string title, FrameworkElement element)
    { panel.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 4) }); element.Margin = new Thickness(0, 0, 10, 4); panel.Children.Add(element); }
    private void Button(Panel panel, string title, Func<Task> action)
    {
        var button = new Button { Content = title, Margin = new Thickness(0, 0, 8, 4) }; button.SetResourceReference(StyleProperty, "CompactActionButton");
        button.Click += async (_, _) =>
        { if (_busy) return; _busy = true; _controls.IsEnabled = false; try { await action(); } catch (Exception ex) { _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_20d3c639d1538823", "操作未完成：{0}", (ex.Message)); } finally { _busy = false; _controls.IsEnabled = _world != null; } };
        panel.Children.Add(button);
    }
    public void SetWorld(WorldArchive world, IReadOnlyList<WorldMapDimension>? dimensions = null)
    {
        _world = world; _dimension.ItemsSource = dimensions ?? WorldMapReader.Dimensions(world.Path); _dimension.SelectedIndex = 0;
        _cx.Text = WorldMapReader.FloorDiv(world.Settings.SpawnX ?? 0, 16).ToString(CultureInfo.InvariantCulture);
        _cz.Text = WorldMapReader.FloorDiv(world.Settings.SpawnZ ?? 0, 16).ToString(CultureInfo.InvariantCulture);
        _details.Clear(); _controls.IsEnabled = !_busy;
    }
    public void SelectBlock(WorldMapDimension dimension, int x, int y, int z)
    {
        _dimension.SelectedItem = (_dimension.ItemsSource as IEnumerable<WorldMapDimension>)?.FirstOrDefault(d => d.Id == dimension.Id);
        _cx.Text = WorldMapReader.FloorDiv(x, 16).ToString(CultureInfo.InvariantCulture); _cz.Text = WorldMapReader.FloorDiv(z, 16).ToString(CultureInfo.InvariantCulture);
        _lx.Text = (x & 15).ToString(CultureInfo.InvariantCulture); _lz.Text = (z & 15).ToString(CultureInfo.InvariantCulture); _ly.Text = y.ToString(CultureInfo.InvariantCulture);
        _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_042e8d13209c7ffd", "已选择方块 {0}, {1}, {2}。读取区块可检查内容，写入前仍需确认。", (x), (y), (z));
    }
    private (WorldArchive World, WorldMapDimension Dimension, int X, int Z) Selection()
    {
        if (_world == null || _dimension.SelectedItem is not WorldMapDimension dimension) throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_fb7cbcb5d0e21b3b", "请先选择存档与维度。"));
        if (!int.TryParse(_cx.Text, out int x) || !int.TryParse(_cz.Text, out int z)) throw new ArgumentException(XCL2.App.Services.Loc.T("Str_Legacy_200aa4e8aed8cf2f", "区块坐标需要整数。"));
        return (_world, dimension, x, z);
    }
    private async Task<bool> ConfirmAsync(string world, string message)
        => await _ensureStopped(world) && await MessageBoxDialog.ShowConfirmAsync(XCL2.App.Services.Loc.F("Str_Legacy_7876381e3507315d", "{0}\n\n存档：{1}\n写入前自动备份；请保持游戏关闭。", (message), (world)), XCL2.App.Services.Loc.T("Str_Legacy_3d8b606213d27756", "确认区块操作")) == true && await _ensureStopped(world);
    private async Task InspectAsync()
    {
        var s = Selection(); _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_64428d352a499550", "正在读取区块…");
        var info = await Task.Run(() => WorldArchiveService.InspectChunk(s.World.Path, s.Dimension, s.X, s.Z));
        if (_world != s.World) return;
        _details.Text = $"区块 {info.X}, {info.Z} · DataVersion {info.DataVersion}\n方块：{string.Join(", ", info.Blocks)}\n\n{info.Description}"; _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_7e90c8a1a7d3efe8", "区块已读取。");
    }
    private async Task ExportAsync()
    {
        var s = Selection(); var dialog = new Microsoft.Win32.SaveFileDialog { Filter = XCL2.App.Services.Loc.T("Str_Legacy_110a31704dbea688", "XCL2 区块包|*.xclchunk"), FileName = $"chunk-{s.X}-{s.Z}.xclchunk" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true || !await _ensureStopped(s.World.Path)) return;
        await Task.Run(() => WorldArchiveService.ExportChunk(s.World.Path, s.Dimension, s.X, s.Z, dialog.FileName)); _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_8aa11ef2ca515ef4", "区块已导出：{0}", (dialog.FileName));
    }
    private async Task ImportAsync()
    {
        var s = Selection(); var dialog = new Microsoft.Win32.OpenFileDialog { Filter = XCL2.App.Services.Loc.T("Str_Legacy_4bb53851c967adec", "区块数据（包 / NBT / MCA）|*.xclchunk;*.nbt;*.mca") };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        if (!await ConfirmAsync(s.World.Path, XCL2.App.Services.Loc.F("Str_Legacy_98886079b1b2ba7c", "将用 {0} 替换 {1} 的区块 {2}, {3}。\n包内没有实体/POI 时会移除目标对应数据。原始坐标、维度和版本需一致。MCA 只导入所选坐标的一个区块。", (dialog.FileName), (s.Dimension.DisplayName), (s.X), (s.Z)))) return;
        Complete(await Task.Run(() => WorldArchiveService.ImportChunk(s.World.Path, s.Dimension, s.X, s.Z, dialog.FileName)));
    }
    private async Task DeleteAsync()
    {
        var s = Selection(); if (!await ConfirmAsync(s.World.Path, XCL2.App.Services.Loc.F("Str_Legacy_ee5375eb3ca11f64", "删除 {0} 的区块 {1}, {2}（方块 X {3}–{4}，Z {5}–{6}）。\n该区块内建筑、生物和兴趣点将被移除。", (s.Dimension.DisplayName), (s.X), (s.Z), (s.X * 16), (s.X * 16 + 15), (s.Z * 16), (s.Z * 16 + 15)))) return;
        Complete(await Task.Run(() => WorldArchiveService.DeleteChunk(s.World.Path, s.Dimension, s.X, s.Z)));
    }
    private async Task EditAsync()
    {
        var s = Selection(); if (!int.TryParse(_lx.Text, out int x) || !int.TryParse(_ly.Text, out int y) || !int.TryParse(_lz.Text, out int z)) throw new ArgumentException(XCL2.App.Services.Loc.T("Str_Legacy_0fc5aa29496935ab", "方块坐标需要整数。"));
        string block = (string)_block.SelectedItem;
        if (!await ConfirmAsync(s.World.Path, XCL2.App.Services.Loc.F("Str_Legacy_e19014c8af313453", "将 {0} 的方块 {1}, {2}, {3} 修改为 {4}。\n原容器/方块实体的数据及此位置的计划刻将清除，光照与高度数据由游戏重建。", (s.Dimension.DisplayName), (s.X * 16 + x), (y), (s.Z * 16 + z), (block)))) return;
        Complete(await Task.Run(() => WorldArchiveService.SetChunkBlock(s.World.Path, s.Dimension, s.X, s.Z, x, y, z, block)));
    }
    private async Task RestoreAsync()
    {
        var s = Selection(); var picker = new CompatibleFolderDialog { Title = XCL2.App.Services.Loc.T("Str_Legacy_c8b8e9d5ea639fe2", "选择当前存档 xcl2-backups/chunks 下的一次备份目录") };
        if (picker.ShowDialog(Window.GetWindow(this)) != true || !await ConfirmAsync(s.World.Path, XCL2.App.Services.Loc.F("Str_Legacy_b3d0f652283e785a", "恢复这次区块操作涉及的 Region 文件。若它们已有后续改动，将拒绝覆盖。\n{0}", (picker.FolderName)))) return;
        await Task.Run(() => WorldArchiveService.RestoreChunkBackup(s.World.Path, picker.FolderName)); _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_d458afeb768135cf", "区块备份已恢复。"); Changed?.Invoke();
    }
    private void Complete(string backup) { _details.Clear(); _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_a42e29e026e96772", "区块操作完成。备份：{0}", (backup)); Changed?.Invoke(); }
}
