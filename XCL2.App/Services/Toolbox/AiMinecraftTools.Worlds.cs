using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using XCL2.App.Services.Worlds;

namespace XCL2.App.Services;

internal static partial class AiMinecraftTools
{
    private static void RegisterWorlds(AiToolRegistry r)
    {
        r.Add("mc_world_profile","minecraft","从 Java 版 level.dat 读取存档名、游戏模式、难度、数据版本与最后游玩时间。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithWorld(c,a,ct,d => new {
                world = TagFields(d,"LevelName","DataVersion","GameType","Difficulty","hardcore","allowCommands","LastPlayed"),
                version = TagFields(d.Get("Version"),"Name","Id","Series","Snapshot") }));
        r.Add("mc_world_spawn","minecraft","从 Java 版 level.dat 查询保存的出生点坐标、朝向和维度。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithWorld(c,a,ct,d => new {
                legacy = TagFields(d,"SpawnX","SpawnY","SpawnZ","SpawnAngle"),
                spawn = TagFields(d.Get("spawn"),"pos","dimension","yaw","pitch") }));
        r.Add("mc_world_rules","minecraft","按规则名检索 Java 版 level.dat 中保存的游戏规则及设置值。","path:string query?:string offset?:int",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithWorld(c,a,ct,d => {
                var rules = d.Get("GameRules") ?? d.Get("game_rules") ?? throw new InvalidDataException("存档没有记录游戏规则。");
                return Page(rules.Compound.Where(p => Matches(p.Key,Query(a))).Select(p => new { name = Short(p.Key), value = TagValue(p.Value) }),a);
            }));
        r.Add("mc_world_packs","minecraft","从 Java 版 level.dat 读取启用和停用的数据包以及功能标志。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithWorld(c,a,ct,d => new {
                enabled = TagList(d.Get("DataPacks")?.Get("Enabled")), disabled = TagList(d.Get("DataPacks")?.Get("Disabled")),
                features = TagList(d.Get("enabled_features")) }));
        r.Add("mc_world_dimensions","minecraft","从 level.dat 的 WorldGenSettings 查询维度 ID、维度类型与生成器。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithWorld(c,a,ct,d => {
                var dims = d.Get("WorldGenSettings")?.Get("dimensions") ?? throw new InvalidDataException("该存档没有声明 WorldGenSettings.dimensions。");
                return dims.Compound.Take(80).Select(p => new { dimension = Short(p.Key), type = TagValue(p.Value.Get("type")), generator = TagValue(p.Value.Get("generator")?.Get("type")), biomeSource = TagValue(p.Value.Get("generator")?.Get("biome_source")?.Get("type")) }).ToArray();
            }));
        r.Add("mc_world_clock","minecraft","换算 Java 存档内的天数、当日刻数与游戏时钟，并查看天气计时。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => WithWorld(c,a,ct,WorldClock));
        r.Add("mc_region_summary","minecraft","检查 .mca 区域索引的区块数量、时间戳、重叠与越界扇区。","path:string",AiToolScope.WorkspaceRead,
            (c,a,ct) => AiToolResult.Json(RegionSummary(c.ReadPath(Arg(a,"path")),ct)));
        r.Add("mc_region_locate","minecraft","将方块 X/Z 坐标换算为区块、区域文件、区域内槽位及区块内坐标，支持负坐标。","x:int z:int",AiToolScope.Pure,
            (c,a,ct) => AiToolResult.Json(RegionLocation(a.GetProperty("x").GetInt32(),a.GetProperty("z").GetInt32())));
        r.Add("mc_region_chunk","minecraft","按世界区块坐标读取所选 .mca 的区块 NBT，查询生成状态、数据版本、区段及方块实体数。","path:string x:int z:int",AiToolScope.WorkspaceRead,
            (c,a,ct) => AiToolResult.Json(RegionChunk(c.ReadPath(Arg(a,"path")),a.GetProperty("x").GetInt32(),a.GetProperty("z").GetInt32(),ct)));
    }

    private static object? TagValue(NbtTag? tag) => tag?.Value switch {
        string s => Short(s), sbyte or short or int or long => tag.Number,
        float f when float.IsFinite(f) => f, double d when double.IsFinite(d) => d,
        int[] pos when pos.Length <= 8 => pos, _ => null
    };
    private static Dictionary<string,object?> TagFields(NbtTag? parent,params string[] keys) => keys
        .Where(k => parent?.Get(k) != null).ToDictionary(k => k,k => TagValue(parent!.Get(k)));
    private static string[] TagList(NbtTag? list) => list?.Items.Take(100).Select(t => Short(t.Text)).ToArray() ?? Array.Empty<string>();

    private static AiToolResult WithWorld(AiToolContext c,JsonElement a,CancellationToken ct,Func<NbtTag,object> fn)
    {
        using var file = File.OpenRead(c.ReadPath(Arg(a,"path")));
        if (file.Length > 8*1024*1024) throw new InvalidDataException("level.dat 超过 8 MiB。");
        int first = file.ReadByte(), second = file.ReadByte();
        file.Position = 0;
        bool zlib = second >= 0 && (first & 15) == 8 && (first >> 4) <= 7 && ((first << 8) + second) % 31 == 0;
        using Stream decoded = first == 0x1f && second == 0x8b ? new GZipStream(file,CompressionMode.Decompress) :
            zlib ? new ZLibStream(file,CompressionMode.Decompress) : file;
        var root = NbtDocument.ReadUncompressed(decoded,8*1024*1024,ct).Root;
        var data = root.Get("Data") ?? throw new InvalidDataException("Java 版 level.dat 缺少 Data。");
        return AiToolResult.Json(fn(data));
    }

    private static object WorldClock(NbtTag data)
    {
        long? time = data.Get("DayTime")?.Number;
        long? tick = (time % 24000 + 24000) % 24000;
        long? minute = (tick * 60 / 1000 + 360) % 1440;
        return new {
            totalTicks = TagValue(data.Get("Time")), dayTime = time, dayIndex = time.HasValue ? (long?)Math.Floor((decimal)time.Value / 24000) : null,
            tickOfDay = tick, clock = minute.HasValue ? $"{minute.Value / 60:00}:{minute.Value % 60:00}" : null,
            weather = TagFields(data,"raining","thundering","rainTime","thunderTime","clearWeatherTime") };
    }

    private static string RegionName(int chunkX,int chunkZ) =>
        $"r.{WorldMapReader.FloorDiv(chunkX,32)}.{WorldMapReader.FloorDiv(chunkZ,32)}.mca";

    private static object RegionLocation(int x,int z)
    {
        int chunkX = WorldMapReader.FloorDiv(x,16), chunkZ = WorldMapReader.FloorDiv(z,16);
        return new { chunkX, chunkZ, regionFile = RegionName(chunkX,chunkZ), regionChunkX = chunkX & 31, regionChunkZ = chunkZ & 31,
            slot = (chunkX & 31) + (chunkZ & 31)*32, localBlockX = x & 15, localBlockZ = z & 15 };
    }

    private static object RegionChunk(string path,int x,int z,CancellationToken ct)
    {
        if (!Path.GetFileName(path).Equals(RegionName(x,z), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("所给区域文件与世界区块坐标不匹配。");
        if (!File.Exists(path)) throw new FileNotFoundException("找不到所选区域文件。");
        var doc = WorldArchiveService.ReadChunkRecord(path,x,z,ct);
        if (doc == null) return new { present = false, x, z };
        var chunk = doc.Root.Get("Level") ?? doc.Root;
        return new { present = true, x, z, dataVersion = TagValue(doc.Root.Get("DataVersion")),
            saved = TagFields(chunk,"xPos","yPos","zPos","Status","LastUpdate","InhabitedTime"),
            sections = (chunk.Get("sections") ?? chunk.Get("Sections"))?.Items.Count,
            blockEntities = (chunk.Get("block_entities") ?? chunk.Get("TileEntities"))?.Items.Count };
    }

    private static object RegionSummary(string path,CancellationToken ct)
    {
        using var file = File.OpenRead(path);
        if (file.Length < 8192) throw new InvalidDataException("文件不足两个区域头扇区。");
        var header = new byte[8192];
        file.ReadExactly(header);
        var ranges = new List<(int start,int end,int slot)>();
        var invalid = new List<int>();
        var overlap = new List<int>();
        var stamps = new List<uint>();
        int populated = 0;
        for (int i = 0; i < 1024; i++)
        {
            ct.ThrowIfCancellationRequested();
            uint entry = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(i*4));
            if (entry == 0) continue;
            populated++;
            int start = (int)(entry >> 8), count = (int)(entry & 255);
            uint stamp = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4096+i*4));
            if (stamp != 0) stamps.Add(stamp);
            if (start < 2 || count == 0 || ((long)start + count)*4096 > file.Length) invalid.Add(i);
            else ranges.Add((start,start+count,i));
        }
        int highWater = 2;
        foreach (var range in ranges.OrderBy(p => p.start))
        {
            if (range.start < highWater) overlap.Add(range.slot);
            highWater = Math.Max(highWater,range.end);
        }
        return new { populated, empty = 1024-populated, sectorAligned = file.Length % 4096 == 0,
            invalidCount = invalid.Count, invalidSlots = invalid.Take(60),
            overlappingEntries = overlap.Count, overlappingSlots = overlap.Take(60),
            oldestUtc = stamps.Count == 0 ? (DateTimeOffset?)null : DateTimeOffset.FromUnixTimeSeconds(stamps.Min()),
            newestUtc = stamps.Count == 0 ? (DateTimeOffset?)null : DateTimeOffset.FromUnixTimeSeconds(stamps.Max()) };
    }
}
