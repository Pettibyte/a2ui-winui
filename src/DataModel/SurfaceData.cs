// Per-surface 1.0 model. A mount owns the lease returned by Watch and releases it on detach.
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Hosting;
using System.Globalization;
using System.Text.Json.Nodes;

namespace A2UI.WinUI.DataModel;

/// <summary>Absolute model location and innermost template index of one mounted instance.</summary>
internal readonly record struct BindingScope(string BasePath, int? Index = null)
{
    internal string Resolve(string path)
    {
        if (path.StartsWith('/')) return path;
        if (path is "" or ".") return BasePath;
        return BasePath == "/" ? "/" + path : BasePath + "/" + path;
    }

    internal BindingScope Item(string path, int index) => new(
        new BindingScope(Resolve(path)).Resolve(index.ToString(CultureInfo.InvariantCulture)), index);
}

/// <summary>UI-thread JSON state with replacement semantics. Never aliases caller-owned JSON.</summary>
internal sealed class SurfaceData(JsonObject? seed, RendererLimits? limits = null) : IDisposable
{
    internal RendererLimits Limits { get; } = limits ?? new RendererLimits();
    private readonly HashSet<WatchLease> _watchers = [];
    private JsonNode _root = seed?.DeepClone() ?? new JsonObject();
    private bool _disposed;
    private bool _preparing;
    internal Func<JsonNode, bool>? Admit { get; set; }
    internal Action? BeforeWrite { get; set; }
    internal Action? AfterWrite { get; set; }
    internal Action? RollbackWrite { get; set; }
    internal long Revision { get; private set; }
    internal int SubscriptionCount => _watchers.Count;

    private static string[] Segments(string path)
    {
        if (!Protocol.JsonPointer.IsValid(path)) throw new FormatException("Invalid model pointer.");
        return path is "" or "/" ? [] : path[1..].Split('/').Select(s => JsonPointer.Unescape(s)).ToArray();
    }

    private static int Index(string key) => (key.Length == 1 || !key.StartsWith('0')) &&
        int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : -1;

    private static JsonNode? Lookup(JsonNode? node, string[] segments) => Lookup(node, segments, out _);

    private static JsonNode? Lookup(JsonNode? node, string[] segments, out bool found)
    {
        found = false;
        foreach (var key in segments)
        {
            if (node is JsonObject obj)
            {
                if (!obj.TryGetPropertyValue(key, out node)) return null;
            }
            else if (node is JsonArray array && Index(key) is var index && index >= 0 && index < array.Count)
                node = array[index];
            else return null;
        }
        found = true;
        return node;
    }

    internal static int ListCount(JsonNode model, string path) =>
        Lookup(model, Segments(path)) is JsonArray items ? items.Count : 0;
    internal int ListCount(string path) => ListCount(_root, path);
    internal JsonNode? Read(string path) => Read(path, out _);
    internal JsonNode? Read(string path, out bool found)
    {
        found = false;
        return _disposed ? null : Lookup(_root, Segments(path), out found)?.DeepClone();
    }

    internal IDisposable Watch(string path, Action changed, Func<bool>? retryEqual = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var watch = new WatchLease(this, Segments(path), changed, retryEqual);
        _watchers.Add(watch);
        return watch;
    }

