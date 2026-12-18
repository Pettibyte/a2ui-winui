// UI-thread, surface-generation-local request sharing. PropertyBinding uses ResolveAsync;
// imperative actions always call VersionOneSession directly, even with identical arguments.
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace A2UI.WinUI.Hosting;

/// <summary>Coalesce live reads. Only completed successful answers enter the bounded cache.</summary>
internal sealed class ReactiveCalls : IDisposable
{
    private sealed class Pending(CancellationTokenSource source, Task<CallResult> task)
    {
        internal readonly CancellationTokenSource Source = source;
        internal readonly Task<CallResult> Task = task;
        internal int Readers;
    }

    private const int MaxEntries = 128;
    private const int MaxBytes = 1024 * 1024;
    private readonly Dictionary<string, Pending> _pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonNode?> _answers = new(StringComparer.Ordinal);
    private readonly Queue<(string Key, int Size)> _order = new();
    private int _bytes;
    private bool _disposed;

    internal static string Key(JsonObject call)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new() { MaxDepth = 64 })) Write(writer, call);
        if (buffer.Length > MaxBytes) throw new FormatException("Function arguments too large.");
        return Convert.ToHexString(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));

        static void Write(Utf8JsonWriter writer, JsonNode? node)
        {
            switch (node)
            {
                case JsonObject obj:
                    writer.WriteStartObject();
                    foreach (var pair in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                    {
                        writer.WritePropertyName(pair.Key);
                        Write(writer, pair.Value);
                    }
                    writer.WriteEndObject();
                    break;
                case JsonArray array:
                    writer.WriteStartArray();
                    foreach (var item in array) Write(writer, item);
                    writer.WriteEndArray();
                    break;
                case null: writer.WriteNullValue(); break;
                default: node.WriteTo(writer); break;
            }
        }
    }

    internal async ValueTask<CallResult> ResolveAsync(VersionOneSession session, SurfaceContext surface,
        JsonObject call, string key, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (_disposed) throw new OperationCanceledException();
        if (_answers.TryGetValue(key, out var answer)) return new(answer?.DeepClone());
        if (!_pending.TryGetValue(key, out var entry))
        {
            var lifetime = new CancellationTokenSource();
            entry = new(lifetime, session.CallAgentAsync(surface, call, lifetime.Token));
            _pending.Add(key, entry);
        }
        entry.Readers++;
        try
        {
            var result = await entry.Task.WaitAsync(cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (!_pending.TryGetValue(key, out var live) || live != entry) throw new OperationCanceledException();
            if (result.Error == null && !_answers.ContainsKey(key)) Remember(key, result.Value);
            return result with { Value = result.Value?.DeepClone() };
        }
        finally
        {
            if (--entry.Readers == 0)
            {
                if (_pending.TryGetValue(key, out var live) && live == entry) _pending.Remove(key);
                entry.Source.Cancel();
                entry.Source.Dispose();
            }
        }
    }

    private void Remember(string key, JsonNode? value)
    {
        int size = value == null ? 4 : JsonSerializer.SerializeToUtf8Bytes(value).Length;
        if (size > MaxBytes) return;
        while (_order.Count >= MaxEntries || _bytes + size > MaxBytes)
        {
            var evicted = _order.Dequeue();
            _answers.Remove(evicted.Key);
            _bytes -= evicted.Size;
        }
        _order.Enqueue((key, size));
        _answers.Add(key, value?.DeepClone());
        _bytes += size;
    }

    internal void CancelPending()
    {
        var pending = _pending.Values.ToArray();
        _pending.Clear();
        foreach (var entry in pending) entry.Source.Cancel();
    }

    public void Dispose()
    {
        _disposed = true;
        CancelPending();
        _answers.Clear();
        _order.Clear();
        _bytes = 0;
    }
}
