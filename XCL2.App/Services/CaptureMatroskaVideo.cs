using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace XCL2.App.Services;

/// <summary>Index of an ordinary, finalized Windows AVC/HEVC recording. Only the bounded movie
/// header enters memory. Samples remain in the original MP4 and are enumerated in decode order.</summary>
internal sealed class CaptureMatroskaVideo
{
    internal readonly record struct Sample(long Offset, int Size, long DecodeMs, long PresentationMs, long DurationMs, bool Key);
    private readonly record struct Atom(string Type, ReadOnlyMemory<byte> Data);
    private readonly record struct Extent(long Start, long End);

    private readonly ReadOnlyMemory<byte> _sizes, _chunkOffsets, _chunkRuns, _times, _composition, _sync;
    private readonly Extent[] _data;
    private readonly int _sampleCount, _constantSize, _chunkWidth;
    private readonly long _timeScale, _mediaStart, _emptyEditMs;
    private readonly bool _hasSync, _hasComposition, _signedComposition;
    internal bool HasAudioTrack { get; }
    internal bool IsOutsideEdit(long timestamp) => timestamp < _emptyEditMs
        || (EditedDurationMs > 0 && timestamp >= EditedDurationMs);
    internal int Width { get; }
    internal int Height { get; }
    internal string CodecId { get; }
    internal byte[] CodecPrivate { get; }
    internal long DefaultDurationNs { get; }
    internal double EditedDurationMs { get; }

