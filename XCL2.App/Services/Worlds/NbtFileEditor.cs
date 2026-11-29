using System.Globalization;
using System.IO;
using System.Security.Cryptography;

namespace XCL2.App.Services.Worlds;

/// <summary>Edits existing Java tags in memory. Only an explicit save replaces the original.</summary>
public sealed class NbtFileEditor
{
    private static readonly object SaveGate = new();
    private byte[] _originalHash;
    public string FilePath { get; }
    public NbtDocument Document { get; }
    public NbtField Root { get; }
    public bool IsDirty { get; private set; }

    private NbtFileEditor(string path, NbtDocument document, byte[] hash)
    {
        FilePath = path; Document = document; _originalHash = hash;
        Root = new NbtField(document.Name, () => Document.Root, t => Document.Root = t, () => IsDirty = true);
    }

    public static NbtFileEditor Open(string path)
    {
        path = Path.GetFullPath(path);
        WorldArchiveService.RejectLinks(path);
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var document = NbtDocument.Load(file, true);
        file.Position = 0;
        return new NbtFileEditor(path, document, SHA256.HashData(file));
    }

    public string? WorldDirectory
    {
        get
        {
            for (var dir = Directory.GetParent(FilePath); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "level.dat"))) return dir.FullName;
            return null;
        }
    }

    public string Save()
    {
        lock (SaveGate)
        {
            if (!IsDirty) throw new InvalidOperationException();
            WorldArchiveService.RejectLinks(FilePath);
            using var worldLock = WorldDirectory is string world ? WorldArchiveService.LockWorld(world) : null;
            string token = Guid.NewGuid().ToString("N");
            string temporary = FilePath + "." + token + ".tmp";
            string backup = FilePath + "." + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + token + ".bak";
            try
            {
                Document.Save(temporary);
                byte[] newHash;
                using (var check = File.OpenRead(temporary))
                {
                    _ = NbtDocument.Load(check, true);
                    check.Position = 0;
                    newHash = SHA256.HashData(check);
                }
                // Deny writes to the old file until the atomic replace and backup have completed.
                using var original = File.Open(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
                if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) original.Lock(0, 1);
                if (original.Length > 64L * 1024 * 1024) throw new NbtFileChangedException();
                if (!SHA256.HashData(original).AsSpan().SequenceEqual(_originalHash)) throw new NbtFileChangedException();
                File.Replace(temporary, FilePath, backup);
                _originalHash = newHash; IsDirty = false;
                return backup;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
}

public sealed class NbtFileChangedException : IOException { }

public sealed class NbtField
{
    private static readonly string[] Types = ["End", "Byte", "Short", "Int", "Long", "Float", "Double", "ByteArray", "String", "List", "Compound", "IntArray", "LongArray"];
    private readonly Func<NbtTag> _read;
    private readonly Action<NbtTag> _write;
    private readonly Action _changed;
    public string Name { get; }
    public string TypeName => Types[_read().Type];
    public bool CanEdit => _read().Type is >= 1 and <= 6 or 8;
    public int Count => _read().Value switch { NbtList list => list.Items.Count, Dictionary<string, NbtTag> map => map.Count, Array array => array.Length, _ => 0 };
    public string ValueText => _read().Value switch
    {
        string text => text, float value => value.ToString("R", CultureInfo.InvariantCulture),
        double value => value.ToString("R", CultureInfo.InvariantCulture),
        IFormattable value => value.ToString(null, CultureInfo.InvariantCulture), _ => ""
    };

    internal NbtField(string name, Func<NbtTag> read, Action<NbtTag> write, Action changed)
    { Name = name; _read = read; _write = write; _changed = changed; }

    public IEnumerable<NbtField> Children(int offset, int length)
    {
        if (offset < 0 || length < 0 || offset > Count - length) throw new ArgumentOutOfRangeException();
        var value = _read().Value;
        if (value is Dictionary<string, NbtTag> map)
        {
            foreach (string key in map.Keys.Skip(offset).Take(length))
                yield return new(key, () => map[key], tag => map[key] = tag, _changed);
            yield break;
        }
        for (int i = offset; i < offset + length; i++)
        {
            int index = i;
            string name = "[" + i.ToString(CultureInfo.InvariantCulture) + "]";
            if (value is NbtList list) yield return new(name, () => list.Items[index], tag => list.Items[index] = tag, _changed);
            else if (value is byte[] bytes) yield return new(name, () => new(1, unchecked((sbyte)bytes[index])), tag => bytes[index] = unchecked((byte)(sbyte)tag.Value), _changed);
            else if (value is int[] ints) yield return new(name, () => new(3, ints[index]), tag => ints[index] = (int)tag.Value, _changed);
            else if (value is long[] longs) yield return new(name, () => new(4, longs[index]), tag => longs[index] = (long)tag.Value, _changed);
        }
    }

    public bool TrySet(string text)
    {
        var old = _read();
        if (!CanEdit) return false;
        if (text == ValueText) return true;
        var culture = CultureInfo.InvariantCulture;
        const NumberStyles integer = NumberStyles.Integer;
        const NumberStyles real = NumberStyles.Float;
        static bool ExplicitInfinity(string value) => value.Trim() is "Infinity" or "+Infinity" or "-Infinity";
        object? value = old.Type switch
        {
            1 when sbyte.TryParse(text, integer, culture, out var n) => (object)n,
            2 when short.TryParse(text, integer, culture, out var n) => (object)n,
            3 when int.TryParse(text, integer, culture, out var n) => (object)n,
            4 when long.TryParse(text, integer, culture, out var n) => (object)n,
            5 when float.TryParse(text, real, culture, out var n) && (!float.IsInfinity(n) || ExplicitInfinity(text)) => (object)n,
            6 when double.TryParse(text, real, culture, out var n) && (!double.IsInfinity(n) || ExplicitInfinity(text)) => (object)n,
            8 when text.Length <= ushort.MaxValue && text.Sum(c => c is > '\0' and < '\u0080' ? 1 : c < '\u0800' ? 2 : 3) <= ushort.MaxValue => text,
            _ => null
        };
        if (value == null) return false;
        _write(new(old.Type, value)); _changed(); return true;
    }
}
