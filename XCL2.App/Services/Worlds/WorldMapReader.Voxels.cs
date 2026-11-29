using System.IO;

namespace XCL2.App.Services.Worlds;

public sealed record WorldVoxelVolume(WorldMapPreview Surface, int MinY, int Height, ushort[] Blocks, IReadOnlyList<string> Palette)
{
    public int Width => Surface.Width;
    public ushort At(int x, int y, int z) => x < 0 || y < 0 || z < 0 || x >= Width || z >= Width || y >= Height ? (ushort)0 : Blocks[(y * Width + z) * Width + x];
}
public readonly record struct WorldVoxelQuad(int X, int Y, int Z, int Axis, bool Positive, int Width, int Height, ushort Block);
public sealed record WorldVoxelMesh(WorldVoxelVolume Volume, IReadOnlyList<WorldVoxelQuad> Quads);

public static partial class WorldMapReader
{
    /// <summary>Actual saved blocks, including caves. Bounded tile loading makes any generated region navigable.</summary>
    public static WorldVoxelMesh ReadVoxels(string world, WorldMapDimension dimension, int x, int z, int radius,
        int minY, int maxY, CancellationToken token = default)
    {
        if (radius is < 8 or > 32 || minY < -2048 || maxY > 2047 || minY > maxY || maxY - minY >= 512)
            throw new ArgumentOutOfRangeException(nameof(radius), "3D 半径为 8–32 格，Y 范围最多 512 格（-2048–2047）。");
        int width = radius * 2 + 1, height = maxY - minY + 1;
        var blocks = new ushort[checked(width * width * height)];
        var palette = new List<string> { "minecraft:air" }; var ids = new Dictionary<string, ushort>(StringComparer.Ordinal);
        var surface = ReadCore(world, dimension, x, z, radius, token, (root, cx, cz) =>
        {
            var pending = new List<(int Index, ushort Block)>();
            foreach (var section in DecodeSections(root, cx, cz, token))
            {
                for (int ly = 0; ly < 16; ly++)
                {
                    token.ThrowIfCancellationRequested(); int by = section.Y * 16 + ly;
                    if (by < minY || by > maxY) continue;
                    for (int lz = 0; lz < 16; lz++) for (int lx = 0; lx < 16; lx++)
                    {
                        int bx = cx * 16 + lx - (x - radius), bz = cz * 16 + lz - (z - radius);
                        if (bx < 0 || bz < 0 || bx >= width || bz >= width) continue;
                        string name = section.BlockAt(lx, ly, lz);
                        if (IsAir(name) || name == "minecraft:structure_void") continue;
                        if (!ids.TryGetValue(name, out ushort id))
                        {
                            if (palette.Count >= ushort.MaxValue) throw new InvalidDataException("3D 方块种类超过上限。");
                            ids.Add(name, id = (ushort)palette.Count); palette.Add(name);
                        }
                        pending.Add((((by - minY) * width + bz) * width + bx, id));
                    }
                }
            }
            // A malformed chunk cannot leave partly rendered blocks behind.
            foreach (var item in pending) blocks[item.Index] = item.Block;
        });
        var volume = new WorldVoxelVolume(surface, minY, height, blocks, palette);
        return new(volume, BuildVoxelQuads(volume, token));
    }

    /// <summary>Greedy rectangle meshing: solid terrain is a few faces, not millions of hidden cubes.</summary>
    public static IReadOnlyList<WorldVoxelQuad> BuildVoxelQuads(WorldVoxelVolume volume, CancellationToken token = default)
    {
        var quads = new List<WorldVoxelQuad>(); int[] size = { volume.Width, volume.Height, volume.Width };
        for (int axis = 0; axis < 3; axis++)
        {
            int u = (axis + 1) % 3, v = (axis + 2) % 3;
            var mask = new ushort[size[u] * size[v]];
            var p = new int[3]; var neighbor = new int[3];
            for (int side = 0; side < 2; side++) for (int layer = 0; layer < size[axis]; layer++)
            {
                token.ThrowIfCancellationRequested(); p[axis] = layer;
                for (int j = 0; j < size[v]; j++) for (int i = 0; i < size[u]; i++)
                {
                    p[u] = i; p[v] = j; Array.Copy(p, neighbor, 3); neighbor[axis] += side == 1 ? 1 : -1;
                    ushort block = volume.At(p[0], p[1], p[2]);
                    mask[j * size[u] + i] = block != 0 && volume.At(neighbor[0], neighbor[1], neighbor[2]) == 0 ? block : (ushort)0;
                }
                for (int j = 0; j < size[v]; j++) for (int i = 0; i < size[u];)
                {
                    ushort block = mask[j * size[u] + i]; if (block == 0) { i++; continue; }
                    int w = 1; while (i + w < size[u] && mask[j * size[u] + i + w] == block) w++;
                    int h = 1;
                    while (j + h < size[v])
                    { bool same = true; for (int k = 0; k < w; k++) if (mask[(j + h) * size[u] + i + k] != block) { same = false; break; } if (!same) break; h++; }
                    p[axis] = layer + side; p[u] = i; p[v] = j;
                    quads.Add(new(p[0], p[1], p[2], axis, side == 1, w, h, block));
                    if (quads.Count > 120000) throw new IOException("3D 可见面超过 120000；请缩小半径或 Y 范围后重试。");
                    for (int b = 0; b < h; b++) Array.Clear(mask, (j + b) * size[u] + i, w);
                    i += w;
                }
            }
        }
        return quads;
    }
}