    internal static CaptureMatroskaVideo Open(FileStream file, CancellationToken ct)
    {
        const int maxMovieBytes = 128 * 1024 * 1024;
        byte[]? movie = null;
        var data = new List<Extent>();
        var header = new byte[16];
        for (int boxes = 0; file.Position < file.Length; boxes++)
        {
            ct.ThrowIfCancellationRequested();
            if (boxes >= 16384) throw Invalid("MP4 顶层元素过多");
            var start = file.Position;
            file.ReadExactly(header, 0, 8);
            ulong size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var type = Encoding.ASCII.GetString(header, 4, 4);
            if (size == 1) { file.ReadExactly(header, 8, 8); size = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8)); }
            if (size == 0) size = (ulong)(file.Length - start);
            var head = file.Position - start;
            if (size < (ulong)head || size > (ulong)(file.Length - start)) throw Invalid("MP4 元素长度无效");
            var end = start + (long)size;
            if (type == "moof") throw Invalid("不支持分片 MP4");
            if (type == "mdat") data.Add(new(file.Position, end));
            if (type == "moov")
            {
                if (movie != null || end - file.Position > maxMovieBytes) throw Invalid("MP4 索引过大或重复");
                movie = new byte[checked((int)(end - file.Position))];
                for (int written = 0; written < movie.Length;)
                {
                    ct.ThrowIfCancellationRequested();
                    int count = Math.Min(movie.Length - written, 256 * 1024);
                    file.ReadExactly(movie, written, count);
                    written += count;
                }
            }
            file.Position = end;
        }
        if (movie == null || data.Count == 0) throw Invalid("MP4 缺少索引或媒体数据");
        var movieScale = TimeScale(Find(movie, "mvhd").Data);
        Atom videoTrack = default, videoMedia = default;
        bool hasAudio = false;
        foreach (var track in Children(movie).Where(atom => atom.Type == "trak"))
        {
            ct.ThrowIfCancellationRequested();
            var media = Find(track.Data, "mdia");
            var handler = FourCC(Find(media.Data, "hdlr").Data, 8);
            if (handler == "vide" && videoTrack.Type == null) { videoTrack = track; videoMedia = media; }
            if (handler == "soun") hasAudio = true;
        }
        if (videoTrack.Type == null) throw Invalid("MP4 中没有视频轨");
        return new CaptureMatroskaVideo(videoTrack.Data, videoMedia.Data, data.ToArray(), movieScale, hasAudio);
    }

    private CaptureMatroskaVideo(ReadOnlyMemory<byte> track, ReadOnlyMemory<byte> media, Extent[] data, uint movieScale, bool hasAudio)
    {
        _data = data;
        HasAudioTrack = hasAudio;
        _timeScale = TimeScale(Find(media, "mdhd").Data);
        var table = Find(Find(media, "minf").Data, "stbl").Data;
        var description = Find(table, "stsd").Data;
        if (U32(description, 4) != 1) throw Invalid("录制视频使用了多个编码描述");
        var entry = Children(Slice(description, 8)).Single();
        var (codecId, config) = entry.Type switch
        {
            "avc1" or "avc3" => ("V_MPEG4/ISO/AVC", "avcC"),
            "hvc1" or "hev1" => ("V_MPEGH/ISO/HEVC", "hvcC"),
            _ => throw Invalid("不支持的视频编码 " + entry.Type)
        };
        CodecId = codecId;
        Width = U16(entry.Data, 24);
        Height = U16(entry.Data, 26);
        if (Width <= 0 || Height <= 0) throw Invalid("视频尺寸无效");
        var extra = Find(Slice(entry.Data, 78), config).Data;
        if (extra.Length < (config == "avcC" ? 7 : 23) || extra.Length > 1024 * 1024 || extra.Span[0] != 1)
            throw Invalid("视频编码配置无效");
        CodecPrivate = extra.ToArray();

        var sizeTable = Find(table, "stsz").Data;
        _constantSize = checked((int)U32(sizeTable, 4));
        _sampleCount = checked((int)U32(sizeTable, 8));
        if (_sampleCount is <= 0 or > 32_000_000) throw Invalid("视频样本数量无效");
        _sizes = Slice(sizeTable, 12);
        if (_constantSize == 0 && _sizes.Length != checked(_sampleCount * 4)) throw Invalid("样本大小表不完整");
        var offsets = Find(table, "co64", optional: true);
        _chunkWidth = offsets.Type == "co64" ? 8 : 4;
        _chunkOffsets = Table(_chunkWidth == 8 ? offsets.Data : Find(table, "stco").Data, _chunkWidth);
        _chunkRuns = Table(Find(table, "stsc").Data, 12);
        _times = Table(Find(table, "stts").Data, 8);
        var composition = Find(table, "ctts", optional: true);
        _hasComposition = composition.Type == "ctts";
        _composition = composition.Data;
        if (_hasComposition)
        {
            if (_composition.Length == 0 || _composition.Span[0] > 1) throw Invalid("视频合成时间表版本无效");
            _ = Table(_composition, 8);
            _signedComposition = _composition.Span[0] == 1;
        }
        var sync = Find(table, "stss", optional: true);
        _hasSync = sync.Type == "stss";
        _sync = _hasSync ? Table(sync.Data, 4) : default;
        if (_times.Length == 0 || _chunkOffsets.Length == 0 || _chunkRuns.Length == 0 || U32(_chunkRuns, 0) != 1)
            throw Invalid("视频样本索引为空");
        if (_times.Length == 8)
            DefaultDurationNs = Rescale(U32(_times, 4), 1_000_000_000, _timeScale);

        var edit = Find(track, "edts", optional: true);
        if (edit.Type == "edts")
        {
            var list = Find(edit.Data, "elst").Data;
            if (list.Length == 0 || list.Span[0] > 1) throw Invalid("视频编辑列表版本无效");
            var version1 = list.Span[0] == 1;
            var width = version1 ? 20 : 12;
            var rows = Table(list, width);
            if (rows.Length / width is < 1 or > 2) throw Invalid("不支持包含多段剪辑的视频轨");
            long empty = 0;
            for (int i = 0; i < rows.Length; i += width)
            {
                long segment = version1 ? checked((long)U64(rows, i)) : U32(rows, i);
                long start = version1 ? unchecked((long)U64(rows, i + 8)) : unchecked((int)U32(rows, i + 4));
                if (U32(rows, i + width - 4) != 0x00010000) throw Invalid("不支持变速视频轨");
                if (start == -1 && i == 0 && rows.Length == 2 * width) { empty = segment; continue; }
                if (start < 0 || i + width != rows.Length) throw Invalid("不支持该视频轨的编辑列表");
                _mediaStart = start;
                _emptyEditMs = Rescale(empty, 1000, movieScale);
                EditedDurationMs = segment == 0 ? 0 : ((double)empty + segment) * 1000 / movieScale;
            }
        }
    }

    internal IEnumerable<Sample> Samples(CancellationToken ct)
    {
        var durations = new Runs(_times);
        var offsets = new Runs(_hasComposition ? Slice(_composition, 8) : default);
        int sample = 0, sync = 0, run = 0, extent = 0;
        long dts = 0;
        int chunkCount = _chunkOffsets.Length / _chunkWidth;
        for (int chunk = 1; chunk <= chunkCount; chunk++)
        {
            ct.ThrowIfCancellationRequested();
            if (run + 12 < _chunkRuns.Length && U32(_chunkRuns, run + 12) == chunk) run += 12;
            int samplesPerChunk = checked((int)U32(_chunkRuns, run + 4));
            if (samplesPerChunk <= 0 || U32(_chunkRuns, run + 8) != 1 || samplesPerChunk > _sampleCount - sample)
                throw Invalid("视频块与样本数量不一致");
            int at = (chunk - 1) * _chunkWidth;
            long position = _chunkWidth == 8 ? checked((long)U64(_chunkOffsets, at)) : U32(_chunkOffsets, at);
            if (!Contains(_data[extent], position))
            {
                extent = Array.FindIndex(_data, d => Contains(d, position));
                if (extent < 0) throw Invalid("视频块超出媒体数据范围");
            }
            for (int j = 0; j < samplesPerChunk; j++, sample++)
            {
                ct.ThrowIfCancellationRequested();
                int size = _constantSize > 0 ? _constantSize : checked((int)U32(_sizes, sample * 4));
                if (size <= 0 || size > 256 * 1024 * 1024 || _data[extent].End - position < size)
                    throw Invalid("视频样本长度无效");
                long delta = durations.Take();
                long cts = 0;
                if (_hasComposition)
                {
                    var value = offsets.Take();
                    cts = _signedComposition ? unchecked((int)value) : (long)value;
                }
                var key = !_hasSync || (sync < _sync.Length && U32(_sync, sync) == sample + 1);
                if (_hasSync && key) sync += 4;
                var decode = checked(dts - _mediaStart);
                var presentation = checked(decode + cts);
                var stamp = checked(Rescale(presentation, 1000, _timeScale) + _emptyEditMs);
                yield return new(position, size, checked(Rescale(decode, 1000, _timeScale) + _emptyEditMs),
                    stamp, Rescale(delta, 1000, _timeScale), key);
                position += size;
                dts = checked(dts + delta);
            }
        }
        if (sample != _sampleCount || !durations.Finished || (_hasComposition && !offsets.Finished)
            || sync != _sync.Length || run + 12 != _chunkRuns.Length)
            throw Invalid("视频样本表长度不一致");
    }

    internal static InvalidDataException Invalid(string detail) => new(detail + "。");
    private static bool Contains(Extent range, long offset) => offset >= range.Start && offset < range.End;
    private static long Rescale(long value, long numerator, long denominator) =>
        checked((long)decimal.Round((decimal)value * numerator / denominator, 0, MidpointRounding.AwayFromZero));

    private sealed class Runs(ReadOnlyMemory<byte> rows)
    {
        private int _row;
        private uint _left, _value;
        internal bool Finished => _left == 0 && _row == rows.Length;
        internal uint Take()
        {
            if (_left == 0)
            {
                _left = U32(rows, _row);
                _value = U32(rows, _row + 4);
                _row += 8;
                if (_left == 0) throw Invalid("视频时间表包含空段");
            }
            _left--;
            return _value;
        }
    }

    private static uint TimeScale(ReadOnlyMemory<byte> header)
    {
        if (header.Length == 0 || header.Span[0] > 1) throw Invalid("无效的时间基准");
        var scale = U32(header, header.Span[0] == 1 ? 20 : 12);
        return scale != 0 ? scale : throw Invalid("视频时间基准为零");
    }

    private static ReadOnlyMemory<byte> Table(ReadOnlyMemory<byte> box, int width)
    {
        var count = U32(box, 4);
        var rows = Slice(box, 8);
        if (rows.Length != (long)count * width) throw Invalid("MP4 样本表大小无效");
        return rows;
    }

    private static Atom Find(ReadOnlyMemory<byte> parent, string type, bool optional = false)
    {
        foreach (var atom in Children(parent)) if (atom.Type == type) return atom;
        if (optional) return default;
        throw Invalid("MP4 缺少 " + type);
    }

    private static IEnumerable<Atom> Children(ReadOnlyMemory<byte> parent)
    {
        for (int i = 0, boxes = 0; i < parent.Length; boxes++)
        {
            if (boxes > 65536) throw Invalid("MP4 子元素过多");
            string type = FourCC(parent, i + 4);
            ulong size = U32(parent, i);
            int header = 8;
            if (size == 1) { size = U64(parent, i + 8); header = 16; }
            if (size == 0) size = (uint)(parent.Length - i);
            if (size < (uint)header || size > (uint)(parent.Length - i)) throw Invalid("MP4 子元素大小无效");
            yield return new(type, parent.Slice(i + header, (int)size - header));
            i += (int)size;
        }
    }

    private static ReadOnlyMemory<byte> Slice(ReadOnlyMemory<byte> data, int offset) =>
        (uint)offset <= (uint)data.Length ? data[offset..] : throw Invalid("MP4 记录不完整");
    private static ReadOnlySpan<byte> Field(ReadOnlyMemory<byte> data, int at, int length) =>
        at >= 0 && at <= data.Length - length ? data.Span.Slice(at, length) : throw Invalid("MP4 字段不完整");
    private static ushort U16(ReadOnlyMemory<byte> data, int at) => BinaryPrimitives.ReadUInt16BigEndian(Field(data, at, 2));
    private static uint U32(ReadOnlyMemory<byte> data, int at) => BinaryPrimitives.ReadUInt32BigEndian(Field(data, at, 4));
    private static ulong U64(ReadOnlyMemory<byte> data, int at) => BinaryPrimitives.ReadUInt64BigEndian(Field(data, at, 8));
    private static string FourCC(ReadOnlyMemory<byte> data, int at) => Encoding.ASCII.GetString(Field(data, at, 4));
}
