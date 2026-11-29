using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XCL2.App.Services.Worlds;

public sealed record WorldChunkInfo(int X, int Z, int DataVersion, IReadOnlyList<string> Blocks, string Description);
public sealed record ChunkBackupFile(string RelativePath, bool Existed, string BeforeHash, string AfterHash);
public sealed record ChunkBackup(string State, IReadOnlyList<ChunkBackupFile> Files);
public sealed record ChunkPackage(int Format, string Dimension, int X, int Z, int WorldDataVersion);

/// <summary>Offline single-chunk transactions. Terrain, entity and POI records are kept together.</summary>
public static partial class WorldArchiveService
{
    private static readonly string[] ChunkKinds = { "region", "entities", "poi" };
    private const int SectorSize = 4096, ChunkLimit = 8 * 1024 * 1024;
    private static string ChunkDirectory(string world, WorldMapDimension dimension)
    {
        var known = WorldMapReader.Dimensions(world).FirstOrDefault(d => d.Id == dimension.Id
            && Path.GetFullPath(d.RegionDirectory).Equals(Path.GetFullPath(dimension.RegionDirectory), StringComparison.OrdinalIgnoreCase));
        if (known == null) throw new IOException("维度不属于当前存档。");
        return Path.GetDirectoryName(known.RegionDirectory)!;
    }
    private static void ValidateChunkCoordinates(int x, int z)
    { if (x is < -1875000 or > 1874999 || z is < -1875000 or > 1874999) throw new ArgumentOutOfRangeException(nameof(x), "区块坐标必须位于世界边界内（方块坐标除以 16 并向下取整）。"); }
    private static string RegionPath(string directory, string kind, int x, int z)
        => Path.Combine(directory, kind, $"r.{WorldMapReader.FloorDiv(x, 32)}.{WorldMapReader.FloorDiv(z, 32)}.mca");
    private static int ChunkSlot(int x, int z) => (x & 31) + (z & 31) * 32;

