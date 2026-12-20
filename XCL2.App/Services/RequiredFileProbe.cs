using System.Buffers;
using System.Buffers.Binary;
using System.IO;

namespace XCL2.App.Services;

/// <summary>Metadata-only checks of explicitly declared game files. Never walks user data.</summary>
internal static class RequiredFileProbe
{
    private const int EndRecordLength = 22;
    private const int CentralHeaderLength = 46;
    private const uint EndSignature = 0x06054b50;
    private const uint CentralSignature = 0x02014b50;
    private readonly record struct DirectoryInfo(ulong Count, ulong Offset, ulong Size, bool SingleDisk);

    internal static bool IsUsable(string path, long expectedSize = 0, bool inspectArchive = false,
        CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArchiveImportSafety.CheckLinks(path);
            var file = new FileInfo(path);
            if (!file.Exists || file.Length == 0 || expectedSize > 0 && file.Length != expectedSize) return false;
            if (!inspectArchive) return true;
            using var stream = File.OpenRead(path);
            return HasUsableDirectory(stream, cancellationToken);
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (EndOfStreamException) { return false; }
        catch (InvalidDataException) { return false; }
        // Permission/sharing errors are unknown, not proof that a file is missing.
    }

    private static bool HasUsableDirectory(Stream stream, CancellationToken token)
    {
        Span<byte> end = stackalloc byte[EndRecordLength];
        var footer = FindEndRecord(stream, end);
        if (footer < 0) return false;
        var entries = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
        var size = BinaryPrimitives.ReadUInt32LittleEndian(end[12..]);
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
        var singleDisk = BinaryPrimitives.ReadUInt32LittleEndian(end[4..]) == 0 &&
            BinaryPrimitives.ReadUInt16LittleEndian(end[8..]) == entries;
        var directory = new DirectoryInfo(entries, offset, size, singleDisk);

        // Writers can emit ZIP64 records even for a small JAR. Conversely, a classic
        // ZIP with exactly 65535 entries can legitimately have no ZIP64 locator.
        if ((!singleDisk || entries == ushort.MaxValue || (long)offset + size != footer) &&
            !ReadOptionalZip64(stream, ref footer, ref directory)) return false;
        if (!directory.SingleDisk || directory.Count is 0 or > ArchiveImportSafety.MaximumEntries ||
            directory.Offset > (ulong)footer || directory.Size > (ulong)footer - directory.Offset ||
            directory.Size / CentralHeaderLength < directory.Count) return false;

        stream.Position = (long)directory.Offset;
        long directoryEnd = stream.Position + (long)directory.Size;
        Span<byte> header = stackalloc byte[CentralHeaderLength];
        Span<byte> discard = stackalloc byte[512];
        for (ulong i = 0; i < directory.Count; i++)
        {
            if ((i & 255) == 0) token.ThrowIfCancellationRequested();
            if (directoryEnd - stream.Position < header.Length) return false;
            stream.ReadExactly(header);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != CentralSignature) return false;
            int variableLength = BinaryPrimitives.ReadUInt16LittleEndian(header[28..]) +
                BinaryPrimitives.ReadUInt16LittleEndian(header[30..]) +
                BinaryPrimitives.ReadUInt16LittleEndian(header[32..]);
            if (variableLength > directoryEnd - stream.Position) return false;
            // Consume common short names from the file buffer without a seek or a string allocation.
            if (variableLength <= discard.Length) stream.ReadExactly(discard[..variableLength]);
            else stream.Seek(variableLength, SeekOrigin.Current);
        }
        if (stream.Position == footer) return true;

        // A central-directory digital signature may follow the last entry. Writers
        // can count it inside the directory size or place it immediately afterwards.
        if (stream.Position != directoryEnd && directoryEnd != footer || footer - stream.Position < 6) return false;
        stream.ReadExactly(header[..6]);
        return BinaryPrimitives.ReadUInt32LittleEndian(header) == 0x05054b50 &&
            BinaryPrimitives.ReadUInt16LittleEndian(header[4..]) == footer - stream.Position;
    }

    private static long FindEndRecord(Stream stream, Span<byte> end)
    {
        long length = stream.Length;
        if (length < EndRecordLength) return -1;
        stream.Position = length - EndRecordLength;
        stream.ReadExactly(end);
        if (BinaryPrimitives.ReadUInt32LittleEndian(end) == EndSignature &&
            BinaryPrimitives.ReadUInt16LittleEndian(end[20..]) == 0) return length - EndRecordLength;

        // Only commented archives need a backwards search. The ZIP comment is at most 64 KiB - 1.
        int tailLength = (int)Math.Min(length, ushort.MaxValue + EndRecordLength);
        var rented = ArrayPool<byte>.Shared.Rent(tailLength);
        try
        {
            var tail = rented.AsSpan(0, tailLength);
            stream.Position = length - tailLength;
            stream.ReadExactly(tail);
            for (int i = tailLength - EndRecordLength - 1; i >= 0; i--)
            {
                var candidate = tail.Slice(i, EndRecordLength);
                if (BinaryPrimitives.ReadUInt32LittleEndian(candidate) != EndSignature ||
                    BinaryPrimitives.ReadUInt16LittleEndian(candidate[20..]) != tailLength - i - EndRecordLength) continue;
                candidate.CopyTo(end);
                return length - tailLength + i;
            }
            return -1;
        }
        finally { ArrayPool<byte>.Shared.Return(rented); }
    }

    private static bool ReadOptionalZip64(Stream stream, ref long footer, ref DirectoryInfo directory)
    {
        const int locatorLength = 20;
        if (footer < locatorLength) return true;
        long locator = footer - locatorLength;
        Span<byte> record = stackalloc byte[56]; // fixed ZIP64 EOCD including signature and size
        stream.Position = locator;
        stream.ReadExactly(record[..locatorLength]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(record) != 0x07064b50) return true;
        var start = BinaryPrimitives.ReadUInt64LittleEndian(record[8..]);
        if (locator < record.Length || start > (ulong)(locator - record.Length) ||
            BinaryPrimitives.ReadUInt32LittleEndian(record[4..]) != 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(record[16..]) != 1) return false;

        stream.Position = (long)start;
        stream.ReadExactly(record);
        if (BinaryPrimitives.ReadUInt32LittleEndian(record) != 0x06064b50 ||
            BinaryPrimitives.ReadUInt64LittleEndian(record[4..]) != (ulong)locator - start - 12) return false;
        var entries = BinaryPrimitives.ReadUInt64LittleEndian(record[32..]);
        directory = new DirectoryInfo(entries, BinaryPrimitives.ReadUInt64LittleEndian(record[48..]),
            BinaryPrimitives.ReadUInt64LittleEndian(record[40..]), BinaryPrimitives.ReadUInt64LittleEndian(record[16..]) == 0 &&
            BinaryPrimitives.ReadUInt64LittleEndian(record[24..]) == entries);
        footer = (long)start;
        return true;
    }
}
