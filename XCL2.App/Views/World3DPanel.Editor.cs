using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Microsoft.Win32;
using XCL2.App.Services.Worlds;

namespace XCL2.App.Views;

internal sealed partial class World3DPanel
{
    private readonly record struct Edit(VoxelPosition Position,string? Before,string? After);
    private readonly Dictionary<VoxelPosition,string> _draft = new();
    private readonly Stack<Edit> _undo = new(), _redo = new();
    private WorldVoxelMesh? _baseMesh;
    private VanillaTextures? _textures;
    private readonly ComboBox _tool = new() { ItemsSource = new[] { "查看", "破坏", "放置", "吸取" }, SelectedIndex=0, Width=86 };
    private readonly ComboBox _block = new() { IsEditable = true, Width=142, ItemsSource = new[] {
        "stone","dirt","grass_block","oak_planks","oak_log","glass","bricks","sand","cobblestone","gold_block",
        "diamond_block","glowstone","white_wool","snow_block","obsidian" }, SelectedIndex=0 };
    private readonly TextBlock _packLabel = new() { Text="内置材质", FontSize=12, Margin=new Thickness(4,5,0,0), TextWrapping=TextWrapping.Wrap };

    private UIElement EditBar()
    {
        var panel = new WrapPanel();
        Field(panel,"右键",_tool); Field(panel,"方块",_block);
        _block.ToolTip = "输入 Java 版方块 ID，例如 oak_planks。放置位置是所点面的外侧。";
        AddButton(panel,"撤销",()=>HistoryAsync(false));
        AddButton(panel,"重做",()=>HistoryAsync(true));
        AddButton(panel,"原版材质…",()=>ChangeTexturesAsync(true));
        AddButton(panel,"内置材质",()=>ChangeTexturesAsync(false));
        AddButton(panel,"导出改动",ExportAsync);
        panel.Children.Add(_packLabel);
        var body = new StackPanel();
        body.Children.Add(panel);
        body.Children.Add(new TextBlock { Text="左键拖动旋转，右键使用工具。编辑保留在当前世界预览中，切换世界前可导出 .mcfunction，不会直接覆盖原存档。",
            TextWrapping=TextWrapping.Wrap, FontSize=12, Margin=new Thickness(0,1,0,6) });
        return body;
    }

