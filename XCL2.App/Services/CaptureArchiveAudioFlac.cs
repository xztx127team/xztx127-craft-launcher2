using System.Buffers.Binary;

namespace XCL2.App.Services;

/// <summary>Fixed-block FLAC for the recorder's signed 16-bit PCM (RFC 9639, sections 8–9).</summary>
internal static class CaptureArchiveAudioFlac
{
    private static readonly ushort[] FrameCrcTable = BuildFrameCrcTable();

    // Matroska's A_FLAC CodecPrivate includes the marker and the last-metadata-block header.
    internal static byte[] StreamInfo(int sampleRate, int channels, int nominalBlockSize)
    {
        ValidateFormat(sampleRate, channels, nominalBlockSize);
        var info = new byte[42];
        "fLaC"u8.CopyTo(info);
        info[4] = 0x80;
        info[7] = 34;
        BinaryPrimitives.WriteUInt16BigEndian(info.AsSpan(8), (ushort)nominalBlockSize);
        BinaryPrimitives.WriteUInt16BigEndian(info.AsSpan(10), (ushort)nominalBlockSize);
        // A recording's frame-size range, total sample count and PCM MD5 are initially unknown (zero).
        ulong format = ((ulong)(uint)sampleRate << 44) | ((ulong)(uint)(channels - 1) << 41) | (15UL << 36);
        BinaryPrimitives.WriteUInt64BigEndian(info.AsSpan(18), format);
        return info;
    }

    // The caller supplies nominalBlockSize samples per channel except in the last, unpadded frame.
    internal static byte[] Encode(ReadOnlySpan<short> interleaved, int channels, int sampleRate,
        int frameNumber, int nominalBlockSize)
    {
        ValidateFormat(sampleRate, channels, nominalBlockSize);
        if (frameNumber < 0) throw new ArgumentOutOfRangeException(nameof(frameNumber));
        if (interleaved.IsEmpty || interleaved.Length % channels != 0)
            throw new ArgumentException("FLAC 输入必须由完整的交错 PCM 采样组成。", nameof(interleaved));
        int samples = interleaved.Length / channels;
        if (samples > nominalBlockSize) throw new ArgumentOutOfRangeException(nameof(interleaved));

        Span<byte> header = stackalloc byte[13];
        header[0] = 0xff;
        header[1] = 0xf8; // Fixed-block stream.
        int blockCode = samples == 4096 ? 12 : 7;
        int rateCode = sampleRate switch
        {
            88200 => 1, 176400 => 2, 192000 => 3, 8000 => 4, 16000 => 5, 22050 => 6,
            24000 => 7, 32000 => 8, 44100 => 9, 48000 => 10, 96000 => 11, _ => 0
        };
        header[2] = (byte)((blockCode << 4) | rateCode);
        header[3] = (byte)(((channels - 1) << 4) | 8); // Independent channels, 16-bit samples.
        int headerLength = 4 + WriteFrameNumber(header[4..], frameNumber);
        if (blockCode == 7)
        {
            BinaryPrimitives.WriteUInt16BigEndian(header[headerLength..], (ushort)(samples - 1));
            headerLength += 2;
        }
        header[headerLength] = HeaderCrc(header[..headerLength]);
        headerLength++;

        Span<bool> constant = stackalloc bool[channels];
        int size = headerLength + channels + 2; // One subframe header per channel, plus the frame CRC.
        for (int channel = 0; channel < channels; channel++)
        {
            bool same = true;
            for (int i = channel + channels; i < interleaved.Length; i += channels)
            {
                if (interleaved[i] == interleaved[channel]) continue;
                same = false;
                break;
            }
            constant[channel] = same;
            size += sizeof(short) * (same ? 1 : samples);
        }

        var frame = new byte[size];
        header[..headerLength].CopyTo(frame);
        int offset = headerLength;
        for (int channel = 0; channel < channels; channel++)
        {
            frame[offset++] = constant[channel] ? (byte)0 : (byte)2;
            int end = constant[channel] ? channel + 1 : interleaved.Length;
            for (int i = channel; i < end; i += channels)
            {
                BinaryPrimitives.WriteInt16BigEndian(frame.AsSpan(offset), interleaved[i]);
                offset += sizeof(short);
            }
        }

        ushort crc = 0;
        foreach (byte value in frame.AsSpan(0, offset))
            crc = (ushort)((crc << 8) ^ FrameCrcTable[(crc >> 8) ^ value]);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(offset), crc);
        return frame;
    }

    private static void ValidateFormat(int sampleRate, int channels, int nominalBlockSize)
    {
        if (sampleRate is < 1 or > 0xfffff) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (channels is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(channels));
        if (nominalBlockSize is < 16 or > 65535) throw new ArgumentOutOfRangeException(nameof(nominalBlockSize));
    }

    private static int WriteFrameNumber(Span<byte> destination, int number)
    {
        if (number < 128)
        {
            destination[0] = (byte)number;
            return 1;
        }
        // FLAC extends the UTF-8 number representation to six bytes for a 31-bit frame index.
        int length = number switch { <= 0x7ff => 2, <= 0xffff => 3, <= 0x1fffff => 4, <= 0x3ffffff => 5, _ => 6 };
        for (int i = length - 1; i > 0; i--)
        {
            destination[i] = (byte)(0x80 | (number & 63));
            number >>= 6;
        }
        destination[0] = (byte)((0xff << (8 - length)) | number);
        return length;
    }

    private static byte HeaderCrc(ReadOnlySpan<byte> header)
    {
        byte crc = 0;
        foreach (byte value in header)
        {
            crc ^= value;
            for (int i = 0; i < 8; i++)
                crc = (byte)(((crc & 0x80) == 0 ? 0 : 0x07) ^ (crc << 1));
        }
        return crc;
    }

    private static ushort[] BuildFrameCrcTable()
    {
        var table = new ushort[256];
        for (int i = 0; i < table.Length; i++)
        {
            ushort crc = (ushort)(i << 8);
            for (int bit = 0; bit < 8; bit++)
                crc = (ushort)(((crc & 0x8000) == 0 ? 0 : 0x8005) ^ (crc << 1));
            table[i] = crc;
        }
        return table;
    }
}
