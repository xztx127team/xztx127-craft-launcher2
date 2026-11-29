using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace XCL2.App.Services;

/// <summary>Streams the original length-prefixed H.264/HEVC samples and an optional archive
/// audio track into a seekable Matroska file. No process, video decoder, or video encoder is involved.</summary>
internal static class CaptureMatroskaExport
{
    // Matroska element IDs (RFC 9559). The SeekHead uses the same IDs as the top-level elements.
    private const uint InfoId = 0x1549A966, TracksId = 0x1654AE6B, CuesId = 0x1C53BB6B;
    private const uint SimpleBlockId = 0xA3;

    private readonly record struct Cue(long Time, long ClusterPosition, long RelativePosition);

    internal static void Write(string sourceMp4, string destinationMkv, string audioCodec,
        CancellationToken cancellation, int audioKbps, Stream sourcePcm, int channels)
    {
        var source = Path.GetFullPath(sourceMp4);
        var target = Path.GetFullPath(destinationMkv);
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("录像输入和导出文件必须使用不同路径。");
        if (File.Exists(target)) throw new IOException("目标录像文件已经存在。");
        cancellation.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(sourcePcm);
        if (!sourcePcm.CanSeek || !sourcePcm.CanRead) throw new ArgumentException("原始录音流必须可读取并可定位。");
        long pcmBytes = sourcePcm.Length;
        if (pcmBytes > 0 && (channels is < 1 or > 2 || pcmBytes % (channels * 2) != 0))
            throw new InvalidDataException("原始录音长度或声道数无效。");
        var parent = Path.GetDirectoryName(target) ?? throw new ArgumentException("导出路径无效。");
        var temporary = Path.Combine(parent, ".xcl-recording-" + Guid.NewGuid().ToString("N") + ".partial");
        bool created = false;
        try
        {
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024))
            {
                var video = CaptureMatroskaVideo.Open(input, cancellation);
                if (video.HasAudioTrack && pcmBytes == 0)
                    throw CaptureMatroskaVideo.Invalid("无法读取本次录制的原始音轨");
                sourcePcm.Position = 0;
                using var audio = pcmBytes == 0 ? null : CaptureArchiveAudio.Open(
                    sourcePcm, channels, audioCodec.ToLowerInvariant(), audioKbps, cancellation)
                        ?? throw CaptureMatroskaVideo.Invalid("原始音轨为空");
                using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024);
                created = true;
                WriteMovie(input, new Ebml(output), video, audio, cancellation);
                output.Flush(flushToDisk: true);
            }
            cancellation.ThrowIfCancellationRequested();
            File.Move(temporary, target);
            created = false;
        }
        finally
        {
            if (created)
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { LauncherLogService.AppendLine("[录屏导出] " + ex.Message); }
            }
        }
    }

    private static void WriteMovie(FileStream input, Ebml ebml, CaptureMatroskaVideo video,
        CaptureArchiveAudio? audio, CancellationToken ct)
    {
        var header = ebml.Start(0x1A45DFA3);
        ebml.UInt(0x4286, 1); // EBMLVersion
        ebml.UInt(0x42F7, 1); // EBMLReadVersion
        ebml.UInt(0x42F2, 4); // EBMLMaxIDLength
        ebml.UInt(0x42F3, 8); // EBMLMaxSizeLength
        ebml.Text(0x4282, "matroska");
        ebml.UInt(0x4287, 4); // DocTypeVersion
        ebml.UInt(0x4285, 2); // DocTypeReadVersion
        ebml.End(header);

        var segment = ebml.Start(0x18538067);
        var seekHead = ebml.Start(0x114D9B74);
        var infoPointer = ebml.SeekEntry(InfoId);
        var tracksPointer = ebml.SeekEntry(TracksId);
        var cuesPointer = ebml.SeekEntry(CuesId);
        ebml.End(seekHead);
        ebml.PatchUInt64(infoPointer, ebml.Position - segment);
        var info = ebml.Start(InfoId);
        ebml.UInt(0x2AD7B1, 1_000_000); // one Matroska timestamp tick = one millisecond
        ebml.Text(0x4D80, "XCL2"); // MuxingApp
        ebml.Text(0x5741, "XCL2"); // WritingApp
        var durationPointer = ebml.Fixed64(0x4489, 0);
        ebml.End(info);
        ebml.PatchUInt64(tracksPointer, ebml.Position - segment);
        WriteTracks(ebml, video, audio);

        var cues = new List<Cue>();
        long cluster = -1, clusterPosition = 0, clusterTime = 0;
        long videoEnd = 0, audioTime = 0, previousAudioTime = -1, cueSpacingMs = 1000;
        byte[] frame = Array.Empty<byte>();
        var buffer = new byte[128 * 1024];
        using var samples = video.Samples(ct).GetEnumerator();
        bool hasVideo = samples.MoveNext();
        bool hasAudio = NextAudio();
        if (!hasVideo) throw CaptureMatroskaVideo.Invalid("视频轨为空");
        while (hasVideo || hasAudio)
        {
            ct.ThrowIfCancellationRequested();
            // Keep video in coded/decode order and interleave audio against its decode
            // time. The Block timestamp itself is the presentation time from ctts.
            if (hasVideo && (!hasAudio || samples.Current.DecodeMs <= audioTime))
            {
                var sample = samples.Current;
                EnsureCluster(sample.DecodeMs, sample.PresentationMs, sample.Key);
                if (sample.Key && (cues.Count == 0 || sample.PresentationMs - cues[^1].Time >= cueSpacingMs))
                {
                    // Bound the seek index even for very long recordings. Keyframes themselves are retained.
                    if (cues.Count == 131072)
                    {
                        for (int i = 1; i < cues.Count / 2; i++) cues[i] = cues[i * 2];
                        cues.RemoveRange(cues.Count / 2, cues.Count / 2);
                        cueSpacingMs *= 2;
                    }
                    cues.Add(new(Math.Max(0, sample.PresentationMs), clusterPosition, ebml.Position - cluster));
                }
                var flags = (byte)(sample.Key ? 0x80 : 0);
                // Keep preroll and trailing references for the decoder without displaying edited-out frames.
                if (video.IsOutsideEdit(sample.PresentationMs)) flags |= 0x08;
                ebml.BlockHeader(SimpleBlockId, sample.Size, 1, checked((short)(sample.PresentationMs - clusterTime)), flags);
                if (input.Position != sample.Offset) input.Position = sample.Offset;
                int remaining = sample.Size;
                while (remaining > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    int take = Math.Min(buffer.Length, remaining);
                    input.ReadExactly(buffer, 0, take);
                    ebml.Bytes(buffer.AsSpan(0, take));
                    remaining -= take;
                }
                videoEnd = Math.Max(videoEnd, checked(sample.PresentationMs + sample.DurationMs));
                hasVideo = samples.MoveNext();
            }
            else
            {
                EnsureCluster(audioTime, audioTime, false);
                short blockTime = checked((short)(audioTime - clusterTime));
                long audioPadding = audio!.DiscardPaddingNanoseconds;
                if (audioPadding < 0) throw CaptureMatroskaVideo.Invalid("音频结尾填充无效");
                if (audioPadding > 0)
                {
                    var group = ebml.Start(0xA0);
                    ebml.BlockHeader(0xA1, frame.Length, 2, blockTime, 0);
                    ebml.Bytes(frame);
                    ebml.Fixed64(0x75A2, audioPadding);
                    ebml.End(group);
                }
                else
                {
                    ebml.BlockHeader(SimpleBlockId, frame.Length, 2, blockTime, 0x80);
                    ebml.Bytes(frame);
                }
                previousAudioTime = audioTime;
                hasAudio = NextAudio();
            }
        }
        if (cluster >= 0) ebml.End(cluster);
        if (audio != null && previousAudioTime < 0) throw CaptureMatroskaVideo.Invalid("未读到原始音频样本");
        if (cues.Count == 0) throw CaptureMatroskaVideo.Invalid("视频缺少可定位的关键帧");
        ebml.PatchUInt64(cuesPointer, ebml.Position - segment);
        var cueTable = ebml.Start(CuesId);
        foreach (var cue in cues)
        {
            ct.ThrowIfCancellationRequested();
            var point = ebml.Start(0xBB);
            ebml.UInt(0xB3, cue.Time);
            var reference = ebml.Start(0xB7);
            ebml.UInt(0xF7, 1);
            ebml.UInt(0xF1, cue.ClusterPosition);
            ebml.UInt(0xF0, cue.RelativePosition);
            ebml.End(reference);
            ebml.End(point);
        }
        ebml.End(cueTable);
        var duration = Math.Max(video.EditedDurationMs > 0 ? video.EditedDurationMs : videoEnd,
            audio?.DurationMilliseconds ?? 0);
        ebml.PatchUInt64(durationPointer, BitConverter.DoubleToInt64Bits(duration));
        ebml.End(segment);

        bool NextAudio()
        {
            if (audio == null || !audio.TryRead(out frame, out audioTime, ct)) return false;
            if (frame.Length == 0 || frame.Length > 64 * 1024 * 1024 || audioTime < 0 || audioTime < previousAudioTime)
                throw CaptureMatroskaVideo.Invalid("音频帧或时间戳无效");
            return true;
        }

        void EnsureCluster(long decode, long pts, bool key)
        {
            long relative = pts - clusterTime;
            if (cluster >= 0 && relative is >= short.MinValue and <= short.MaxValue
                && decode - clusterTime < 10000 && !(key && decode - clusterTime >= 1000))
                return;
            if (cluster >= 0) ebml.End(cluster);
            long anchor = Math.Max(clusterTime, Math.Max(0, decode));
            if (pts - anchor > short.MaxValue) anchor = pts;
            if (pts - anchor < short.MinValue) throw CaptureMatroskaVideo.Invalid("视频帧重排时间超出可用范围");
            clusterTime = anchor;
            clusterPosition = ebml.Position - segment;
            cluster = ebml.Start(0x1F43B675);
            ebml.UInt(0xE7, clusterTime);
        }
    }

    private static void WriteTracks(Ebml ebml, CaptureMatroskaVideo video, CaptureArchiveAudio? audio)
    {
        var tracks = ebml.Start(TracksId);
        var picture = Track(1, 1, video.CodecId, video.CodecPrivate);
        if (video.DefaultDurationNs > 0) ebml.UInt(0x23E383, video.DefaultDurationNs);
        var dimensions = ebml.Start(0xE0);
        ebml.UInt(0xB0, video.Width);
        ebml.UInt(0xBA, video.Height);
        ebml.End(dimensions);
        ebml.End(picture);
        if (audio != null)
        {
            var sound = Track(2, 2, audio.CodecId, audio.CodecPrivate);
            if (audio.CodecDelayNanoseconds > 0) ebml.UInt(0x56AA, audio.CodecDelayNanoseconds);
            if (audio.SeekPreRollNanoseconds > 0) ebml.UInt(0x56BB, audio.SeekPreRollNanoseconds);
            var format = ebml.Start(0xE1);
            ebml.Fixed64(0xB5, BitConverter.DoubleToInt64Bits(audio.SampleRate));
            ebml.UInt(0x9F, audio.Channels);
            if (audio.CodecId == "A_FLAC" && audio.BitDepth > 0) ebml.UInt(0x6264, audio.BitDepth);
            ebml.End(format);
            ebml.End(sound);
        }
        ebml.End(tracks);

        long Track(int number, int type, string codec, byte[] codecPrivate)
        {
            var entry = ebml.Start(0xAE);
            ebml.UInt(0xD7, number); // TrackNumber
            ebml.UInt(0x73C5, number); // TrackUID
            ebml.UInt(0x83, type);
            ebml.UInt(0x9C, 0); // FlagLacing
            ebml.Text(0x86, codec);
            ebml.Binary(0x63A2, codecPrivate);
            return entry;
        }
    }

    /// <summary>Master sizes use an eight-byte EBML size. Backpatching positions
    /// keeps even a large video Cluster off the managed heap.</summary>
    private sealed class Ebml(Stream output)
    {
        internal long Position => output.Position;
        internal void Bytes(ReadOnlySpan<byte> bytes) => output.Write(bytes);
        internal void Text(uint id, string text) => Binary(id, Encoding.UTF8.GetBytes(text));
        internal void Binary(uint id, ReadOnlySpan<byte> bytes)
        {
            Header(id, bytes.Length);
            Bytes(bytes);
        }

        internal void UInt(uint id, long value)
        {
            if (value < 0) throw new InvalidDataException("负的 EBML 无符号数。");
            Span<byte> bytes = stackalloc byte[8];
            BinaryPrimitives.WriteInt64BigEndian(bytes, value);
            int first = 0;
            while (first < 7 && bytes[first] == 0) first++;
            Binary(id, bytes[first..]);
        }

        internal void BlockHeader(uint id, int sampleSize, byte track, short relativeTime, byte flags)
        {
            Header(id, checked(sampleSize + 4));
            Span<byte> header = stackalloc byte[4];
            header[0] = (byte)(0x80 | track);
            BinaryPrimitives.WriteInt16BigEndian(header[1..], relativeTime);
            header[3] = flags;
            Bytes(header);
        }

        internal long Start(uint id)
        {
            Id(id);
            Size(0, 8);
            return Position;
        }

        internal void End(long payloadStart)
        {
            long end = Position;
            output.Position = payloadStart - 8;
            Size(end - payloadStart, 8);
            output.Position = end;
        }

        internal long Fixed64(uint id, long value)
        {
            Header(id, 8);
            long at = Position;
            Raw64(value);
            return at;
        }

        internal void PatchUInt64(long at, long value)
        {
            long end = Position;
            output.Position = at;
            Raw64(value);
            output.Position = end;
        }

        internal long SeekEntry(uint target)
        {
            var entry = Start(0x4DBB);
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, target);
            Binary(0x53AB, bytes);
            var pointer = Fixed64(0x53AC, 0);
            End(entry);
            return pointer;
        }

        private void Raw64(long value)
        {
            Span<byte> bytes = stackalloc byte[8];
            BinaryPrimitives.WriteInt64BigEndian(bytes, value);
            Bytes(bytes);
        }

        private void Id(uint id)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, id);
            int start = id > 0xFFFFFF ? 0 : id > 0xFFFF ? 1 : id > 0xFF ? 2 : 3;
            Bytes(bytes[start..]);
        }

        private void Header(uint id, long length)
        {
            Id(id);
            int width = 1;
            while (width < 8 && (ulong)length >= (1UL << (7 * width)) - 1) width++;
            Size(length, width);
        }

        private void Size(long value, int width)
        {
            if (value < 0 || (ulong)value >= (1UL << (7 * width)) - 1)
                throw new InvalidDataException("EBML 元素过大。");
            ulong encoded = (ulong)value | (1UL << (7 * width));
            Span<byte> bytes = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(bytes, encoded);
            Bytes(bytes[(8 - width)..]);
        }
    }
}
