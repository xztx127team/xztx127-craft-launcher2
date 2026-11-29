using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;

namespace XCL2.App.Services.Plugins;

/// <summary>Materializes the host contract only when compiling a source plugin from an SDK single-file release.</summary>
internal static class BundledPluginContract
{
    // .NET 8 SDK bundle v6 signature; eight preceding little-endian bytes point to the manifest.
    private static readonly byte[] Signature = Convert.FromHexString("8B1202B96A612038727B930214D7A03213F5B9E6EFAE3318EE3B2DCE24B36AAE");

    internal static bool HasModule(string path, Guid expected)
    {
        try
        {
            using var pe = new PEReader(File.OpenRead(path));
            if (!pe.HasMetadata) return false;
            var metadata = pe.GetMetadataReader();
            return metadata.GetGuid(metadata.GetModuleDefinition().Mvid) == expected;
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException) { return false; }
    }

    internal static string Extract(string executable, string name, Guid expectedModule, string cache)
    {
        using var input = File.OpenRead(executable);
        var header = FindHeader(input);
        input.Position = header;
        using var reader = new BinaryReader(input, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != 6 || reader.ReadUInt32() != 0) throw new InvalidDataException("Unsupported .NET single-file bundle.");
        var count = reader.ReadInt32();
        if (count is < 1 or > 100_000) throw new InvalidDataException(executable);
        _ = reader.ReadString(); // bundle ID
        input.Seek(5 * sizeof(long), SeekOrigin.Current); // deps and runtimeconfig positions/lengths, flags
        for (int i = 0; i < count; i++)
        {
            var offset = reader.ReadInt64();
            var length = reader.ReadInt64();
            var compressed = reader.ReadInt64();
            var type = reader.ReadByte();
            var file = reader.ReadString();
            if (type != 1 || !string.Equals(file, name, StringComparison.Ordinal)) continue;
            if (length is <= 0 or > int.MaxValue || offset < 0 || compressed < 0 ||
                (compressed == 0 ? length : compressed) > header - offset) throw new InvalidDataException(file);
            input.Position = offset;
            var content = GC.AllocateUninitializedArray<byte>((int)length);
            if (compressed == 0) input.ReadExactly(content);
            else
            {
                using var decompressor = new DeflateStream(input, CompressionMode.Decompress, leaveOpen: true);
                decompressor.ReadExactly(content);
            }
            using var pe = new PEReader(new MemoryStream(content, writable: false));
            var metadata = pe.GetMetadataReader();
            if (metadata.GetGuid(metadata.GetModuleDefinition().Mvid) != expectedModule)
                throw new InvalidDataException("The bundle does not match the running launcher.");
            var digest = SHA256.HashData(content);
            var folder = Path.Combine(cache, Convert.ToHexString(digest));
            Directory.CreateDirectory(folder);
            var target = Path.Combine(folder, name);
            if (File.Exists(target))
            {
                using var existing = File.OpenRead(target);
                if (digest.AsSpan().SequenceEqual(SHA256.HashData(existing))) return target;
            }
            var temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
            try { File.WriteAllBytes(temp, content); File.Move(temp, target, overwrite: true); }
            finally { File.Delete(temp); }
            return target;
        }
        throw new FileNotFoundException("The bundled launcher contract could not be found.", name);
    }

    private static long FindHeader(FileStream input)
    {
        const int overlap = 39;
        var buffer = new byte[64 * 1024];
        int retained = 0;
        long start = 0;
        while (true)
        {
            int read = input.Read(buffer, retained, buffer.Length - retained);
            if (read == 0) throw new InvalidDataException("No .NET single-file bundle manifest was found.");
            var span = buffer.AsSpan(0, retained + read);
            int index = span.IndexOf(Signature);
            if (index >= sizeof(long))
            {
                var header = BinaryPrimitives.ReadInt64LittleEndian(span[(index - sizeof(long))..]);
                if (header > start + index && header <= input.Length - 12) return header;
            }
            retained = Math.Min(overlap, span.Length);
            span[^retained..].CopyTo(buffer);
            start += span.Length - retained;
        }
    }
}
