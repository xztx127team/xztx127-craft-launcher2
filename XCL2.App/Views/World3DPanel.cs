using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using XCL2.App.Services.Worlds;

namespace XCL2.App.Views;

/// <summary>Real voxel Beta, with bounded tiles and greedy surfaces, not a height-map extrusion.</summary>
internal sealed partial class World3DPanel : UserControl
{
    private readonly ComboBox _dimension = new() { MinWidth = 120, DisplayMemberPath = nameof(WorldMapDimension.DisplayName) };
    private readonly ComboBox _regions = new() { MinWidth = 150, MaxWidth = 220 };
    private readonly ComboBox _chunks = new() { MinWidth = 150, MaxWidth = 220 };
    private readonly TextBox _x = new() { Text = "0", Width = 86 }, _z = new() { Text = "0", Width = 86 }, _radius = new() { Text = "16", Width = 45 };
    private readonly TextBox _minY = new() { Text = "-64", Width = 60 }, _maxY = new() { Text = "319", Width = 60 };
    private readonly CheckBox _player = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_b7d828323a48987d", "显示玩家"), IsChecked = true }, _spawn = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_febc96c30e92cc3e", "显示出生点"), IsChecked = true };
    private readonly TextBlock _status = new() { Text = XCL2.App.Services.Loc.T("Str_Legacy_0ce93a590c63fa7a", "Beta：加载真实存档方块，鼠标左键旋转，滚轮缩放；W/A/S/D 按 16 格移动并加载附近地形。"), TextWrapping = TextWrapping.Wrap };
    private readonly Viewport3D _viewport = new() { ClipToBounds = true, Focusable = true };
    private readonly PerspectiveCamera _camera = new() { FieldOfView = 60, NearPlaneDistance = .1, FarPlaneDistance = 8192 };
    private readonly ModelVisual3D _terrain = new(), _markers = new();
    private readonly Button _cancel = new() { Content = XCL2.App.Services.Loc.T("Str_Common_Cancel", "取消"), IsEnabled = false };
    private WorldArchive? _world;
    private WorldVoxelMesh? _mesh;
    private CancellationTokenSource? _loading;
    private int _generation;
    private Point? _drag;
    private double _yaw = .7, _pitch = .6, _distance = 70;
    private Point3D _target;
    private int _originX, _originZ;
    private string? _loadedDimension;
    public World3DPanel()
    {
        var grid = new Grid { Margin = new Thickness(12) };
        for (int i = 0; i < 3; i++) grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) }); grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var fields = new WrapPanel(); Field(fields, XCL2.App.Services.Loc.T("Str_Legacy_a32392b43c2ec7c1", "维度"), _dimension); Field(fields, XCL2.App.Services.Loc.T("Str_Legacy_77ad2eb4a98afee1", "中心 X"), _x); Field(fields, "Z", _z); Field(fields, XCL2.App.Services.Loc.T("Str_Legacy_3a1d413402c9e21b", "半径"), _radius); Field(fields, "Y", _minY); Field(fields, XCL2.App.Services.Loc.T("Str_Legacy_aabfeb8ac4882a1c", "至"), _maxY);
        AddButton(fields, XCL2.App.Services.Loc.T("Str_Legacy_a806f75b81b6322a", "加载 3D 地形"), LoadAsync); _cancel.Click += (_, _) => { Cancel(); _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_30287eac448d9edf", "已取消加载，保留上一幅完整地形。"); }; fields.Children.Add(_cancel); grid.Children.Add(fields);
        var navigation = new WrapPanel(); AddButton(navigation, XCL2.App.Services.Loc.T("Str_Legacy_b68b86fc1c6cde6e", "北 ↑"), () => MoveAsync(0, -16)); AddButton(navigation, XCL2.App.Services.Loc.T("Str_Legacy_cee8e8283c0ab4b4", "南 ↓"), () => MoveAsync(0, 16)); AddButton(navigation, XCL2.App.Services.Loc.T("Str_Legacy_b43dd3bd87c4501d", "西 ←"), () => MoveAsync(-16, 0)); AddButton(navigation, XCL2.App.Services.Loc.T("Str_Legacy_c340defbd248aec9", "东 →"), () => MoveAsync(16, 0));
        AddButton(navigation, XCL2.App.Services.Loc.T("Str_Legacy_ede03e593ec91eff", "⌖ 玩家"), () => JumpAsync(true)); AddButton(navigation, XCL2.App.Services.Loc.T("Str_Legacy_64fc59eed677e0f8", "⌖ 出生点"), () => JumpAsync(false));
        AddButton(navigation, XCL2.App.Services.Loc.T("Str_Legacy_d0e5925b90e577b6", "复位视角"), () => { _yaw = .7; _pitch = .6; _distance = 70; UpdateCamera(); return Task.CompletedTask; });
        navigation.Children.Add(_player); navigation.Children.Add(_spawn); Grid.SetRow(navigation, 1); grid.Children.Add(navigation);
        foreach (var check in new[] { _player, _spawn }) { check.Margin = new Thickness(8, 4, 8, 4); check.Checked += (_, _) => DrawMarkers(); check.Unchecked += (_, _) => DrawMarkers(); }
        var indexes = new WrapPanel(); AddButton(indexes, XCL2.App.Services.Loc.T("Str_Legacy_404397e3cec6dfec", "列出已生成区域"), LoadRegionsAsync); Field(indexes, "Region", _regions); Field(indexes, XCL2.App.Services.Loc.T("Str_Legacy_eb2bd1c084fd5584", "区块"), _chunks);
        AddButton(indexes, XCL2.App.Services.Loc.T("Str_Legacy_3e0d17c3ac717fb8", "前往所选区块"), async () => { if (_chunks.SelectedItem is ChunkLocation p) { _x.Text = (p.X * 16 + 8).ToString(CultureInfo.InvariantCulture); _z.Text = (p.Z * 16 + 8).ToString(CultureInfo.InvariantCulture); await LoadAsync(); } });
        var toolbar = new StackPanel();
        toolbar.Children.Add(new Expander { Header = "区域与区块索引", Content = indexes, Margin = new Thickness(0,2,0,5) });
        toolbar.Children.Add(EditBar());
        Grid.SetRow(toolbar, 2); grid.Children.Add(toolbar);
        _regions.SelectionChanged += async (_, _) => await ReadRegionIndexAsync();
        _dimension.SelectionChanged += (_, _) => { Cancel(); _regions.ItemsSource = null; _chunks.ItemsSource = null; _terrain.Content = null; _mesh = _baseMesh = null; _loadedDimension = null; DrawMarkers(); };
        _viewport.Camera = _camera; _viewport.Children.Add(new ModelVisual3D { Content = new AmbientLight(Colors.White) }); _viewport.Children.Add(_terrain); _viewport.Children.Add(_markers);
        var frame = new Border { Background = new LinearGradientBrush(Color.FromRgb(45,82,123), Color.FromRgb(161,200,215), 90), Child = _viewport, MinHeight = 220, ClipToBounds = true }; Grid.SetRow(frame, 3); grid.Children.Add(frame);
        RenderOptions.SetBitmapScalingMode(_viewport, BitmapScalingMode.NearestNeighbor);
        frame.MouseRightButtonDown += EditVoxel;
        Grid.SetRow(_status, 4); _status.Margin = new Thickness(0, 8, 0, 0); grid.Children.Add(_status); Content = grid;
        // Transparent overlay-free input surface: clicking the terrain focuses keyboard navigation.
        frame.MouseLeftButtonDown += (_, e) => { _viewport.Focus(); _drag = e.GetPosition(frame); frame.CaptureMouse(); e.Handled = true; };
        frame.MouseLeftButtonUp += (_, e) => { _drag = null; frame.ReleaseMouseCapture(); e.Handled = true; };
        frame.LostMouseCapture += (_, _) => _drag = null;
        frame.MouseMove += (_, e) => { if (_drag is not Point old) return; var p = e.GetPosition(frame); _yaw -= (p.X - old.X) * .01; _pitch = Math.Clamp(_pitch + (p.Y - old.Y) * .01, -1.48, 1.48); _drag = p; UpdateCamera(); };
        frame.MouseWheel += (_, e) => { _distance = Math.Clamp(_distance * (e.Delta > 0 ? .8 : 1.25), 2, 2048); UpdateCamera(); e.Handled = true; };
        _viewport.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape) { Cancel(); e.Handled = true; return; }
            if (e.Key is Key.W or Key.S or Key.A or Key.D) { e.Handled = true; await MoveAsync(e.Key == Key.A ? -16 : e.Key == Key.D ? 16 : 0, e.Key == Key.W ? -16 : e.Key == Key.S ? 16 : 0); }
            else if (e.Key is Key.R or Key.F) { e.Handled = true; _target.Y += e.Key == Key.R ? 8 : -8; UpdateCamera(); }
        };
        Unloaded += (_, _) => Cancel();
        UpdateCamera();
    }
    private sealed record RegionLocation(int X, int Z) { public override string ToString() => $"r.{X}.{Z}"; }
    private sealed record ChunkLocation(int X, int Z) { public override string ToString() => $"{X}, {Z}"; }
    private static void Field(Panel p, string title, FrameworkElement value)
    { p.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 4) }); value.Margin = new Thickness(0, 0, 8, 4); p.Children.Add(value); }
    private void AddButton(Panel p, string title, Func<Task> action)
    { var b = new Button { Content = title, Margin = new Thickness(0, 0, 8, 4) }; b.SetResourceReference(StyleProperty, "CompactActionButton"); b.Click += async (_, _) => { try { await action(); } catch (Exception ex) { _status.Text = ex.Message; } }; p.Children.Add(b); }
    public void SetWorld(WorldArchive world, IReadOnlyList<WorldMapDimension>? dimensions = null)
    {
        if (!string.Equals(_world?.Path,world.Path,StringComparison.OrdinalIgnoreCase))
        {
            _draft.Clear(); _undo.Clear(); _redo.Clear();
        }
        Cancel(); _world = world; _mesh = _baseMesh = null; _terrain.Content = null; _loadedDimension = null;
        _dimension.ItemsSource = dimensions ?? WorldMapReader.Dimensions(world.Path); _dimension.SelectedIndex = 0;
        _x.Text = (world.Settings.SpawnX ?? 0).ToString(CultureInfo.InvariantCulture); _z.Text = (world.Settings.SpawnZ ?? 0).ToString(CultureInfo.InvariantCulture);
        _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_06d7f7bd77b2e488", "3D Beta · 真实方块和洞穴，示意颜色；半径 8–32，Y 跨度最多 512。只加载已保存区块，不生成新地形。区域索引可前往世界各处。R/F 调整观察高度；降低 Y 上限可切开地层。");
        DrawMarkers();
    }
    private void Cancel() { _generation++; _loading?.Cancel(); _loading = null; _cancel.IsEnabled = false; }
    private async Task LoadAsync()
    {
        if (_world == null || _dimension.SelectedItem is not WorldMapDimension dimension) return;
        if (!int.TryParse(_x.Text, out int x) || !int.TryParse(_z.Text, out int z) || !int.TryParse(_radius.Text, out int r) || !int.TryParse(_minY.Text, out int min) || !int.TryParse(_maxY.Text, out int max))
        { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_4e29c51eadf952c1", "坐标、半径、Y 范围需要整数。"); return; }
        Cancel(); int generation = _generation; var cancellation = new CancellationTokenSource(); _loading = cancellation;
        var world = _world; _cancel.IsEnabled = true; _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_59b63883e99c40e4", "正在读取实际方块并合并可见面…");
        try
        {
            var changes = new Dictionary<VoxelPosition,string>(_draft);
            var textures = _textures;
            var result = await Task.Run(() =>
            {
                var source = WorldMapReader.ReadVoxels(world.Path, dimension, x, z, r, min, max, cancellation.Token);
                var mesh = VoxelDraft.Apply(source,dimension.Id,changes,cancellation.Token);
                return (Source: source, Mesh: mesh, Model: BuildModel(mesh, x, z, cancellation.Token, textures));
            }, cancellation.Token);
            if (generation != _generation || cancellation.IsCancellationRequested || _world != world) return;
            _baseMesh = result.Source; _mesh = result.Mesh; _terrain.Content = result.Model; _originX = x; _originZ = z; _loadedDimension = dimension.Id;
            var cell = _mesh.Volume.Surface.At(x, z); _target = new(0, Math.Clamp(cell.Kind == WorldMapCellKind.Surface ? cell.Y : (min + max) / 2, min, max), 0);
            _distance = Math.Max(20, r * 2.5); DrawMarkers(); UpdateCamera();
            var surface = _mesh.Volume.Surface;
            _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_788b9d569438ebd5", "3D Beta · {0} · X {1}–{2} / Z {3}–{4} / Y {5}–{6}\n已读 {7} 区块，未生成 {8}，无法读取 {9}；合并后 {10:N0} 个面。WASD 加载邻区，拖动旋转，滚轮缩放，R/F 升降。\n{11}", (dimension.DisplayName), (surface.MinX), (surface.MinX + surface.Width - 1), (surface.MinZ), (surface.MinZ + surface.Width - 1), (min), (max), (surface.LoadedChunks), (surface.MissingChunks), (surface.UnavailableChunks), (_mesh.Quads.Count), (string.Join("\n", surface.Warnings)));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (generation == _generation) _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_95041d5a188002c0", "3D 加载失败：{0}", (ex.Message)); }
        finally { if (generation == _generation) { _loading = null; _cancel.IsEnabled = false; } cancellation.Dispose(); }
    }
    private async Task MoveAsync(int dx, int dz)
    {
        if (!int.TryParse(_x.Text, out int x) || !int.TryParse(_z.Text, out int z)) return;
        _x.Text = Math.Clamp((long)x + dx, -30000000, 30000000).ToString(CultureInfo.InvariantCulture); _z.Text = Math.Clamp((long)z + dz, -30000000, 30000000).ToString(CultureInfo.InvariantCulture); await LoadAsync();
    }
    private async Task JumpAsync(bool player)
    {
        if (_world == null) return;
        var settings = _world.Settings;
        double? x = player ? settings.Player?.X : settings.SpawnX, y = player ? settings.Player?.Y : settings.SpawnY, z = player ? settings.Player?.Z : settings.SpawnZ;
        if (x == null || z == null || !double.IsFinite(x.Value) || !double.IsFinite(z.Value) || Math.Abs(x.Value) > 30000000 || Math.Abs(z.Value) > 30000000) { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_83b0423a99662f9a", "存档没有可用的位置。"); return; }
        string id = player ? PlayerDimension(settings.Player?.Dimension) : "minecraft:overworld";
        var dimension = (_dimension.ItemsSource as IEnumerable<WorldMapDimension>)?.FirstOrDefault(d => d.Id == id);
        if (dimension == null) { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_c4a852b33bd1fcd2", "位置所在维度没有可读取目录。"); return; }
        _dimension.SelectedItem = dimension; _x.Text = ((int)Math.Floor(x.Value)).ToString(CultureInfo.InvariantCulture); _z.Text = ((int)Math.Floor(z.Value)).ToString(CultureInfo.InvariantCulture);
        if (player) _player.IsChecked = true; else _spawn.IsChecked = true;
        if (_mesh == null || id != _loadedDimension || Math.Abs(x.Value - _originX) > _mesh.Volume.Width / 2 || Math.Abs(z.Value - _originZ) > _mesh.Volume.Width / 2) await LoadAsync();
        if (id == _loadedDimension) { _target = new(x.Value - _originX, y is double py && double.IsFinite(py) ? py : _target.Y, z.Value - _originZ); DrawMarkers(); UpdateCamera(); }
    }
    private static string PlayerDimension(string? value) => value switch { "0" or null => "minecraft:overworld", "-1" => "minecraft:the_nether", "1" => "minecraft:the_end", _ => value };
    private void UpdateCamera()
    {
        var offset = new Vector3D(Math.Cos(_pitch) * Math.Sin(_yaw) * _distance, Math.Sin(_pitch) * _distance, Math.Cos(_pitch) * Math.Cos(_yaw) * _distance);
        _camera.Position = _target + offset; _camera.LookDirection = -offset; _camera.UpDirection = new(0, 1, 0);
    }
    private void DrawMarkers()
    {
        var group = new Model3DGroup();
        if (_world != null && _loadedDimension != null)
        {
            // Textured markers: a compass disc, a light beam and a floating crystal (spawn) or Steve-style head (player).
            void Marker(double? x, double? y, double? z, bool spawn)
            {
                if (x is not double px || y is not double py || z is not double pz || !double.IsFinite(px) || !double.IsFinite(py) || !double.IsFinite(pz)) return;
                group.Children.Add(World3DTextures.CreateMarker(new Point3D(px - _originX, py, pz - _originZ), spawn));
            }
            if (_spawn.IsChecked == true && _loadedDimension == "minecraft:overworld") Marker(_world.Settings.SpawnX + .5, _world.Settings.SpawnY, _world.Settings.SpawnZ + .5, true);
            var p = _world.Settings.Player;
            if (_player.IsChecked == true && _loadedDimension == PlayerDimension(p?.Dimension)) Marker(p?.X, p?.Y, p?.Z, false);
        }
        group.Freeze(); _markers.Content = group;
    }
    private static Model3DGroup BuildModel(WorldVoxelMesh result, int originX, int originZ, CancellationToken token, VanillaTextures? textures)
    {
        var group = new Model3DGroup(); var volume = result.Volume;
        foreach (var batch in result.Quads.GroupBy(q => (q.Block, q.Axis, q.Positive)))
        {
            token.ThrowIfCancellationRequested(); var mesh = new MeshGeometry3D(); int axis = batch.Key.Axis;
            foreach (var q in batch)
            {
                if ((mesh.Positions.Count & 4095) == 0) token.ThrowIfCancellationRequested();
                double[] p = { volume.Surface.MinX + q.X - originX, volume.MinY + q.Y, volume.Surface.MinZ + q.Z - originZ };
                // Block-local coordinates drive the texture tiling, so neighbouring merged faces stay aligned.
                double[] t = { q.X, q.Y, q.Z };
                int u = (axis + 1) % 3, v = (axis + 2) % 3, start = mesh.Positions.Count;
                AddVertex(mesh, p, t, axis); p[u] += q.Width; t[u] += q.Width;
                AddVertex(mesh, p, t, axis); p[v] += q.Height; t[v] += q.Height;
                AddVertex(mesh, p, t, axis); p[u] -= q.Width; t[u] -= q.Width;
                AddVertex(mesh, p, t, axis);
                foreach (int index in q.Positive ? new[] { 0, 1, 2, 0, 2, 3 } : new[] { 0, 2, 1, 0, 3, 2 }) mesh.TriangleIndices.Add(start + index);
            }
            // Pixel-art block texture (shading baked in) instead of one flat colour per block type.
            string block = volume.Palette[batch.Key.Block];
            group.Children.Add(new GeometryModel3D(mesh, textures?.Face(block,axis,batch.Key.Positive)
                ?? World3DTextures.BlockMaterial(block, axis, batch.Key.Positive)));
        }
        group.Freeze(); return group;
    }
    private static void AddVertex(MeshGeometry3D mesh, double[] p, double[] t, int axis)
    {
        mesh.Positions.Add(new Point3D(p[0], p[1], p[2]));
        // Top faces tile over X/Z; side faces tile horizontally with world Y running down the texture.
        mesh.TextureCoordinates.Add(axis == 1 ? new Point(t[0], t[2]) : axis == 0 ? new Point(t[2], -t[1]) : new Point(t[0], -t[1]));
    }
    private async Task LoadRegionsAsync()
    {
        if (_world == null || _dimension.SelectedItem is not WorldMapDimension dimension) return;
        var world = _world;
        var regions = await Task.Run(() =>
        {
            WorldArchiveService.RejectLinks(dimension.RegionDirectory);
            if (!Directory.Exists(dimension.RegionDirectory)) return Array.Empty<RegionLocation>();
            return Directory.EnumerateFiles(dimension.RegionDirectory, "r.*.*.mca").Select(path => Regex.Match(Path.GetFileName(path), @"^r\.(-?\d+)\.(-?\d+)\.mca$"))
                .Where(m => m.Success).Select(m => new RegionLocation(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value))).Take(10000).OrderBy(p => p.X).ThenBy(p => p.Z).ToArray();
        });
        if (_world != world || !ReferenceEquals(_dimension.SelectedItem, dimension)) return;
        _regions.ItemsSource = regions; if (regions.Length > 0) _regions.SelectedIndex = 0;
        _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_7806a4873b2ee7d5", "已列出 {0} 个 Region（最多 10000 个；更远处可直接输入坐标）。选择区域及其中的已生成区块后跳转。", (regions.Length));
    }
    private async Task ReadRegionIndexAsync()
    {
        if (_regions.SelectedItem is not RegionLocation region || _dimension.SelectedItem is not WorldMapDimension dimension) return;
        try
        {
            var chunks = await Task.Run(() =>
            {
                string path = Path.Combine(dimension.RegionDirectory, $"r.{region.X}.{region.Z}.mca"); WorldArchiveService.RejectLinks(path);
                using var file = File.OpenRead(path); var header = new byte[4096]; file.ReadExactly(header); var list = new List<ChunkLocation>();
                for (int i = 0; i < 1024; i++) if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(i * 4, 4)) != 0) list.Add(new(checked(region.X * 32 + i % 32), checked(region.Z * 32 + i / 32)));
                return list;
            });
            if (!ReferenceEquals(_dimension.SelectedItem, dimension) || !ReferenceEquals(_regions.SelectedItem, region)) return;
            _chunks.ItemsSource = chunks; if (chunks.Count > 0) _chunks.SelectedIndex = 0;
        }
        catch (Exception ex) { _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_ad2a6b8a7f0796c8", "区域索引读取失败：{0}", (ex.Message)); }
    }
}
