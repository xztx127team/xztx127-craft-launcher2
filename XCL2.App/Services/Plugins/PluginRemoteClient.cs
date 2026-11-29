using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;

namespace XCL2.App.Services.Plugins;

/// <summary>Protocol-1 worker client. All host capabilities still pass through the parent's permission broker.</summary>
internal sealed class PluginRemoteClient : IDisposable
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };
    internal const int MaximumFrameBytes = 1024 * 1024;
    private readonly Stream _stream;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _writes = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pending = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Func<JsonElement, CancellationToken, ValueTask<object?>>> _callbacks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<JsonElement, CancellationToken, ValueTask>> _subscriptions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Queue<JsonElement>> _earlyEvents = new(StringComparer.Ordinal);
    private readonly object _subscriptionGate = new();
    private readonly Channel<(string Id, JsonElement Payload)> _events = Channel.CreateBounded<(string, JsonElement)>(
        new BoundedChannelOptions(256) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
    private readonly SemaphoreSlim _callbackSlots = new(8, 8);
    private Task _reader = Task.CompletedTask;
    private int _disposed;
    private long _nextRequest;
    private volatile bool _authenticated;
    internal string PluginId { get; private set; } = "";
    internal Version ApiVersion { get; private set; } = new(0, 0);
    internal Task Completion => _reader;
    internal CancellationToken Stopping => _stop.Token;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    private PluginRemoteClient(Stream stream) { _stream = stream; }

    internal static async Task<PluginRemoteClient> ConnectAsync(string pipeName, string sessionToken,
        CancellationToken cancellationToken = default, int? expectedServerPid = null)
    {
        if (string.IsNullOrWhiteSpace(pipeName) || pipeName.Length > 200 || pipeName.Contains('/') ||
            pipeName.Contains(':') || pipeName.Contains("..", StringComparison.Ordinal) ||
            pipeName.Any(char.IsControl) || pipeName.Count(c => c == '\\') > 1 ||
            pipeName.Contains('\\') && !pipeName.StartsWith("LOCAL\\", StringComparison.Ordinal))
            throw new InvalidDataException("插件通信管道名称无效。");
        if (sessionToken.Length != 64 || !sessionToken.All(Uri.IsHexDigit))
            throw new InvalidDataException("插件通信令牌无效。");
        var stream = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous,
            System.Security.Principal.TokenImpersonationLevel.Identification);
        PluginRemoteClient? client = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            await stream.ConnectAsync(timeout.Token).ConfigureAwait(false);
            if (expectedServerPid is { } pid)
            {
                if (!OperatingSystem.IsWindows() || pid <= 0 ||
                    !GetNamedPipeServerProcessId(stream.SafePipeHandle, out var actual) || actual != pid)
                    throw new PluginOperationException("InvalidHost", "插件宿主通信身份不匹配。");
            }
            client = new PluginRemoteClient(stream);
            client._reader = Task.Run(client.ReadLoopAsync);
            _ = Task.Run(client.EventLoopAsync);
            var hello = await client.RequestCoreAsync("hello", new { token = sessionToken }, timeout.Token, allowHandshake: true).ConfigureAwait(false);
            var pluginId = hello.GetProperty("pluginId").GetString();
            if (string.IsNullOrWhiteSpace(pluginId) || pluginId.Length > 256 ||
                !Version.TryParse(hello.GetProperty("apiVersion").GetString(), out var api))
                throw new PluginOperationException("HandshakeRejected", "宿主返回了无效的插件身份。");
            client.PluginId = pluginId;
            client.ApiVersion = api;
            client._authenticated = true;
            return client;
        }
        catch { if (client != null) client.Dispose(); else stream.Dispose(); throw; }
    }

    internal async Task<T> RequestAsync<T>(string method, object? arguments = null, CancellationToken cancellationToken = default)
    {
        var result = await RequestCoreAsync(method, arguments, cancellationToken).ConfigureAwait(false);
        return result.Deserialize<T>(Json)!;
    }

    internal T Request<T>(string method, object? arguments = null) => RequestAsync<T>(method, arguments).GetAwaiter().GetResult();

    private async Task<JsonElement> RequestCoreAsync(string method, object? arguments, CancellationToken cancellationToken,
        bool allowHandshake = false)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (!_authenticated && !allowHandshake) throw new PluginOperationException("HandshakeRequired", "插件通信尚未完成验证。");
        if (string.IsNullOrWhiteSpace(method) || method.Length > 128 || method.Any(char.IsControl))
            throw new ArgumentException("无效的插件请求名称。", nameof(method));
        if (_pending.Count >= 128) throw new PluginOperationException("Busy", "插件未完成的请求过多。");
        var id = "worker-" + Interlocked.Increment(ref _nextRequest).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(id, completion)) throw new InvalidOperationException("重复的请求标识。");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
        linked.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            await WriteAsync(new { protocol = 1, kind = "request", id, method, @params = arguments ?? new { } }, linked.Token).ConfigureAwait(false);
            return await completion.Task.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && _stop.IsCancellationRequested)
        { throw new PluginOperationException("HostDisconnected", "插件宿主通信已结束。"); }
        finally { _pending.TryRemove(id, out _); }
    }

    internal string RegisterCallback(Func<JsonElement, CancellationToken, ValueTask<object?>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (_callbacks.Count >= 4096) throw new PluginOperationException("LimitExceeded", "插件回调数量过多。");
        var id = Guid.NewGuid().ToString("N");
        _callbacks[id] = handler;
        return id;
    }
    internal void RemoveCallback(string callbackId) => _callbacks.TryRemove(callbackId, out _);

    internal IDisposable RegisterRemote(string method, object? arguments = null, params string[] callbackIds)
    {
        try
        {
            var result = Request<JsonElement>(method, arguments);
            var id = RegistrationId(result);
            return new RemoteRegistration(() =>
            {
                foreach (var callback in callbackIds) RemoveCallback(callback);
                RemoveRegistration(id);
            });
        }
        catch { foreach (var callback in callbackIds) RemoveCallback(callback); throw; }
    }

    internal IDisposable Subscribe<T>(string method, object? arguments, Func<T, CancellationToken, ValueTask> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var id = RegistrationId(Request<JsonElement>(method, arguments));
        lock (_subscriptionGate)
        {
            _subscriptions[id] = (payload, ct) => callback(payload.Deserialize<T>(Json)!, ct);
            // Ready events may arrive before the subscribe response. Retain a bounded
            // prefix until the response tells us the server-assigned registration ID.
            if (_earlyEvents.Remove(id, out var early))
                foreach (var payload in early) _events.Writer.TryWrite((id, payload));
        }
        return new RemoteRegistration(() =>
        {
            lock (_subscriptionGate) { _subscriptions.Remove(id); _earlyEvents.Remove(id); }
            RemoveRegistration(id);
        });
    }

    private static string RegistrationId(JsonElement result)
    {
        var id = result.GetProperty("registrationId").GetString();
        if (string.IsNullOrWhiteSpace(id) || id.Length > 128) throw new InvalidDataException("宿主返回了无效的注册标识。");
        return id;
    }

    private void RemoveRegistration(string id)
    {
        if (_stop.IsCancellationRequested) return;
        _ = Task.Run(async () => { try { await RequestAsync<bool>("registrations.remove", new { registrationId = id }).ConfigureAwait(false); } catch { } });
    }

    private async Task ReadLoopAsync()
    {
        Exception failure = new PluginOperationException("HostDisconnected", "插件宿主通信已结束。");
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                using var document = await ReadFrameAsync(_stream, _stop.Token).ConfigureAwait(false);
                var message = document.RootElement;
                if (message.GetProperty("protocol").GetInt32() != 1) throw new InvalidDataException("插件通信协议版本不匹配。");
                switch (message.GetProperty("kind").GetString())
                {
                    case "response":
                        var id = message.GetProperty("id").GetString() ?? "";
                        if (_pending.TryRemove(id, out var pending))
                        {
                            if (message.TryGetProperty("error", out var error))
                            {
                                var code = error.TryGetProperty("code", out var c) ? c.GetString() : null;
                                var text = error.TryGetProperty("message", out var m) ? m.GetString() : null;
                                pending.TrySetException(new PluginOperationException(Limit(code, 128, "RequestFailed"), Limit(text, 4000, "宿主请求失败。")));
                            }
                            else pending.TrySetResult(message.GetProperty("result").Clone());
                        }
                        break; // A timed-out request may still receive its final response; never retry it automatically.
                    case "event":
                        if (!_authenticated) throw new InvalidDataException("握手前收到插件事件。");
                        var subscription = message.GetProperty("subscriptionId").GetString() ?? "";
                        if (subscription.Length is 0 or > 128) throw new InvalidDataException("无效的事件订阅标识。");
                        _events.Writer.TryWrite((subscription, message.GetProperty("payload").Clone()));
                        break;
                    case "request":
                        if (!_authenticated || message.GetProperty("method").GetString() != "callbacks.invoke")
                            throw new InvalidDataException("无效的宿主回调请求。");
                        var copy = message.Clone();
                        _ = Task.Run(() => DispatchCallbackAsync(copy));
                        break;
                    default: throw new InvalidDataException("未知的插件通信消息类型。");
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { failure = new PluginOperationException("HostDisconnected", "插件通信中断：" + error.GetType().Name); }
        finally
        {
            try { _stop.Cancel(); } catch { }
            _events.Writer.TryComplete();
            foreach (var item in _pending) if (_pending.TryRemove(item.Key, out var pending)) pending.TrySetException(failure);
            try { _stream.Dispose(); } catch { }
        }
    }

    private async Task EventLoopAsync()
    {
        try
        {
            await foreach (var item in _events.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            {
                Func<JsonElement, CancellationToken, ValueTask>? callback;
                lock (_subscriptionGate)
                {
                    if (!_subscriptions.TryGetValue(item.Id, out callback))
                    {
                        if (!_earlyEvents.TryGetValue(item.Id, out var queue))
                        {
                            if (_earlyEvents.Count >= 64) _earlyEvents.Remove(_earlyEvents.Keys.First());
                            _earlyEvents[item.Id] = queue = new Queue<JsonElement>();
                        }
                        if (queue.Count >= 8) queue.Dequeue();
                        queue.Enqueue(item.Payload);
                    }
                }
                if (callback == null) continue;
                try { await callback(item.Payload, _stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch { /* One plugin notification failure does not kill the IPC read loop. */ }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task DispatchCallbackAsync(JsonElement message)
    {
        var id = message.GetProperty("id").GetString() ?? "";
        if (id.Length is 0 or > 128) { Dispose(); return; }
        var acquired = false;
        try
        {
            acquired = await _callbackSlots.WaitAsync(0, _stop.Token).ConfigureAwait(false);
            if (!acquired) throw new PluginOperationException("Busy", "插件同时执行的回调过多。");
            var arguments = message.GetProperty("params");
            var callbackId = arguments.GetProperty("callbackId").GetString() ?? "";
            if (!_callbacks.TryGetValue(callbackId, out var callback)) throw new PluginOperationException("UnknownCallback", "插件回调已经注销。");
            var result = await callback(arguments.GetProperty("payload").Clone(), _stop.Token).ConfigureAwait(false);
            await WriteAsync(new { protocol = 1, kind = "response", id, result }, _stop.Token).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            if (!_stop.IsCancellationRequested)
                try
                {
                    await WriteAsync(new { protocol = 1, kind = "response", id, error = new
                    { code = error is PluginOperationException operation ? operation.Code : "CallbackFailed", message = "插件回调未完成。" } }, _stop.Token).ConfigureAwait(false);
                }
                catch { }
        }
        finally { if (acquired) _callbackSlots.Release(); }
    }

    internal static async Task<JsonDocument> ReadFrameAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[4]; await stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <= 0 or > MaximumFrameBytes) throw new InvalidDataException("插件通信帧超过 1 MiB。");
        var data = new byte[length]; await stream.ReadExactlyAsync(data, ct).ConfigureAwait(false);
        return JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 32 });
    }

    private async Task WriteAsync(object message, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        if (bytes.Length > MaximumFrameBytes) throw new InvalidDataException("插件通信帧超过 1 MiB。");
        var header = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        await _writes.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(header, ct).ConfigureAwait(false);
            await _stream.WriteAsync(bytes, ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally { _writes.Release(); }
    }
    private static string Limit(string? value, int length, string fallback) => string.IsNullOrEmpty(value) ? fallback : value[..Math.Min(value.Length, length)];
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel(); _stream.Dispose(); _events.Writer.TryComplete();
        _callbacks.Clear();
        lock (_subscriptionGate) { _subscriptions.Clear(); _earlyEvents.Clear(); }
        // Pending I/O still observes these synchronization objects; do not dispose them underneath continuations.
    }
    private sealed class RemoteRegistration(Action remove) : IDisposable
    {
        private Action? _remove = remove;
        public void Dispose() => Interlocked.Exchange(ref _remove, null)?.Invoke();
    }
}
