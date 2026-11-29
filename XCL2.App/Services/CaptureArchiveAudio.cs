using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using Concentus;
using Concentus.Enums;

namespace XCL2.App.Services;

/// <summary>Pulls one encoded audio packet at a time for a Matroska recording export.</summary>
internal sealed class CaptureArchiveAudio : IDisposable
{
    private const int PcmRate = CaptureAudioMixer.Rate;
    private const int OpusBlock = 960; // 20 ms at the Opus track clock.
    private const int FlacBlock = 4096;

    private readonly Stream _pcm; // Owned by the recording session.
    private readonly byte[] _block;
    private readonly IOpusEncoder? _opus;
    private readonly int _lookahead;
    private long _sourceFrames;
    private long _packetFrames;
    private int _flacNumber;
    private bool _sourceEnded;

    internal int Channels { get; }
    internal int SampleRate => PcmRate;
    internal int BitDepth => 16;
    internal string CodecId { get; }
    internal byte[] CodecPrivate { get; }
    internal long CodecDelayNanoseconds => Nanoseconds(_lookahead);
    internal long SeekPreRollNanoseconds => _opus is null ? 0 : 80_000_000;
    internal long DiscardPaddingNanoseconds { get; private set; }
    internal double DurationMilliseconds => _sourceFrames * 1000d / SampleRate;

    internal static CaptureArchiveAudio? Open(Stream sourcePcm, int channels, string codec, int audioKbps, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(sourcePcm);
        if (codec is not ("opus" or "flac")) throw new ArgumentException("Unknown archive audio format.", nameof(codec));
        if (channels is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(channels));
        if (!sourcePcm.CanRead || !sourcePcm.CanSeek) throw new ArgumentException("A seekable PCM recording is required.", nameof(sourcePcm));
        if (sourcePcm.Length % (channels * sizeof(short)) != 0) throw new InvalidDataException("Incomplete interleaved PCM frame.");
        if (sourcePcm.Length == 0) return null;
        sourcePcm.Position = 0;
        return new CaptureArchiveAudio(sourcePcm, channels, codec, audioKbps);
    }

    private CaptureArchiveAudio(Stream sourcePcm, int channels, string codec, int audioKbps)
    {
        _pcm = sourcePcm;
        Channels = channels;
        if (codec == "flac")
        {
            CodecId = "A_FLAC";
            CodecPrivate = CaptureArchiveAudioFlac.StreamInfo(SampleRate, Channels, FlacBlock);
            _block = new byte[FlacBlock * Channels * sizeof(short)];
            return;
        }

        // Keep Opus entirely managed, even if an unrelated native codec exists on PATH.
        OpusCodecFactory.AttemptToUseNativeLibrary = false;
        _opus = OpusCodecFactory.CreateEncoder(PcmRate, Channels, OpusApplication.OPUS_APPLICATION_AUDIO, null);
        _opus.Bitrate = Math.Clamp(audioKbps, 6, 510) * 1000;
        _lookahead = _opus.Lookahead;
        CodecId = "A_OPUS";
        CodecPrivate = new byte[19];
        "OpusHead"u8.CopyTo(CodecPrivate);
        CodecPrivate[8] = 1; // Version 1, gain 0 and channel mapping family 0.
        CodecPrivate[9] = (byte)Channels;
        BinaryPrimitives.WriteUInt16LittleEndian(CodecPrivate.AsSpan(10), checked((ushort)_lookahead));
        BinaryPrimitives.WriteUInt32LittleEndian(CodecPrivate.AsSpan(12), PcmRate);
        _block = new byte[OpusBlock * Channels * sizeof(short)];
    }

    internal bool TryRead(out byte[] frame, out long timestampMilliseconds, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        DiscardPaddingNanoseconds = 0;
        frame = Array.Empty<byte>();
        timestampMilliseconds = (_packetFrames * 1000 + SampleRate / 2) / SampleRate;
        int bytes = 0;
        while (!_sourceEnded && bytes < _block.Length)
        {
            cancellation.ThrowIfCancellationRequested();
            int read = _pcm.Read(_block, bytes, _block.Length - bytes);
            if (read == 0) _sourceEnded = true;
            bytes += read;
        }
        int stride = Channels * sizeof(short);
        if (bytes % stride != 0) throw new InvalidDataException("The recording ends with an incomplete PCM frame.");
        int samples = bytes / stride;
        _sourceFrames += samples;

        if (_opus is null)
        {
            if (samples == 0) return false;
            frame = CaptureArchiveAudioFlac.Encode(MemoryMarshal.Cast<byte, short>(_block.AsSpan(0, bytes)),
                Channels, SampleRate, _flacNumber++, FlacBlock);
            _packetFrames += samples;
            return true;
        }

        // Include the encoder delay in the output before trimming the terminal padding.
        // The source may end exactly on a packet boundary and still need one drain packet.
        long wanted = _sourceFrames + _lookahead;
        if (_sourceEnded && (_sourceFrames == 0 || _packetFrames >= wanted)) return false;
        _block.AsSpan(bytes).Clear();
        Span<byte> packet = stackalloc byte[1275];
        int length = _opus.Encode(MemoryMarshal.Cast<byte, short>(_block.AsSpan()), OpusBlock, packet, packet.Length);
        if (length is <= 0 or > 1275) throw new InvalidDataException("Opus encoding failed.");
        frame = packet[..length].ToArray();
        _packetFrames += OpusBlock;
        if (_sourceEnded && _packetFrames > wanted)
            DiscardPaddingNanoseconds = Nanoseconds(_packetFrames - wanted);
        return true;
    }

    private long Nanoseconds(long samples) => (samples * 1_000_000_000 + SampleRate / 2) / SampleRate;

    public void Dispose() => (_opus as IDisposable)?.Dispose();
}