    // Build new rows against the candidate model before notifying any live bindings.
    // Rejected rows never activate, so they cannot start a host call.
    internal IDisposable WatchExpansion(string path, Func<Action<bool>?> prepare)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var watch = new WatchLease(this, Segments(path), null, null) { Prepare = prepare };
        _watchers.Add(watch);
        return watch;
    }

    private sealed class WatchLease(SurfaceData owner, string[] segments, Action? changed, Func<bool>? retryEqual) : IDisposable
    {
        internal Func<Action<bool>?>? Prepare { get; init; }
        internal void Notify(JsonNode before, JsonNode after, string[] written)
        {
            if (changed == null || !owner._watchers.Contains(this)) return;
            var prior = Lookup(before, segments, out var existed);
            var current = Lookup(after, segments, out var exists);
            if (existed != exists || !JsonNode.DeepEquals(prior, current)
                || retryEqual?.Invoke() == true && segments.AsSpan().StartsWith(written))
                changed();
        }
        public void Dispose() => owner._watchers.Remove(this);
    }

    internal sealed record WriteError(string Message)
    {
        internal string Category => "DataError";
    }

    internal bool Write(string path, JsonNode? value) => Write(path, value, out _);

    internal bool Write(string path, JsonNode? value, out WriteError? error)
    {
        error = new("Cannot set path");
        if (_disposed || _preparing || !Protocol.JsonPointer.IsValid(path)) return false;
        var segments = Segments(path);
        if (segments.FirstOrDefault(part => part is "__proto__" or "constructor" or "prototype") is { } reserved)
        {
            error = new($"Cannot set path containing {reserved}");
            return false;
        }
        var next = segments.Length == 0 ? value?.DeepClone() ?? new JsonObject() : _root.DeepClone();
        if (segments.Length != 0 && !Replace(next, segments, value, Limits.MaxArrayIndex, ref error)) return false;
        if (Admit != null && !Admit(next)) return false;
        var transactionStarted = false;
        var transactionRolledBack = false;
        void Rollback()
        {
            if (!transactionStarted || transactionRolledBack) return;
            transactionRolledBack = true;
            RollbackWrite?.Invoke();
        }
        BeforeWrite?.Invoke();
        transactionStarted = true;
        var before = _root;
        var watchers = _watchers.ToArray();
        var expansions = new List<Action<bool>>();
        _preparing = true;
        _root = next;
        Revision++;
        bool prepared = false;
        try
        {
            foreach (var watcher in watchers)
                if (watcher.Prepare?.Invoke() is { } finish) expansions.Add(finish);
            prepared = true;
        }
        catch (FormatException) { Rollback(); return false; }
        finally
        {
            _preparing = false;
            if (!prepared)
            {
                _root = before;
                Revision--;
                foreach (var finish in expansions) finish(false);
                Rollback();
            }
        }
        error = null;
        foreach (var finish in expansions) finish(true);
        foreach (var watcher in watchers) watcher.Notify(before, next, segments);
        AfterWrite?.Invoke();
        transactionStarted = false;
        return true;
    }

    private static bool Replace(JsonNode parent, string[] segments, JsonNode? value, int maxArrayIndex, ref WriteError? error)
    {
        for (int i = 0; i < segments.Length; i++)
        {
            var key = segments[i];
            bool last = i == segments.Length - 1;
            if (parent is JsonObject obj)
            {
                if (last)
                {
                    if (value is null) obj.Remove(key);
                    else obj[key] = value.DeepClone();
                    return true;
                }
                if (obj[key] is null && value is null) return true;
                parent = obj[key] ??= Index(segments[i + 1]) >= 0 ? new JsonArray() : new JsonObject();
            }
            else if (parent is JsonArray list)
            {
                var index = Index(key);
                if (index < 0)
                {
                    error = new("non-numeric segment");
                    return false;
                }
                if (index >= list.Count)
                {
                    if (value is null) return true;
                    if (index > maxArrayIndex) return false;
                    while (list.Count <= index) list.Add(null);
                }
                if (last)
                {
                    // Deleting an array element preserves the pointers of its siblings.
                    list[index] = value?.DeepClone();
                    return true;
                }
                if (list[index] is null && value is null) return true;
                parent = list[index] ??= Index(segments[i + 1]) >= 0 ? new JsonArray() : new JsonObject();
            }
            else return false;
        }
        return false;
    }

    public void Dispose()
    {
        _disposed = true;
        Admit = null;
        _watchers.Clear();
        _root = new JsonObject();
    }
}
