using System.IO;
using System.Text;
using System.Text.Json;

namespace XCL2.App.Services;

/// <summary>Collects deltas by provider index. Only a completed assistant turn may expose calls to the dispatcher.</summary>
internal sealed class AiProviderToolCalls
{
    private sealed class Call
    {
        internal string Id = "";
        internal readonly StringBuilder Name = new();
        internal readonly StringBuilder Arguments = new();
        internal JsonElement Initial;
        internal bool Closed;
    }

    private readonly SortedDictionary<int, Call> _calls = new();
    private readonly AiNativeReplay _replay = new();
    internal JsonElement? ReplayMessage { get; private set; }
    internal string? ProviderScope { get; set; }
    private int _chars;
    private bool _complete;
    private bool _invalid;
    internal bool Any => _invalid || _calls.Count != 0;
    internal IReadOnlyList<string> Ids => _calls.Values.Select(c => c.Id).ToList();

    private static string? Field(JsonElement v, string k) => v.ValueKind == JsonValueKind.Object
        && v.TryGetProperty(k, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    private static int Index(JsonElement item, int fallback) => item.ValueKind == JsonValueKind.Object
        && item.TryGetProperty("index", out var i) && i.TryGetInt32(out var n) ? n : fallback;
    private Call Slot(int index)
    {
        if (index < 0 || index > 65535) throw new InvalidDataException(AiLauncherToolBatch.Invalid);
        if (!_calls.TryGetValue(index, out var call)) _calls[index] = call = new Call();
        return call;
    }
    private void Add(StringBuilder output, string? part)
    {
        if (string.IsNullOrEmpty(part)) return;
        _chars = checked(_chars + part.Length);
        if (_chars > AiLauncherToolBatch.MaxArgumentChars) throw new InvalidDataException(AiLauncherToolBatch.Invalid);
        output.Append(part);
    }

    internal void OpenAI(JsonElement delta, string? finish, bool streaming)
    {
        if (_invalid) return;
        try
        {
        _replay.OpenAI(delta, streaming);
        if (!streaming) { _calls.Clear(); _chars = 0; _complete = false; }
        if (delta.ValueKind == JsonValueKind.Object && delta.TryGetProperty("tool_calls", out var calls)
            && calls.ValueKind == JsonValueKind.Array)
        {
            int next = 0;
            foreach (var part in calls.EnumerateArray())
            {
                var call = Slot(Index(part, streaming ? (calls.GetArrayLength() == 1 ? 0 : -1) : next++));
                if (Field(part, "id") is { Length: > 0 } id)
                {
                    if (call.Id.Length > 0 && call.Id != id) throw new InvalidDataException(AiLauncherToolBatch.Invalid);
                    call.Id = id;
                }
                if (part.TryGetProperty("function", out var function))
                {
                    Add(call.Name, Field(function, "name"));
                    Add(call.Arguments, Field(function, "arguments"));
                }
            }
        }
        if (finish == "tool_calls") _complete = true;
        }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException or InvalidOperationException)
        {
            _invalid = true;
            _complete = true;
        }
    }
    internal void Anthropic(JsonElement frame)
    {
        if (_invalid) return;
        try
        {
        _replay.Anthropic(frame);
        string? type = Field(frame, "type");
        var index = Index(frame, -1);
        if (type == "content_block_start" && frame.TryGetProperty("content_block", out var block) && Field(block, "type") == "tool_use")
        {
            if (_calls.ContainsKey(index)) throw new InvalidDataException(AiLauncherToolBatch.Invalid);
            var call = Slot(index);
            call.Id = Field(block, "id") ?? "";
            Add(call.Name, Field(block, "name"));
            if (block.TryGetProperty("input", out var input)) call.Initial = input.Clone();
        }
        else if (type == "content_block_delta" && frame.TryGetProperty("delta", out var delta) && Field(delta, "type") == "input_json_delta")
        {
            if (_calls.TryGetValue(index, out var call))
            {
                if (call.Closed) throw new InvalidDataException(AiLauncherToolBatch.Invalid);
                Add(call.Arguments, Field(delta, "partial_json"));
            }
            // The provider may stream input to its own server-side search tool; the client does not execute it.
        }
        else if (type == "content_block_stop" && _calls.TryGetValue(index, out var ended)) ended.Closed = true;
        else if (type == "message_delta" && frame.TryGetProperty("delta", out var msg)
            && Field(msg, "stop_reason") == "tool_use") _complete = true;
        }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException or InvalidOperationException)
        {
            _invalid = true;
            _complete = true;
        }
    }
    internal void AnthropicMessage(JsonElement message)
    {
        if (_invalid) return;
        try
        {
        _replay.AnthropicMessage(message);
        if (!message.TryGetProperty("content", out var blocks) || blocks.ValueKind != JsonValueKind.Array) return;
        int index = 0;
        foreach (var block in blocks.EnumerateArray())
        {
            if (Field(block, "type") == "tool_use")
            {
                var call = Slot(index);
                call.Id = Field(block, "id") ?? "";
                Add(call.Name, Field(block, "name"));
                if (block.TryGetProperty("input", out var input)) call.Initial = input.Clone();
                call.Closed = true;
            }
            index++;
        }
        _complete = Field(message, "stop_reason") == "tool_use";
        }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException or InvalidOperationException)
        {
            _invalid = true;
            _complete = true;
        }
    }
    internal string Finish(string text, bool anthropic)
    {
        if (_invalid) return text + "\n" + AiLauncherToolBatch.Marker + "INVALID_NATIVE_TOOL_HEADER>>";
        if (!Any) return text;
        if (!_complete || text.Contains("<<XCL2_", StringComparison.Ordinal))
            return text + "\n" + AiLauncherToolBatch.Marker + "INVALID_NATIVE_TOOL_HEADER>>";
        try
        {
        var inputs = new List<JsonElement>();
        var replayCalls = new List<(string Id, string Name, JsonElement Input)>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var call in _calls.Values)
        {
            if (string.IsNullOrWhiteSpace(call.Id)
                || !ids.Add(call.Id) || anthropic && !call.Closed) throw new InvalidDataException(AiLauncherToolBatch.Invalid);
            JsonElement input = call.Initial;
            if (call.Arguments.Length > 0)
            {
                try { using var doc = JsonDocument.Parse(call.Arguments.ToString()); input = doc.RootElement.Clone(); }
                catch (JsonException) { throw new InvalidDataException(AiLauncherToolBatch.Invalid); }
            }
            if (input.ValueKind != JsonValueKind.Object) throw new InvalidDataException(AiLauncherToolBatch.Invalid);
            inputs.Add(AiToolboxProtocol.FromNative(call.Name.ToString(), input));
            replayCalls.Add((call.Id, call.Name.ToString(), input));
        }
        ReplayMessage = _replay.Complete(anthropic, replayCalls);
        return text + (string.IsNullOrWhiteSpace(text) ? "" : "\n") + AiLauncherToolBatch.Marker + JsonSerializer.Serialize(inputs) + ">>";
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException)
        {
            // Rejected at the whole-batch boundary; the model receives a repair diagnostic.
            // Never execute the other calls from an ambiguous or incomplete native batch.
            return text + "\n" + AiLauncherToolBatch.Marker + "INVALID_NATIVE_TOOL_ARGUMENTS>>";
        }
    }
}
