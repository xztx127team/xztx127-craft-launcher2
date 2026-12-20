using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace XCL2.App.Views;

/// <summary>Index a local Java client or resource pack. No extraction and no game assets shipped with the launcher.</summary>
internal sealed class VanillaTextures
{
    private readonly Dictionary<string,BitmapSource> tiles = new(StringComparer.Ordinal);
    // Only frozen WPF materials cross the mesh worker boundary. Bound the cache for large packs.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string,int,bool),Material> faces = new();
    internal int Count => tiles.Count;
    internal static VanillaTextures Load(string filename,CancellationToken token)
    {
        var pack = new VanillaTextures();
        using var zip = ZipFile.OpenRead(filename);
        if (zip.Entries.Count > 150000) throw new InvalidDataException("材质包条目过多。");
        long bytes = 0;
        foreach (var e in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!e.FullName.StartsWith("assets/minecraft/textures/block/",StringComparison.Ordinal) &&
                !e.FullName.StartsWith("assets/minecraft/textures/blocks/",StringComparison.Ordinal)) continue;
            if (!e.Name.EndsWith(".png",StringComparison.OrdinalIgnoreCase) || e.Length is < 32 or > 4194304) continue;
            if (pack.tiles.Count >= 4096 || bytes + e.Length > 96*1024*1024) throw new InvalidDataException("材质包超出 96 MiB 读取预算。");
            var name = Path.GetFileNameWithoutExtension(e.Name);
            if (pack.tiles.ContainsKey(name)) continue;
            using var input = e.Open();
            var data = new byte[checked((int)e.Length)]; input.ReadExactly(data); bytes += data.Length;
            if (BinaryPrimitives.ReadUInt64BigEndian(data)!=0x89504E470D0A1A0AUL) continue;
            var w=BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16));
            var h=BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20));
            if (w is < 1 or > 512 || h < w || h > 4096 || h % w != 0) continue;
            if (bytes + w*h*4L > 128*1024*1024) throw new InvalidDataException("解码材质超出内存上限。");
            using var stream = new MemoryStream(data);
            var decoder = new PngBitmapDecoder(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);
            BitmapSource image = decoder.Frames[0];
            if (image.PixelWidth != w || image.PixelHeight != h) continue;
            if (h > w) image = new CroppedBitmap(image,new Int32Rect(0,0,w,w));
            if (w>128) image = new TransformedBitmap(image,new ScaleTransform(128d/w,128d/w));
            var tile = new WriteableBitmap(image);
            tile.Freeze();
            pack.tiles.Add(name,tile);
            bytes += tile.PixelWidth*tile.PixelHeight*4L;
        }
        if (pack.Count == 0) throw new InvalidDataException("没有找到原版方块 PNG。请选择包含 assets/minecraft/textures/block 的客户端 JAR 或资源包 ZIP。");
        return pack;
    }

    internal Material? Face(string block,int axis,bool positive)
    {
        if (!block.StartsWith("minecraft:",StringComparison.Ordinal)) return null;
        var key = (block,axis,axis == 1 && positive);
        if (faces.TryGetValue(key, out var cached)) return cached;
        var n = block[10..];
        var side = axis != 1 ? "side" : positive ? "top" : "bottom";
        var name = n switch {
            "grass_block" => side=="bottom" ? "dirt" : "grass_block_"+side,
            "water" or "lava" => n+"_still",
            "snow_block" => "snow",
            "farmland" when axis!=1 || !positive => "dirt",
            _ when n.EndsWith("_log") && axis==1 => n+"_top",
            _ when tiles.ContainsKey(n+"_"+side) => n+"_"+side,
            _ => n
        };
        if (!tiles.TryGetValue(name,out var bmp) && !tiles.TryGetValue(n,out bmp)) return null;
        var pixels = new FormatConvertedBitmap(bmp,PixelFormats.Bgra32,null,0);
        var buffer = new byte[pixels.PixelWidth*pixels.PixelHeight*4];
        pixels.CopyPixels(buffer,pixels.PixelWidth*4,0);
        double shade = axis==1 ? positive ? 1 : .52 : axis==0 ? .83 : .68;
        bool plant = name=="grass_block_top" || name.EndsWith("_leaves");
        for (int i=0;i<buffer.Length;i+=4)
        {
            buffer[i] = (byte)(buffer[i]*shade*(plant ? 0.39:1));
            buffer[i+1] = (byte)(buffer[i+1]*shade*(plant ? 0.85:n=="water" ? 0.55:1));
            buffer[i+2] = (byte)(buffer[i+2]*shade*(plant ? 0.56:n=="water" ? 0.24:1));
            if (n=="water") buffer[i+3]=213;
        }
        var image=BitmapSource.Create(pixels.PixelWidth,pixels.PixelHeight,96,96,PixelFormats.Bgra32,null,buffer,pixels.PixelWidth*4);
        var brush = new ImageBrush(image) { TileMode=TileMode.Tile, Stretch=Stretch.Fill, Viewport=new Rect(0,0,1,1) };
        RenderOptions.SetBitmapScalingMode(brush,BitmapScalingMode.NearestNeighbor);
        var material=new DiffuseMaterial(brush); material.Freeze();
        return faces.Count < 512 ? faces.GetOrAdd(key,material) : material;
    }
}