    private static byte[] ReadRegionHeader(FileStream stream)
    {
        if (stream.Length < 8192 || stream.Length > 512L * 1024 * 1024 || stream.Length % SectorSize != 0)
            throw new InvalidDataException("Region 文件大小无效（上限 512 MiB），拒绝修改。");
        var header = new byte[8192]; stream.ReadExactly(header);
        var ranges = new List<(int Start, int End)>();
        for (int i = 0; i < 1024; i++)
        {
            uint entry = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(i * 4, 4));
            int offset = (int)(entry >> 8), count = (int)(entry & 255);
            if (entry == 0) continue;
            if (offset < 2 || count == 0 || ((long)offset + count) * SectorSize > stream.Length)
                throw new InvalidDataException("Region 区块索引越界，拒绝修改。");
            ranges.Add((offset, offset + count));
        }
        var sorted = ranges.OrderBy(r => r.Start).ToArray();
        for (int i = 1; i < sorted.Length; i++)
            if (sorted[i].Start < sorted[i - 1].End) throw new InvalidDataException("Region 区块共用重叠扇区，拒绝修改。");
        return header;
    }
    internal static NbtDocument? ReadChunkRecord(string path, int x, int z, CancellationToken token = default)
    {
        RejectLinks(path); if (!File.Exists(path)) return null;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var header = ReadRegionHeader(stream);
        uint entry = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(ChunkSlot(x, z) * 4, 4));
        if (entry == 0) return null;
        stream.Position = (long)(entry >> 8) * SectorSize;
        var lengthBytes = new byte[4]; stream.ReadExactly(lengthBytes); int length = BinaryPrimitives.ReadInt32BigEndian(lengthBytes);
        if (length < 2 || length > (entry & 255) * SectorSize - 4) throw new InvalidDataException("区块长度无效。");
        int compression = stream.ReadByte();
        if (compression is not (1 or 2 or 3)) throw new NotSupportedException("此区块使用外置 MCC 或 LZ4 压缩，当前编辑器不支持；不会覆盖原数据。");
        var payload = new byte[length - 1]; stream.ReadExactly(payload); token.ThrowIfCancellationRequested();
        using var input = new MemoryStream(payload, false);
        using Stream decoded = compression == 1 ? new GZipStream(input, CompressionMode.Decompress) : compression == 2 ? new ZLibStream(input, CompressionMode.Decompress) : input;
        return NbtDocument.ReadUncompressed(decoded, ChunkLimit, token);
    }
    private static void ValidateTerrain(NbtDocument document, int x, int z, CancellationToken token)
    {
        // Validate every packed index, including underground blocks (surface-only validation is insufficient).
        foreach (var section in WorldMapReader.DecodeSections(document.Root, x, z, token))
            for (int y = 0; y < 16; y++)
            { token.ThrowIfCancellationRequested(); for (int p = 0; p < 256; p++) _ = section.BlockAt(p % 16, y, p / 16); }
    }
    private static void ValidateCompanions(IReadOnlyDictionary<string, NbtDocument?> documents, int x, int z, int worldVersion)
    {
        foreach (string kind in new[] { "entities", "poi" })
            if (documents[kind]?.Root.Get("DataVersion")?.Number > worldVersion)
                throw new InvalidDataException(kind + " 区块版本高于目标存档。");
        if (documents["entities"] is { } entities)
        {
            if (entities.Root.Get("Position")?.Value is not int[] { Length: 2 } coords || coords[0] != x || coords[1] != z
                || entities.Root.Get("Entities")?.Value is not NbtList list || list.Items.Count > 0 && list.ElementType != 10)
                throw new InvalidDataException("实体区块的坐标或 Entities 列表无效。");
        }
        if (documents["poi"]?.Root.Get("Sections") is { } sections)
            foreach (var section in sections.Compound.Values)
                if (section.Get("Records") is { } records)
                {
                    if (records.Value is not NbtList list || list.Items.Count > 0 && list.ElementType != 10)
                        throw new InvalidDataException("POI Records 列表无效。");
                    foreach (var record in list.Items)
                        if (record.Get("pos")?.Value is not int[] { Length: 3 } pos || WorldMapReader.FloorDiv(pos[0], 16) != x || WorldMapReader.FloorDiv(pos[2], 16) != z)
                            throw new InvalidDataException("POI 记录不属于所选区块。");
                }
    }
    public static WorldChunkInfo InspectChunk(string world, WorldMapDimension dimension, int x, int z, CancellationToken token = default)
    {
        ValidateChunkCoordinates(x, z); var directory = ChunkDirectory(world, dimension);
        var doc = ReadChunkRecord(RegionPath(directory, "region", x, z), x, z, token) ?? throw new IOException("此位置没有已生成区块。");
        ValidateTerrain(doc, x, z, token);
        var blocks = WorldMapReader.DecodeSections(doc.Root, x, z, token).SelectMany(s => s.Palette).Distinct().Order().ToArray();
        return new(x, z, (int)(doc.Root.Get("DataVersion")?.Number ?? 0), blocks, doc.Describe(18000));
    }
    public static string DeleteChunk(string world, WorldMapDimension dimension, int x, int z, CancellationToken token = default)
    {
        ValidateChunkCoordinates(x, z);
        lock (Gate)
        {
            RejectLinks(world); using var worldLock = LockWorld(world); var directory = ChunkDirectory(world, dimension);
            return CommitChunks(world, ChunkKinds.ToDictionary(kind => RegionPath(directory, kind, x, z), _ => (NbtDocument?)null), x, z, token);
        }
    }
    public static void ExportChunk(string world, WorldMapDimension dimension, int x, int z, string destination, CancellationToken token = default)
    {
        ValidateChunkCoordinates(x, z);
        lock (Gate)
        {
            RejectLinks(world); using var worldLock = LockWorld(world); var directory = ChunkDirectory(world, dimension);
            var documents = ChunkKinds.ToDictionary(k => k, k => ReadChunkRecord(RegionPath(directory, k, x, z), x, z, token));
            if (documents["region"] == null) throw new IOException("没有可导出的地形区块。");
            ValidateTerrain(documents["region"]!, x, z, token);
            ValidateCompanions(documents, x, z, Read(world).Settings.DataVersion);
            // Never allow exporting over a live world file.
            var root = Path.GetFullPath(world).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (Path.GetFullPath(destination).StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new IOException("请将区块包导出到存档目录之外。");
            RejectLinks(destination); var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var archive = ZipFile.Open(temporary, ZipArchiveMode.Create))
                {
                    using (var output = archive.CreateEntry("chunk.json").Open())
                        JsonSerializer.Serialize(output, new ChunkPackage(1, dimension.Id, x, z, Read(world).Settings.DataVersion));
                    foreach (var pair in documents.Where(p => p.Value != null))
                    { using var output = archive.CreateEntry(pair.Key + ".nbt", CompressionLevel.Optimal).Open(); pair.Value!.WriteUncompressed(output); }
                }
                token.ThrowIfCancellationRequested(); File.Move(temporary, destination, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
    public static string ImportChunk(string world, WorldMapDimension dimension, int x, int z, string source, CancellationToken token = default)
    {
        ValidateChunkCoordinates(x, z); RejectLinks(source);
        bool regionFile = Path.GetExtension(source).Equals(".mca", StringComparison.OrdinalIgnoreCase);
        if (new FileInfo(source).Length > (regionFile ? 512L : 32L) * 1024 * 1024) throw new InvalidDataException("导入文件超过大小上限（MCA 512 MiB，区块包/NBT 32 MiB）。");
        lock (Gate)
        {
            RejectLinks(world); using var worldLock = LockWorld(world); var directory = ChunkDirectory(world, dimension);
            var documents = ChunkKinds.ToDictionary(k => k, _ => (NbtDocument?)null);
            int version = Read(world).Settings.DataVersion;
            if (regionFile || Path.GetExtension(source).Equals(".nbt", StringComparison.OrdinalIgnoreCase))
            {
                var doc = regionFile ? ReadChunkRecord(source, x, z, token) ?? throw new InvalidDataException("源 MCA 在所选区块坐标没有数据。") : NbtDocument.Load(source);
                documents["region"] = doc;
                if (doc.Root.Get("DataVersion")?.Number != version) throw new InvalidDataException("原始 NBT 区块与目标存档的 DataVersion 不一致，拒绝跨版本导入。");
            }
            else
            {
                using var archive = ZipFile.OpenRead(source);
                if (archive.Entries.Count is < 2 or > 4 || archive.Entries.Select(e => e.FullName).Distinct(StringComparer.Ordinal).Count() != archive.Entries.Count
                    || archive.Entries.Any(e => e.FullName is not ("chunk.json" or "region.nbt" or "entities.nbt" or "poi.nbt") || e.Length > ChunkLimit))
                    throw new InvalidDataException("区块包条目无效。");
                var manifest = archive.GetEntry("chunk.json") ?? throw new InvalidDataException("缺少区块包清单。");
                if (manifest.Length > 4096) throw new InvalidDataException("区块包清单过大。");
                using (var input = manifest.Open())
                {
                    var info = JsonSerializer.Deserialize<ChunkPackage>(input) ?? throw new InvalidDataException("清单为空。");
                    if (info.Format != 1 || info.Dimension != dimension.Id || info.X != x || info.Z != z || info.WorldDataVersion != version)
                        throw new InvalidDataException("区块包的维度、原始区块坐标和存档 DataVersion 必须与目标一致；不进行危险的跨坐标搬移或降级。");
                }
                foreach (string kind in ChunkKinds)
                    if (archive.GetEntry(kind + ".nbt") is { } entry)
                    { using var input = entry.Open(); documents[kind] = NbtDocument.ReadUncompressed(input, ChunkLimit, token); }
            }
            var terrain = documents["region"] ?? throw new InvalidDataException("缺少地形区块数据。");
            if (terrain.Root.Get("DataVersion")?.Number > version) throw new InvalidDataException("区块版本高于目标存档。");
            ValidateTerrain(terrain, x, z, token);
            ValidateCompanions(documents, x, z, version);
            return CommitChunks(world, documents.ToDictionary(p => RegionPath(directory, p.Key, x, z), p => p.Value), x, z, token);
        }
    }
    public static string SetChunkBlock(string world, WorldMapDimension dimension, int x, int z,
        int localX, int y, int localZ, string block, CancellationToken token = default)
    {
        ValidateChunkCoordinates(x, z);
        if (localX is < 0 or > 15 || localZ is < 0 or > 15 || y is < -2048 or > 2047) throw new ArgumentOutOfRangeException(nameof(localX), "局部 X/Z 应为 0–15；Y 为绝对高度。");
        // Deliberately only offer states that need no properties or block-entity payload.
        if (!EditableBlocks.Contains(block)) throw new ArgumentException("请选择编辑器支持的简单方块；容器等方块请用完整区块导入。");
        lock (Gate)
        {
            RejectLinks(world); using var worldLock = LockWorld(world); var directory = ChunkDirectory(world, dimension);
            var path = RegionPath(directory, "region", x, z);
            var doc = ReadChunkRecord(path, x, z, token) ?? throw new IOException("不能编辑未生成区块。");
            ValidateTerrain(doc, x, z, token);
            var chunk = doc.Root.Get("Level") ?? doc.Root;
            var section = (chunk.Get("sections") ?? chunk.Get("Sections"))!.Items.FirstOrDefault(s => s.Get("Y")?.Number == WorldMapReader.FloorDiv(y, 16))
                ?? throw new NotSupportedException("此高度没有已保存的 section；请编辑已有地层，或导入含此高度的完整区块。");
            var decoded = WorldMapReader.DecodeSections(doc.Root, x, z, token).FirstOrDefault(s => s.Y == WorldMapReader.FloorDiv(y, 16))
                ?? throw new NotSupportedException("此 section 仅有照明数据，不能创建缺少生物群系的地层。");
            var states = section.Get("block_states");
            var palette = (states?.Get("palette") ?? section.Get("Palette"))!.Items.ToList();
            int id = palette.FindIndex(p => p.Get("Name")?.Text == block && p.Get("Properties") == null);
            if (id < 0) { id = palette.Count; palette.Add(new(10, new Dictionary<string, NbtTag> { ["Name"] = new(8, block) })); }
            if (palette.Count > 4096) throw new InvalidDataException("调色板已满。");
            int bits = Math.Max(4, (int)Math.Ceiling(Math.Log2(palette.Count)));
            var data = new long[decoded.Padded ? (4096 + 64 / bits - 1) / (64 / bits) : (4096 * bits + 63) / 64];
            int changed = (y & 15) * 256 + localZ * 16 + localX;
            for (int i = 0; i < 4096; i++)
            {
                int value = i == changed ? id : decoded.Data == null ? 0 : WorldMapReader.PackedIndex(decoded.Data, decoded.Bits, i, decoded.Padded);
                int word = decoded.Padded ? i / (64 / bits) : i * bits / 64;
                int shift = decoded.Padded ? i % (64 / bits) * bits : i * bits % 64;
                data[word] |= unchecked((long)((ulong)value << shift));
                if (!decoded.Padded && shift + bits > 64) data[word + 1] |= (long)((ulong)value >> (64 - shift));
            }
            var container = states?.Compound ?? section.Compound;
            container[states != null ? "palette" : "Palette"] = new(9, new NbtList(10, palette));
            container[states != null ? "data" : "BlockStates"] = new(12, data);
            chunk.Compound.Remove("Heightmaps"); chunk.Compound.Remove("HeightMap"); chunk.Compound["isLightOn"] = new(1, (sbyte)0);
            if (chunk.Get("LightPopulated") != null) chunk.Compound["LightPopulated"] = new(1, (sbyte)0);
            foreach (var s in (chunk.Get("sections") ?? chunk.Get("Sections"))!.Items)
            { s.Compound.Remove("BlockLight"); s.Compound.Remove("SkyLight"); }
            foreach (string key in new[] { "block_entities", "TileEntities", "block_ticks", "fluid_ticks", "TileTicks", "LiquidTicks" })
                if (chunk.Get(key)?.Value is NbtList list)
                    list.Items.RemoveAll(t => t.Get("x")?.Number == x * 16 + localX && t.Get("y")?.Number == y && t.Get("z")?.Number == z * 16 + localZ);
            // POI must be rebuilt after removing a workstation, bed, bell, etc.
            var poi = ReadChunkRecord(RegionPath(directory, "poi", x, z), x, z, token);
            if (poi?.Root.Get("Sections") is { } poiSections)
                foreach (var s in poiSections.Compound.Values) s.Compound["Valid"] = new(1, (sbyte)0);
            ValidateTerrain(doc, x, z, token);
            var edits = new Dictionary<string, NbtDocument?> { [path] = doc };
            if (poi != null) edits[RegionPath(directory, "poi", x, z)] = poi;
            return CommitChunks(world, edits, x, z, token);
        }
    }
    public static IReadOnlyList<string> EditableBlocks { get; } = Array.AsReadOnly(new[]
    { "minecraft:air", "minecraft:stone", "minecraft:cobblestone", "minecraft:dirt", "minecraft:bedrock", "minecraft:glass", "minecraft:obsidian", "minecraft:oak_planks", "minecraft:gold_block", "minecraft:iron_block", "minecraft:diamond_block" });

    private static string ChunkFileHash(string path)
    { if (!File.Exists(path)) return ""; using var file = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(file)); }
    private static bool ContainsChunk(string path, int x, int z)
    {
        if (!File.Exists(path)) return false;
        using var stream = File.OpenRead(path); var header = ReadRegionHeader(stream);
        return BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(ChunkSlot(x, z) * 4, 4)) != 0;
    }
    private static void StageChunk(string path, string staged, NbtDocument? document, int x, int z)
    {
        RejectLinks(path);
        byte[] header;
        if (File.Exists(path))
        { using var input = File.OpenRead(path); header = ReadRegionHeader(input); input.Position = 0; using var output = File.Create(staged); input.CopyTo(output); }
        else { header = new byte[8192]; File.WriteAllBytes(staged, header); }
        using var stream = new FileStream(staged, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        uint entry = 0;
        if (document != null)
        {
            using var raw = new MemoryStream(); document.WriteUncompressed(raw);
            if (raw.Length > ChunkLimit) throw new InvalidDataException("修改后的区块超过 8 MiB。");
            using var encoded = new MemoryStream();
            using (var zlib = new ZLibStream(encoded, CompressionLevel.Optimal, true)) { raw.Position = 0; raw.CopyTo(zlib); }
            int count = checked((int)((encoded.Length + 5 + SectorSize - 1) / SectorSize));
            if (count > 255) throw new NotSupportedException("修改后的区块需要外置 MCC，当前版本不会写入这种格式。");
            int sector = checked((int)(stream.Length / SectorSize));
            if (sector + count > 131072) throw new IOException("Region 达到 512 MiB 编辑上限。");
            stream.Position = stream.Length; Span<byte> size = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(size, checked((int)encoded.Length + 1)); stream.Write(size); stream.WriteByte(2);
            encoded.Position = 0; encoded.CopyTo(stream); stream.SetLength((long)(sector + count) * SectorSize);
            entry = ((uint)sector << 8) | (uint)count;
        }
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(ChunkSlot(x, z) * 4, 4), entry);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4096 + ChunkSlot(x, z) * 4, 4), (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        stream.Position = 0; stream.Write(header); stream.Flush(true);
    }
    private static string CommitChunks(string world, Dictionary<string, NbtDocument?> edits, int x, int z, CancellationToken token)
    {
        world = Path.GetFullPath(world);
        string backups = Path.Combine(world, "xcl2-backups", "chunks"); RejectLinks(backups); Directory.CreateDirectory(backups);
        // An interrupted multi-file commit is recoverable before another edit can overwrite its evidence.
        foreach (var directory in Directory.EnumerateDirectories(backups))
        {
            RejectLinks(directory); var pending = Path.Combine(directory, "transaction.json"); RejectLinks(pending);
            if (!File.Exists(pending)) continue;
            if (new FileInfo(pending).Length > 16384) throw new InvalidDataException("区块备份清单过大。");
            if (JsonSerializer.Deserialize<ChunkBackup>(File.ReadAllText(pending))?.State == "prepared") throw new IOException("发现未完成的区块操作，请先恢复：" + directory);
        }
        string backup = Path.Combine(backups, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(backup);
        var files = new List<ChunkBackupFile>(); var stages = new Dictionary<string, string>();
        var manifest = Path.Combine(backup, "transaction.json");
        bool committing = false;
        try
        {
            foreach (var edit in edits)
            {
                token.ThrowIfCancellationRequested(); RejectLinks(edit.Key);
                if (edit.Value == null && !ContainsChunk(edit.Key, x, z)) continue;
                string relative = Path.GetRelativePath(world, edit.Key);
                string copy = Path.Combine(backup, relative); Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                bool existed = File.Exists(edit.Key); if (existed) File.Copy(edit.Key, copy);
                Directory.CreateDirectory(Path.GetDirectoryName(edit.Key)!);
                string temporary = edit.Key + "." + Guid.NewGuid().ToString("N") + ".tmp"; stages[edit.Key] = temporary;
                StageChunk(edit.Key, temporary, edit.Value, x, z);
                _ = ReadChunkRecord(temporary, x, z, token);
                files.Add(new(relative, existed, existed ? ChunkFileHash(copy) : "", ChunkFileHash(temporary)));
            }
            if (files.Count == 0) throw new IOException("该坐标没有可删除的地形、实体或 POI 数据。");
            token.ThrowIfCancellationRequested(); WriteTransaction(manifest, new("prepared", files)); committing = true;
            // Cancellation ends before commit; finish or roll back the small set of atomic file replacements.
            foreach (var stage in stages) File.Move(stage.Value, stage.Key, true);
            WriteTransaction(manifest, new("committed", files)); return backup;
        }
        catch
        {
            if (committing)
            {
                foreach (var file in files)
                { var target = Path.Combine(world, file.RelativePath); if (file.Existed) RestoreFile(Path.Combine(backup, file.RelativePath), target); else if (File.Exists(target)) File.Delete(target); }
                WriteTransaction(manifest, new("rolledback", files));
            }
            throw;
        }
        finally { foreach (var stage in stages.Values) if (File.Exists(stage)) File.Delete(stage); }
    }
    private static void WriteTransaction(string path, ChunkBackup data)
    { var temp = path + ".tmp"; File.WriteAllText(temp, JsonSerializer.Serialize(data)); File.Move(temp, path, true); }
    private static void RestoreFile(string source, string target)
    { string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp"; try { File.Copy(source, temp); File.Move(temp, target, true); } finally { if (File.Exists(temp)) File.Delete(temp); } }
    public static void RestoreChunkBackup(string world, string backup)
    {
        lock (Gate)
        {
            world = Path.GetFullPath(world); backup = Path.GetFullPath(backup); RejectLinks(world); RejectLinks(backup);
            var backupRoot = Path.Combine(world, "xcl2-backups", "chunks") + Path.DirectorySeparatorChar;
            if (!backup.StartsWith(backupRoot, StringComparison.OrdinalIgnoreCase)) throw new IOException("请选择当前存档的区块备份目录。");
            using var worldLock = LockWorld(world);
            string manifest = Path.Combine(backup, "transaction.json"); RejectLinks(manifest);
            if (new FileInfo(manifest).Length > 16384) throw new InvalidDataException("区块备份清单过大。");
            var data = JsonSerializer.Deserialize<ChunkBackup>(File.ReadAllText(manifest)) ?? throw new InvalidDataException("备份清单无效。");
            if (data.State is not ("prepared" or "committed") || data.Files.Count is < 1 or > 3) throw new IOException("备份已恢复或不完整。");
            foreach (var file in data.Files)
            {
                string target = Path.GetFullPath(Path.Combine(world, file.RelativePath)), source = Path.GetFullPath(Path.Combine(backup, file.RelativePath));
                if (Path.IsPathRooted(file.RelativePath) || file.RelativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Contains("..")
                    || !target.StartsWith(world.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    || !ChunkKinds.Contains(Path.GetFileName(Path.GetDirectoryName(target)))
                    || !Regex.IsMatch(Path.GetFileName(target), @"^r\.-?\d+\.-?\d+\.mca$")) throw new InvalidDataException("备份路径无效。");
                RejectLinks(target); RejectLinks(source);
                if (file.Existed && ChunkFileHash(source) != file.BeforeHash) throw new InvalidDataException("备份数据校验失败。");
                string current = ChunkFileHash(target);
                if (current != file.AfterHash && current != file.BeforeHash) throw new IOException("Region 已被后续操作或游戏修改，拒绝用旧备份覆盖新数据。");
            }
            foreach (var file in data.Files)
            { string target = Path.Combine(world, file.RelativePath); if (file.Existed) RestoreFile(Path.Combine(backup, file.RelativePath), target); else if (File.Exists(target)) File.Delete(target); }
            WriteTransaction(manifest, data with { State = "restored" });
        }
    }
}