    private async void EditVoxel(object sender,MouseButtonEventArgs e)
    {
        e.Handled=true;
        if (_mesh == null || _baseMesh == null || _loadedDimension == null || _loading != null) return;
        try
        {
            RayMeshGeometry3DHitTestResult? found = null;
            VisualTreeHelper.HitTest(_viewport, null, hit => {
                if (hit is not RayMeshGeometry3DHitTestResult ray || !ReferenceEquals(ray.VisualHit,_terrain))
                    return HitTestResultBehavior.Continue;
                found = ray;
                return HitTestResultBehavior.Stop;
            },new PointHitTestParameters(e.GetPosition(_viewport)));
            if (found == null) { _status.Text="未命中方块，可先放大视角。"; return; }
            var points=found.MeshHit.Positions;
            var a=points[found.VertexIndex1];
            var normal=Vector3D.CrossProduct(points[found.VertexIndex2]-a,points[found.VertexIndex3]-a);
            if (normal.LengthSquared < .0001) return;
            normal.Normalize();
            bool add = _tool.SelectedIndex==2;
            var hitPoint=found.PointHit + normal * (add ? .001 : -.001);
            int x=(int)Math.Floor(hitPoint.X)+_originX,y=(int)Math.Floor(hitPoint.Y),z=(int)Math.Floor(hitPoint.Z)+_originZ;
            var v=_mesh.Volume;
            int i=x-v.Surface.MinX,j=y-v.MinY,k=z-v.Surface.MinZ;
            if (i<0 || j<0 || k<0 || i>=v.Width || j>=v.Height || k>=v.Width ||
                v.Surface.At(x,z).Kind is WorldMapCellKind.Unavailable or WorldMapCellKind.Missing)
            { _status.Text="位置超出已读区块，请扩大加载范围。"; return; }
            string current=v.Palette[v.At(i,j,k)];
            _status.Text=$"{current}   ·   X {x}   Y {y}   Z {z}";
            if (_tool.SelectedIndex==0) return;
            if (_tool.SelectedIndex==3) { _block.Text=current; _tool.SelectedIndex=2; return; }
            if (add && current!="minecraft:air") { _status.Text="这里已有方块，请选择空位。"; return; }
            string name=add ? _block.Text.Trim() : "air";
            if (!name.Contains(':')) name="minecraft:"+name;
            if (!VoxelDraft.Valid(name) || add && name=="minecraft:air") { _status.Text="请输入有效的方块 ID。"; return; }
            if (current==name) return;
            var pos=new VoxelPosition(_loadedDimension,x,y,z);
            var source=_baseMesh.Volume;
            var edit = new Edit(pos,_draft.GetValueOrDefault(pos),name==source.Palette[source.At(i,j,k)] ? null : name);
            if (await ChangeAsync(edit.Position,edit.After)) { _undo.Push(edit); _redo.Clear(); }
        }
        catch (Exception error) { _status.Text="编辑未完成，"+error.Message; }
    }
    private async Task HistoryAsync(bool redo)
    {
        var from=redo?_redo:_undo;
        if (_loading!=null || !from.TryPeek(out var edit)) return;
        if (await ChangeAsync(edit.Position,redo ? edit.After : edit.Before)) (redo?_undo:_redo).Push(from.Pop());
    }
    private async Task<bool> ChangeAsync(VoxelPosition pos,string? next)
    {
        var draft = new Dictionary<VoxelPosition,string>(_draft);
        if (next==null) draft.Remove(pos); else draft[pos]=next;
        if (draft.Count>16384) throw new InvalidOperationException("预览已有 16384 处改动，请先导出。");
        if (!await RebuildAsync(draft,_textures)) return false;
        if (next==null) _draft.Remove(pos); else _draft[pos]=next;
        _status.Text=$"{pos.X}, {pos.Y}, {pos.Z}  ·  {next ?? "已恢复"}  ·  共 {_draft.Count} 处改动";
        return true;
    }
    private async Task<bool> RebuildAsync(Dictionary<VoxelPosition,string> changes,VanillaTextures? textures)
    {
        if (_baseMesh is not { } source || _loadedDimension is not { } dimension) return false;
        int x=_originX,z=_originZ;
        Cancel(); int version=_generation;
        using var cts = new CancellationTokenSource();
        _loading=cts; _cancel.IsEnabled=true;
        try
        {
            var updated=await Task.Run(()=>{
                var mesh=VoxelDraft.Apply(source,dimension,changes,cts.Token);
                return (mesh,model:BuildModel(mesh,x,z,cts.Token,textures));
            },cts.Token);
            if (_generation!=version || cts.IsCancellationRequested) return false;
            _mesh=updated.mesh; _terrain.Content=updated.model;
            return true;
        }
        catch (OperationCanceledException) { return false; }
        finally { if (_generation==version) { _loading=null; _cancel.IsEnabled=false; } }
    }
    private async Task ChangeTexturesAsync(bool choose)
    {
        if (_loading != null) return;
        VanillaTextures? pack=null;
        if (choose)
        {
            var dialog = new OpenFileDialog { Filter="原版客户端或资源包|*.jar;*.zip", Title="选择本机 Minecraft 客户端 JAR 或资源包 ZIP" };
            if (dialog.ShowDialog(Window.GetWindow(this))!=true) return;
            int version=_generation;
            using var cts=new CancellationTokenSource();
            _loading=cts; _cancel.IsEnabled=true;
            try { pack=await Task.Run(()=>VanillaTextures.Load(dialog.FileName,cts.Token),cts.Token); }
            catch (OperationCanceledException) { return; }
            finally { if (_generation==version) { _loading=null; _cancel.IsEnabled=false; } }
            if (version!=_generation) return;
        }
        if (_baseMesh!=null && !await RebuildAsync(new(_draft),pack)) return;
        _textures=pack;
        _packLabel.Text=pack==null ? "内置材质" : $"已加载 {pack.Count} 张 PNG";
        _status.Text=pack==null ? "已切换为内置材质。" : "使用本地原版材质。动画采用首帧，缺少贴图的方块使用内置材质。";
    }
    private async Task ExportAsync()
    {
        if (_draft.Count==0) { _status.Text="尚无改动。";return; }
        var lines=VoxelDraft.Commands(_draft);
        var dialog=new SaveFileDialog { FileName="xcl2-build.mcfunction", Filter="Java 版函数|*.mcfunction", OverwritePrompt=true };
        if (dialog.ShowDialog(Window.GetWindow(this))!=true) return;
        await File.WriteAllLinesAsync(dialog.FileName,lines);
        _status.Text=$"已导出 {lines.Length} 条方块指令，未写入存档。用于 Java 版数据包，执行前请备份世界并检查坐标。";
    }
}
