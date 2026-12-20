using System.IO;
using System.Text;
using System.Text.Json;

namespace XCL2.App.Services;

/// <summary>
/// Conservative shared budget for anonymous MyMemory /get requests. Records only
/// timestamps and character counts, never source text. UI and summary requests
/// share this allowance; a shared IP can exhaust the remote allowance earlier.
/// https://mymemory.translated.net/doc/usagelimits.php
/// </summary>
internal static class MyMemoryAnonymousQuota
{
    internal const int CharacterLimit = 5000;
    internal const int AutomaticCharacterLimit = 3000;
    private static readonly object Gate = new();
    private static readonly TimeSpan Window = TimeSpan.FromHours(24);
    private static DateTimeOffset _memoryBlock;

    private sealed class Usage
    {
        public Usage() { }
        public DateTimeOffset BlockedUntilUtc { get; set; }
        public List<Reservation> Reservations { get; set; } = [];
    }
    private sealed class Reservation
    {
        public Reservation() { }
        public DateTimeOffset AtUtc { get; set; }
        public int Characters { get; set; }
        public bool Automatic { get; set; }
    }

    internal static Task<bool> TryReserveAsync(string text, bool automatic = false, CancellationToken ct = default) =>
        Task.Run(() => TryReserve(text, automatic), ct);

    private static bool TryReserve(string text, bool automatic)
    {
        if (Encoding.UTF8.GetByteCount(text) > 500 || text.Contains('\n') || text.Contains('\r')) return false;
        var characters = text.EnumerateRunes().Count();
        if (characters <= 0 || characters > CharacterLimit) return false;
        return Update(characters, false, automatic);
    }

    internal static Task PauseAfterQuotaResponseAsync() => Task.Run(() => Update(0, true, false));

    internal static int ResponseStatus(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("responseStatus", out var value)) return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        return value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out var parsed) ? parsed : 0;
    }

    internal static bool IsQuotaResponse(JsonElement root) => root.ValueKind == JsonValueKind.Object &&
        (root.TryGetProperty("quotaFinished", out var value) && (value.ValueKind == JsonValueKind.True ||
            value.ValueKind == JsonValueKind.String && string.Equals(value.GetString(), "true", StringComparison.OrdinalIgnoreCase)) ||
         ResponseStatus(root) == 429);

    private static bool Update(int characters, bool exhausted, bool automatic)
    {
        lock (Gate)
        {
            var now = DateTimeOffset.UtcNow;
            if (exhausted) _memoryBlock = now + Window;
            if (!exhausted && _memoryBlock > now) return false;
            try
            {
                Directory.CreateDirectory(App.DataDir);
                // FileShare.None also prevents separate launcher processes from spending
                // the same remaining allowance. A busy/unwritable file fails closed.
                using var stream = new FileStream(Path.Combine(App.DataDir, "mymemory-anonymous-usage.json"),
                    FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                Usage usage;
                try
                {
                    if (stream.Length > 512 * 1024) throw new InvalidDataException();
                    usage = stream.Length == 0 ? new Usage() : JsonSerializer.Deserialize<Usage>(stream)
                        ?? throw new InvalidDataException();
                    if (usage.Reservations == null || usage.Reservations.Count > CharacterLimit ||
                        usage.Reservations.Any(r => r == null || r.Characters <= 0 || r.Characters > CharacterLimit))
                        throw new InvalidDataException();
                }
                catch (Exception error) when (error is JsonException or InvalidDataException)
                {
                    // A partial write or invalid ledger must not reset spent allowance.
                    usage = new Usage { BlockedUntilUtc = now + Window };
                }
                usage.Reservations.RemoveAll(r => r.AtUtc <= now - Window);
                if (usage.BlockedUntilUtc < _memoryBlock) usage.BlockedUntilUtc = _memoryBlock;
                var allowed = !exhausted && usage.BlockedUntilUtc <= now &&
                    usage.Reservations.Sum(r => (long)r.Characters) + characters <= CharacterLimit &&
                    (!automatic || usage.Reservations.Where(r => r.Automatic).Sum(r => (long)r.Characters) + characters <= AutomaticCharacterLimit);
                if (allowed) usage.Reservations.Add(new Reservation { AtUtc = now, Characters = characters, Automatic = automatic });
                var bytes = JsonSerializer.SerializeToUtf8Bytes(usage);
                stream.Position = 0;
                stream.Write(bytes);
                stream.SetLength(bytes.Length);
                stream.Flush(true);
                // Reserve before sending, including failed/aborted requests. Restarting
                // or changing service order never refunds a potentially charged request.
                return allowed;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return false;
            }
        }
    }
}
