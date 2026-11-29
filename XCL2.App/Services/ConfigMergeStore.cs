using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace XCL2.App.Services;

/// <summary>跨进程配置提交。只提交本实例真实修改的字段；冲突显式失败，旧文件保留。</summary>
internal static class ConfigMergeStore
{
    private readonly record struct Value(bool Exists, JsonNode? Node);
    private static bool Same(Value a, Value b) => a.Exists == b.Exists && JsonNode.DeepEquals(a.Node, b.Node);
    private static Value At(JsonObject? obj, string key) => obj != null && obj.TryGetPropertyValue(key, out var value)
        ? new(true, value) : new(false, null);

    internal static string Merge(string previousLocal, string previousDisk, string local, string disk)
    {
        static JsonObject ParseObject(string json) => JsonNode.Parse(json) as JsonObject
            ?? throw new JsonException("配置必须是 JSON 对象。");
        var result = MergeValue(new(true, ParseObject(previousLocal)), new(true, ParseObject(previousDisk)),
            new(true, ParseObject(local)), new(true, ParseObject(disk)), "设置");
        return result.Node!.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static Value MergeValue(Value beforeLocal, Value beforeDisk, Value local, Value disk, string path)
    {
        if (Same(local, beforeLocal)) return new(disk.Exists, disk.Node?.DeepClone());
        // Even an unchanged disk object may contain fields unknown to this version's serializer.
        // Merge its children before taking the stable-disk fast path, or an ordinary save would
        // delete every unknown extension property absent from both local snapshots.
        if (local.Node is JsonObject localObject && disk.Node is JsonObject diskObject &&
            beforeLocal.Node is JsonObject oldLocal && beforeDisk.Node is JsonObject oldDisk)
        {
            var result = new JsonObject();
            foreach (var key in localObject.Select(p => p.Key).Concat(diskObject.Select(p => p.Key))
                         .Concat(oldLocal.Select(p => p.Key)).Concat(oldDisk.Select(p => p.Key)).Distinct(StringComparer.Ordinal))
            {
                var merged = MergeValue(At(oldLocal, key), At(oldDisk, key), At(localObject, key), At(diskObject, key), path + "." + key);
                if (merged.Exists) result[key] = merged.Node;
            }
            return new(true, result);
        }
        if (Same(disk, beforeDisk) || Same(local, disk)) return new(local.Exists, local.Node?.DeepClone());
        throw new IOException($"另一份启动器已修改“{path}”，本次未覆盖磁盘设置。请重启此启动器实例，重新读取设置后再修改。");
    }

    internal static string Commit(string path, string local, string previousLocal, string previousDisk, bool recoverInvalid = false,
        Action<string>? publishMirror = null, Action<Exception>? onMirrorError = null, Action<string>? validate = null,
        Func<string, bool>? isValidBackup = null)
    {
        return UnderLock(path, () => CommitLocked(path, local, previousLocal, previousDisk, recoverInvalid,
            publishMirror, onMirrorError, validate, isValidBackup));
    }

    private static string CommitLocked(string path, string local, string previousLocal, string previousDisk, bool recoverInvalid = false,
        Action<string>? publishMirror = null, Action<Exception>? onMirrorError = null, Action<string>? validate = null,
        Func<string, bool>? isValidBackup = null)
    {
        var full = Path.GetFullPath(path);
        string disk;
        var usablePrimary = File.Exists(full);
        if (!usablePrimary) disk = previousDisk;
        else
        {
            disk = File.ReadAllText(full);
            try
            {
                if (JsonNode.Parse(disk) is not JsonObject) throw new JsonException("配置必须是对象。");
                // Load may have recovered a mirror because valid JSON contains a bad
                // known field type. Preserve that unusable primary too, then restore
                // the already loaded snapshot instead of making every save fail forever.
                if (recoverInvalid) validate?.Invoke(disk);
            }
            catch (JsonException) when (recoverInvalid)
            {
                File.Copy(full, full + ".corrupt-" + Guid.NewGuid().ToString("N"), false);
                disk = previousDisk;
                usablePrimary = false;
            }
        }
        var merged = Merge(previousLocal, previousDisk, local, disk);
        // Schema validation belongs before the durable commit. A JSON object with an invalid
        // known field type must not silently poison the primary configuration on an unrelated save.
        validate?.Invoke(merged);
        WriteWithBackup(full, merged, usablePrimary ? disk : null, recoverInvalid && previousDisk != "{}" ? previousDisk : null, isValidBackup ?? (text =>
        {
            try { return JsonNode.Parse(text) is JsonObject; }
            catch (JsonException) { return false; }
        }));
        // A primary commit remains successful if an optional mirror is unwritable or a
        // mirror observer fails. Callers can advance snapshots and notify Saved exactly once.
        try { publishMirror?.Invoke(merged); }
        catch (Exception ex)
        {
            try { onMirrorError?.Invoke(ex); } catch { /* A diagnostic observer cannot undo a commit. */ }
        }
        return merged;
    }

    internal static T UnderLock<T>(string path, Func<T> operation)
    {
        var full = Path.GetFullPath(path);
        if (!OperatingSystem.IsWindows())
        {
            // Headless tools also use the store. Keep a stable lock inode so a waiter and a
            // new writer can never lock two different files for the same configuration.
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var wait = Stopwatch.StartNew();
            FileStream held;
            while (true)
            {
                try
                {
                    held = new FileStream(full + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    break;
                }
                catch (IOException ex) when ((ex.HResult & 0xffff) is 11 or 32 or 33 && wait.Elapsed < TimeSpan.FromSeconds(5))
                {
                    Thread.Sleep(25);
                }
            }
            using (held) return operation();
        }
        var identity = full.ToUpperInvariant();
        using var gate = new Mutex(false, "XCL2.Config." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))));
        var acquired = false;
        try
        {
            try { acquired = gate.WaitOne(TimeSpan.FromSeconds(5)); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new IOException("另一份启动器正在保存设置，请稍后重试。本次没有覆盖配置。");
            return operation();
        }
        finally { if (acquired) gate.ReleaseMutex(); }
    }

    // The backup is durable before the new primary replaces its predecessor. A corrupt
    // primary never becomes a backup, and saving an unchanged UI does not rotate history.
    internal static void WriteWithBackup(string path, string content, string? previous, string? recovered,
        Func<string, bool> isValid)
    {
        var backup = path + ".bak";
        if (previous != null && !string.Equals(previous, content, StringComparison.Ordinal))
            WriteAtomically(backup, previous);
        else if (!File.Exists(backup) || !isValid(File.ReadAllText(backup)))
            WriteAtomically(backup, previous ?? recovered ?? content);
        if (!string.Equals(previous, content, StringComparison.Ordinal))
            WriteAtomically(path, content);
    }

    internal static void WriteAtomically(string path, string content)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var bytes = Encoding.UTF8.GetBytes(content);
                file.Write(bytes); file.Flush(flushToDisk: true);
            }
            File.Move(temporary, full, overwrite: true);
        }
        finally { try { File.Delete(temporary); } catch { } }
    }
}
