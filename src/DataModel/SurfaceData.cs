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
    private JsonNode _root = OwnSeed(seed);
    private bool _disposed;
    private bool _preparing;
    internal Action? BeforeWrite { get; set; }
    internal Func<Action<bool>?>? PrepareWrite { get; set; }
    internal Action? AfterWrite { get; set; }
    internal Action? RollbackWrite { get; set; }
    internal long Revision { get; private set; }
    internal int SubscriptionCount => _watchers.Count;

    private static JsonNode OwnSeed(JsonObject? seed)
    {
        VersionedEnvelope.CheckDepth(seed, 0);
        return seed?.DeepClone() ?? new JsonObject();
    }

    private static string[] Segments(string path)
    {
        if (!Protocol.JsonPointer.IsValid(path)) throw new FormatException("Invalid model pointer.");
        return path is "" or "/" ? [] : path[1..].Split('/').Select(s => JsonPointer.Unescape(s)).ToArray();
    }

    // TryParse accepts trailing NUL characters even with NumberStyles.None.
    private static int Index(string key) => (key.Length == 1 || !key.StartsWith('0')) &&
        !key.AsSpan().ContainsAnyExceptInRange('0', '9') &&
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
        internal (WatchLease Watch, JsonNode? Prior, bool Existed) Capture()
        {
            if (changed == null) return (this, null, false);
            var prior = Lookup(owner._root, segments, out var existed);
            return (this, prior, existed);
        }

        internal bool ShouldNotify(JsonNode? prior, bool existed, string[] written, bool valueChanged)
        {
            if (changed == null) return false;
            var current = Lookup(owner._root, segments, out var exists);
            // A live ancestor is the same object before and after a leaf edit.
            // Sparse array growth can also turn absent siblings into explicit nulls.
            return existed != exists || valueChanged && written.AsSpan().StartsWith(segments)
                || !ReferenceEquals(prior, current) && !JsonNode.DeepEquals(prior, current)
                || retryEqual?.Invoke() == true && segments.AsSpan().StartsWith(written);
        }

        internal void Notify()
        {
            if (owner._watchers.Contains(this)) changed?.Invoke();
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
        // A deletion never increases depth. Do not reject a no-op delete of a missing path.
        try
        {
            if (value != null) VersionedEnvelope.CheckDepth(value, path == "/" ? 0 : path.AsSpan().Count('/'));
        }
        catch (FormatException ex)
        {
            error = new(ex.Message);
            return false;
        }
        var segments = Segments(path);
        if (segments.FirstOrDefault(part => part is "__proto__" or "constructor" or "prototype") is { } reserved)
        {
            error = new($"Cannot set path containing {reserved}");
            return false;
        }

        var watchers = _watchers.Select(w => w.Capture()).ToArray();
        var expansions = new List<Action<bool>>();
        List<WatchLease>? notifications = null;
        if (!Replace(segments, value, out var undo, ref error)) return false;
        _preparing = true;
        Revision++;
        bool prepared = false;
        try
        {
            BeforeWrite?.Invoke();
            foreach (var snapshot in watchers)
                if (snapshot.Watch.Prepare?.Invoke() is { } finish) expansions.Add(finish);
            if (PrepareWrite?.Invoke() is { } recover) expansions.Add(recover);
            // A callback may perform another write. Decide which changes belong
            // to this write before any notifications can change the model.
            foreach (var (watch, prior, existed) in watchers)
                if (watch.ShouldNotify(prior, existed, segments, undo != null))
                    (notifications ??= []).Add(watch);
            prepared = true;
        }
        catch (FormatException) { return false; }
        finally
        {
            if (!prepared)
            {
                undo?.Invoke();
                Revision--;
                try { foreach (var finish in expansions) finish(false); }
                finally { _preparing = false; RollbackWrite?.Invoke(); }
            }
        }
        error = null;
        // Finish all row changes while nested writes are blocked. Binding
        // callbacks below may write again and need a fresh budget snapshot.
        try { foreach (var finish in expansions) finish(true); }
        finally { _preparing = false; AfterWrite?.Invoke(); }
        if (notifications != null)
            foreach (var watch in notifications) watch.Notify();
        return true;
    }

    // Attach a missing suffix in one step so rollback only restores the first changed slot.
    private bool Replace(string[] segments, JsonNode? value, out Action? undo, ref WriteError? error)
    {
        undo = null;
        if (segments.Length == 0)
        {
            var previous = _root;
            var next = value?.DeepClone() ?? new JsonObject();
            if (JsonNode.DeepEquals(previous, next)) return true;
            undo = () => _root = previous;
            _root = next;
            return true;
        }

        var parent = _root;
        for (int i = 0; i < segments.Length; i++)
        {
            var key = segments[i];
            bool last = i == segments.Length - 1;
            if (parent is JsonObject obj)
            {
                var exists = obj.TryGetPropertyValue(key, out var old, out var position);
                if (!last && old != null)
                {
                    parent = old;
                    continue;
                }
                if (value == null)
                {
                    if (!last || !exists) return true;
                    undo = () => obj.Insert(position, key, old);
                    obj.RemoveAt(position);
                    return true;
                }
                if (last && JsonNode.DeepEquals(old, value)) return true;
                if (!BuildSuffix(segments, i + 1, value, out var branch)) return false;
                undo = () => { if (exists) obj[key] = old; else obj.Remove(key); };
                obj[key] = branch;
                return true;
            }
            else if (parent is JsonArray list)
            {
                var index = Index(key);
                if (index < 0)
                {
                    error = new("non-numeric segment");
                    return false;
                }
                int count = list.Count;
                if (index >= count && value == null) return true;
                if (index >= count && index > Limits.MaxArrayIndex) return false;
                var old = index < count ? list[index] : null;
                if (!last && old != null)
                {
                    parent = old;
                    continue;
                }
                if (!last && value == null) return true;
                if (last && index < count && JsonNode.DeepEquals(old, value)) return true;
                if (!BuildSuffix(segments, i + 1, value, out var branch)) return false;
                undo = () =>
                {
                    if (index < count) list[index] = old;
                    else while (list.Count > count) list.RemoveAt(list.Count - 1);
                };
                while (list.Count <= index) list.Add(null);
                list[index] = branch;
                return true;
            }
            else return false;
        }
        return false;
    }

    private bool BuildSuffix(string[] segments, int start, JsonNode? value, out JsonNode? branch)
    {
        branch = null;
        for (int i = start; i < segments.Length; i++)
            if (Index(segments[i]) > Limits.MaxArrayIndex) return false;
        branch = value?.DeepClone();
        for (int i = segments.Length - 1; i >= start; i--)
        {
            var index = Index(segments[i]);
            if (index < 0) branch = new JsonObject { [segments[i]] = branch };
            else
            {
                var array = new JsonArray();
                while (array.Count < index) array.Add(null);
                array.Add(branch);
                branch = array;
            }
        }
        return true;
    }

    public void Dispose()
    {
        _disposed = true;
        _watchers.Clear();
        _root = new JsonObject();
    }
}
