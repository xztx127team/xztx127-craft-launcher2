using System.IO;
using System.Text.RegularExpressions;

namespace XCL2.App.Services.Worlds;

internal readonly record struct VoxelPosition(string Dimension,int X,int Y,int Z);

/// <summary>Edits are keyed by absolute voxel coordinates. The Anvil source stays read-only.</summary>
internal static class VoxelDraft
{
    internal static bool Valid(string id) => id.Length <= 128 && Regex.IsMatch(id, @"\A[a-z0-9_.-]+:[a-z0-9_./-]+\z")
        && !id.Contains("..",StringComparison.Ordinal);

    internal static WorldVoxelMesh Apply(WorldVoxelMesh source, string dimension,
        IReadOnlyDictionary<VoxelPosition,string> changes, CancellationToken token)
    {
        if (changes.Count == 0) return source;
        var v = source.Volume;
        ushort[]? blocks = null;
        var palette = v.Palette.ToList();
        foreach (var (pos,id) in changes)
        {
            token.ThrowIfCancellationRequested();
            if (pos.Dimension != dimension) continue;
            int x = pos.X-v.Surface.MinX, y = pos.Y-v.MinY, z = pos.Z-v.Surface.MinZ;
            if (x < 0 || x >= v.Width || z < 0 || z >= v.Width || y < 0 || y >= v.Height) continue;
            if (!Valid(id)) throw new InvalidDataException("方块 ID 不合法。");
            int slot = palette.IndexOf(id);
            if (slot < 0) { slot = palette.Count; palette.Add(id); }
            if (slot >= ushort.MaxValue) throw new InvalidDataException("方块种类过多。");
            blocks ??= (ushort[])v.Blocks.Clone();
            blocks[(y * v.Width + z) * v.Width + x] = (ushort)slot;
        }
        if (blocks == null) return source;
        var volume = v with { Blocks = blocks, Palette = palette };
        return new(volume,WorldMapReader.BuildVoxelQuads(volume, token));
    }

    internal static string[] Commands(IReadOnlyDictionary<VoxelPosition,string> edits)
    {
        return edits.Select(pair => {
            var p = pair.Key;
            if (!Valid(p.Dimension) || !Valid(pair.Value)) throw new InvalidDataException("维度或方块 ID 无法导出。");
            return FormattableString.Invariant($"execute in {p.Dimension} run setblock {p.X} {p.Y} {p.Z} {pair.Value} replace");
        }).ToArray();
    }
}
