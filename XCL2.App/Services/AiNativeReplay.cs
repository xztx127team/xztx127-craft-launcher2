using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace XCL2.App.Services;

/// <summary>Request-memory-only protocol state. Signatures and opaque blocks are returned
/// unchanged to their originating endpoint; never displayed, parsed as commands or saved to history.</summary>
internal sealed class AiNativeReplay
{
    private JsonObject _message = new() { ["role"] = "assistant", ["content"] = "" };
    private readonly SortedDictionary<int, JsonObject> _blocks = new();
    private readonly SortedDictionary<int, JsonObject> _details = new();
    private long _receivedChars;
    private readonly Dictionary<(JsonObject Target, string Field), StringBuilder> _fragments = new();

    private void Bound(JsonElement frame)
    {
        _receivedChars += frame.GetRawText().Length;
        if (_receivedChars > (long)AiResponseLimits.MaxGeneratedChars * 3 + AiLauncherToolBatch.MaxArgumentChars)
            throw new InvalidDataException("原生工具续接数据超过长度限制。");
    }

    internal void OpenAI(JsonElement value, bool streaming)
    {
        if (value.ValueKind != JsonValueKind.Object) return;
        Bound(value);
        if (!streaming)
        {
            _message = new() { ["role"] = "assistant", ["content"] = "" };
            _fragments.Clear();
            _details.Clear();
            foreach (var name in new[] { "content", "reasoning_content", "reasoning", "reasoning_details" })
                if (value.TryGetProperty(name, out var field)) _message[name] = JsonNode.Parse(field.GetRawText());
            return;
        }
        Append(_message, "content", AiCompletionContentParser.Parse(value, preserveWhitespace: true).Content);
        foreach (var name in new[] { "reasoning_content", "reasoning" })
            if (value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String)
                Append(_message, name, field.GetString() ?? "");
        if (!value.TryGetProperty("reasoning_details", out var details) || details.ValueKind != JsonValueKind.Array) return;
        foreach (var detail in details.EnumerateArray())
        {
            if (detail.ValueKind != JsonValueKind.Object) continue;
            int index = detail.TryGetProperty("index", out var ix) && ix.TryGetInt32(out var n) ? n : _details.Count;
            if (!_details.TryGetValue(index, out var item)) _details[index] = item = new();
            foreach (var field in detail.EnumerateObject())
            {
                if (field.Name is "text" or "summary" or "data" or "signature" && field.Value.ValueKind == JsonValueKind.String)
                    Append(item, field.Name, field.Value.GetString() ?? "");
                else item[field.Name] = JsonNode.Parse(field.Value.GetRawText());
            }
        }
    }

    internal void Anthropic(JsonElement frame)
    {
        Bound(frame);
        var type = frame.TryGetProperty("type", out var t) ? t.GetString() : null;
        if (!frame.TryGetProperty("index", out var ix) || !ix.TryGetInt32(out int index)) return;
        if (type == "content_block_start" && frame.TryGetProperty("content_block", out var block))
            _blocks[index] = JsonNode.Parse(block.GetRawText())!.AsObject();
        else if (type == "content_block_delta" && _blocks.TryGetValue(index, out var target)
            && frame.TryGetProperty("delta", out var delta))
        {
            foreach (var name in new[] { "text", "thinking", "signature" })
                if (delta.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                    Append(target, name, value.GetString() ?? "");
            // Tool input is reconstructed from the separately validated complete JSON arguments.
        }
    }

    internal void AnthropicMessage(JsonElement message)
    {
        Bound(message);
        if (!message.TryGetProperty("content", out var blocks) || blocks.ValueKind != JsonValueKind.Array) return;
        int index = 0;
        foreach (var block in blocks.EnumerateArray())
            _blocks[index++] = JsonNode.Parse(block.GetRawText())!.AsObject();
    }

    internal JsonElement Complete(bool anthropic, IReadOnlyList<(string Id, string Name, JsonElement Input)> calls)
    {
        foreach (var (key, value) in _fragments) key.Target[key.Field] = value.ToString();
        if (anthropic)
        {
            foreach (var block in _blocks.Values)
            {
                if (block["type"]?.GetValue<string>() != "tool_use") continue;
                var call = calls.First(c => c.Id == block["id"]?.GetValue<string>());
                block["input"] = JsonNode.Parse(call.Input.GetRawText());
            }
            return JsonSerializer.SerializeToElement(new { role = "assistant", content = _blocks.Values });
        }
        _message["tool_calls"] = JsonSerializer.SerializeToNode(calls.Select(c => new
        { id = c.Id, type = "function", function = new { name = c.Name, arguments = c.Input.GetRawText() } }));
        if (_details.Count > 0) _message["reasoning_details"] = JsonSerializer.SerializeToNode(_details.Values);
        return JsonSerializer.SerializeToElement(_message);
    }

    private void Append(JsonObject target, string field, string value)
    {
        if (value.Length == 0) return;
        var key = (target, field);
        if (!_fragments.TryGetValue(key, out var buffer))
            _fragments[key] = buffer = new StringBuilder(target[field]?.GetValue<string>() ?? "");
        buffer.Append(value);
    }
}
