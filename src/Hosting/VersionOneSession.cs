// One connection, no replay. The UI router dispatches requests and responses in wire order.
// CallAgentAsync completes only from a matching response, cancellation, timeout or local rejection.
using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Expressions;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;

namespace A2UI.WinUI.Hosting;

/// <summary>Identity is the instance, not the reusable surface ID.</summary>
internal sealed class SurfaceContext(string id, string? catalog, SurfaceData data, bool sync) : IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    internal ReactiveCalls Reactive { get; } = new();
    internal string Id { get; } = id;
    internal string? Catalog { get; } = catalog;
    internal SurfaceData Data { get; } = data;
    internal bool Sync { get; } = sync;
    internal CancellationToken Token => _lifetime.Token;
    public void Dispose()
    {
        Reactive.Dispose();
        VersionOneSession.EndLifetime(_lifetime);
        Data.Dispose();
    }
}

internal sealed record CallResult(JsonNode? Value, string? Error = null, string? Id = null, string? Detail = null)
{
    internal bool LocallyCancelled => Error == "CANCELLED" && Id == null;
}
internal sealed class AgentCallException(CallResult result) : Exception("Agent evaluation failed.")
{
    internal CallResult Result { get; } = result;
}

/// <summary>Only host-registered operations can execute. Metadata never comes from a wire payload.</summary>
internal sealed record RendererFunction(Func<JsonObject, bool> Valid,
    Func<JsonObject, CancellationToken, ValueTask<JsonNode?>> Execute, bool AgentAllowed = false,
    bool RequiresActivation = false);

/// <summary>Bounded volatile call state. Peer callbacks and surface reads run on the UI thread.</summary>
internal sealed class VersionOneSession : IDisposable
{
    private const int MaxSessionRequests = 16384;
    private readonly VersionOneHost _host;
    private readonly Func<Action, bool> _post;
    private readonly Func<IEnumerable<SurfaceContext>> _surfaces;
    private CancellationTokenSource _generation = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<CallResult>> _pending = new(StringComparer.Ordinal);
    private readonly HashSet<string> _assigned = new(StringComparer.Ordinal);
    private readonly HashSet<string> _received = new(StringComparer.Ordinal);
    private readonly Dictionary<(string, string), RendererFunction> _handlers = [];
    private readonly SemaphoreSlim _capacity;
    private bool _disposed;
    internal VersionOneHost Host => _host;
    internal void Post(Action run)
    {
        if (!_post(run)) Interlocked.Increment(ref _droppedReplies);
    }
    internal int PendingCount => _pending.Count;
    internal bool IsPending(string id) => _pending.ContainsKey(id);

    internal VersionOneSession(VersionOneHost host, Func<Action, bool> post, Func<IEnumerable<SurfaceContext>> surfaces)
    {
        if (host.CallLimit is < 1 or > 1024 || host.CallTimeout <= TimeSpan.Zero || host.CallTimeout > TimeSpan.FromHours(1))
            throw new ArgumentOutOfRangeException(nameof(host));
        _host = host;
        _post = post;
        _surfaces = surfaces;
        _capacity = new(host.CallLimit, host.CallLimit);
    }

    internal void Register(string catalog, string name, RendererFunction handler)
    {
        if (!ExpressionTemplate.Identifier(name) || catalog == PureFunctions.Basic && name is "openUrl" or "regex" or "formatString")
            throw new ArgumentException("Invalid or reserved name.", nameof(name));
        _handlers.Add((catalog, name), handler);
    }

    internal bool CanSync(string id) => _host.Peer != null && _host.AllowDisclosure != null && _host.AllowModelSync?.Invoke(id) == true;

    internal JsonObject? ModelFor(string version)
    {
        if (version != "1.0" || _disposed) return null;
        var models = new JsonObject();
        foreach (var surface in _surfaces().Where(s => s.Sync))
        {
            if (!CanSync(surface.Id) || surface.Data.Read("/") is not JsonObject snapshot)
                throw new InvalidOperationException("Model synchronization denied.");
            models.Add(surface.Id, snapshot);
        }
        return models.Count == 0 ? null : new JsonObject { ["version"] = version, ["surfaces"] = models };
    }

    internal bool Send(string operation, JsonObject body)
    {
        if (_disposed || _host.Peer == null || _host.AllowDisclosure == null) return false;
        try
        {
            var model = ModelFor("1.0");
            JsonObject? metadata = model == null ? null : new JsonObject { ["a2uiRendererDataModel"] = model };
            var message = new JsonObject { ["version"] = "1.0", [operation] = body.DeepClone() };
            if (message.ToJsonString().Length + (metadata?.ToJsonString().Length ?? 0) > A2UIMessageParser.MaxLineLength) return false;
            return _host.AllowDisclosure(message.DeepClone().AsObject(), metadata?.DeepClone().AsObject()) &&
                !_disposed && _host.Peer.TrySend(message, metadata);
        }
        catch (Exception) { return false; } // No payloads or host exception strings in diagnostics.
    }

    // Local evaluation details may include untrusted peer text. Never forward it to
    // logs, telemetry, transport, or a different session.
    internal event Action<string, string>? EvaluationFailed;
    internal void LocalError(string code, string detail) => EvaluationFailed?.Invoke(code, detail);

    internal void ReportFailure(string surfaceId, CallResult result)
    {
        if (result.LocallyCancelled) return;
        LocalError("EXPRESSION_ERROR", result.Detail ?? "Function evaluation failed.");
        if (result.Id == null) Report(surfaceId, "EXPRESSION_ERROR");
        else Send("error", new JsonObject
        {
            ["functionCallId"] = result.Id, ["code"] = "EXPRESSION_ERROR", ["message"] = "Function evaluation failed.",
        });
    }

    internal void Report(string surfaceId, string code, string? detail = null, string? path = null)
    {
        var error = new JsonObject { ["surfaceId"] = surfaceId, ["code"] = code, ["message"] = detail ?? "Surface operation rejected." };
        if (code is "VALIDATION_FAILED" or "UNALLOWED_CHILD" or "UNALLOWED_PARENT") error["path"] = path ?? "/";
        Send("error", error);
    }

    internal async ValueTask<JsonNode?> ResolveAgentAsync(SurfaceContext surface, JsonObject call, CancellationToken cancellation)
    {
        var result = await CallAgentAsync(surface, call, cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (result.LocallyCancelled) throw new OperationCanceledException();
        if (result.Error != null) throw new AgentCallException(result with { Detail = result.Detail ?? call["@call"]?.GetValue<string>() });
        return result.Value;
    }

    internal async Task<CallResult> CallAgentAsync(SurfaceContext surface, JsonObject call, CancellationToken cancellation,
        string? assignedId = null)
    {
        if (_disposed) return new(null, "DISPOSED");
        if (cancellation.IsCancellationRequested || !_surfaces().Contains(surface)) return new(null, "CANCELLED");
        if (_host.Peer == null) return new(null, "NO_LISTENER");
        // Explicit host IDs are single use across reset. Reserve the generated ID
        // namespace so a late generated response cannot settle an assigned call.
        if (assignedId != null)
        {
            if (assignedId.Length is 0 or > 256 || Guid.TryParseExact(assignedId, "N", out _))
                return new(null, "INVALID_FUNCTION_CALL");
            if (_assigned.Count >= MaxSessionRequests) return new(null, "CALL_LIMIT");
            if (!_assigned.Add(assignedId)) return new(null, "DUPLICATE");
        }
        if (!_capacity.Wait(0)) return new(null, "CALL_LIMIT");
        var id = assignedId ?? Guid.NewGuid().ToString("N");
        var completion = new TaskCompletionSource<CallResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_generation.Token, surface.Token, cancellation);
        try
        {
            if (!_pending.TryAdd(id, completion)) return new(null, "DUPLICATE_CALL_ID");
            if (!Send("callAgentFunction", new JsonObject
                { ["functionCallId"] = id, ["surfaceId"] = surface.Id, ["callFunction"] = call.DeepClone() }))
                return new(null, "NOT_SENT");
            return await completion.Task.WaitAsync(_host.CallTimeout, _host.Clock, lifetime.Token);
        }
        catch (TimeoutException) { return new(null, "TIMEOUT", id); }
        catch (OperationCanceledException) { return new(null, "CANCELLED"); }
        finally
        {
            _pending.TryRemove(new KeyValuePair<string, TaskCompletionSource<CallResult>>(id, completion));
            _capacity.Release();
        }
    }

    internal void Accept(JsonObject response)
    {
        var id = response["functionCallId"]!.GetValue<string>();
        if (_pending.TryGetValue(id, out var completion))
            completion.TrySetResult(new(response["value"]?.DeepClone(), response["error"]?["code"]?.GetValue<string>(), id, response["error"]?["message"]?.GetValue<string>()));
    }

    internal void Dispatch(JsonObject request, PureFunctions functions, NativeCatalog? catalogs = null)
    {
        if (_disposed || _host.Peer == null || _host.AllowDisclosure == null) return;
        var id = request["functionCallId"]!.GetValue<string>();
        if (_received.Contains(id)) return; // A duplicate must never initiate another effect.
        if (_received.Count >= MaxSessionRequests || id.Length > 256) { Reply(id, null, "INVALID_FUNCTION_CALL"); return; }
        _received.Add(id);
        var surfaceId = request["surfaceId"]?.GetValue<string>();
        var surface = surfaceId == null ? null : _surfaces().SingleOrDefault(s => s.Id == surfaceId);
        var call = request["callFunction"]!.AsObject();
        var key = (call["catalogId"]!.GetValue<string>(), call["@call"]!.GetValue<string>());
        string? denial = null;
        _handlers.TryGetValue(key, out var function);
        if (surfaceId != null && surface == null) denial = "Surface not found: " + Identifier.Diagnostic(surfaceId);
        else if (catalogs?.ProtocolOf(key.Item1) is string version && version != "1.0")
            denial = "Catalog protocol version does not match message protocol version.";
        else if (function == null)
            denial = catalogs?.Contains(key.Item1) == true || _handlers.Keys.Any(k => k.Item1 == key.Item1)
                ? "Function not found: " + Identifier.Diagnostic(key.Item2)
                : "Catalog not found: " + Identifier.Diagnostic(key.Item1);
        else if (!function.AgentAllowed) denial = CallBoundary.Denied(key.Item2, true).Message;
        else if (function.RequiresActivation) denial = CallBoundary.Activation(key.Item2).Message;
        if (denial != null || !_capacity.Wait(0))
        {
            Reply(id, null, "INVALID_FUNCTION_CALL", denial);
            return;
        }
        _ = ExecuteAsync(id, surface, function!, call, functions);
    }

    private async Task ExecuteAsync(string id, SurfaceContext? surface, RendererFunction function, JsonObject call, PureFunctions functions)
    {
        var generation = _generation.Token;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(generation, surface?.Token ?? default);
        var authority = lifetime.Token;
        var execution = CancellationTokenSource.CreateLinkedTokenSource(authority);
        Task<JsonNode?>? operation = null;
        Task cancellation = Task.CompletedTask;
        string? error = null, detail = null;
        JsonNode? value = null;
        try
        {
            // Resolve synchronously before yielding so later envelopes cannot change the argument snapshot.
            using var isolated = surface == null ? new SurfaceData(null) : null;
            var evaluation = new Evaluation(surface?.Data ?? isolated!, new("/"), surface?.Catalog, functions, agent: true);
            var resolved = evaluation.Arguments(call["args"] as JsonObject ?? new());
            if (!function.Valid(resolved))
            {
                error = "INVALID_FUNCTION_CALL";
                detail = "Invalid function arguments.";
            }
            else if (functions.IsTemplate((string)call["catalogId"]!, (string)call["@call"]!))
            {
                value = evaluation.Expand((string)call["catalogId"]!, (string)call["@call"]!, resolved);
            }
            else
            {
                operation = function.Execute(resolved, execution.Token).AsTask();
                value = (await operation.WaitAsync(_host.CallTimeout, _host.Clock, authority).ConfigureAwait(false))?.DeepClone();
            }
        }
        catch (CallBoundary fault) { error = "INVALID_FUNCTION_CALL"; detail = fault.Message; }
        catch (FormatException ex) when (ex.Message.StartsWith("@index function", StringComparison.Ordinal))
        {
            error = "EXECUTION_ERROR";
            detail = "Invalid @index scope.";
        }
        catch (FormatException) { error = "INVALID_FUNCTION_CALL"; }
        catch (TimeoutException)
        {
            error = "EXECUTION_ERROR";
            // Cancellation is a request, not evidence that the handler stopped.
            cancellation = execution.CancelAsync();
        }
        catch (Exception) { error = "EXECUTION_ERROR"; }
        finally { _ = ReleaseWhenStoppedAsync(operation, execution, cancellation); }
        if (authority.IsCancellationRequested) return;
        if (!_post(() =>
        {
            if (!_disposed && !generation.IsCancellationRequested && (surface == null || _surfaces().Contains(surface)))
                Reply(id, value, error, detail);
        })) Interlocked.Increment(ref _droppedReplies);
    }

    private async Task ReleaseWhenStoppedAsync(Task? operation, CancellationTokenSource execution, Task cancellation)
    {
        try
        {
            await Task.WhenAll(operation ?? Task.CompletedTask, cancellation).ConfigureAwait(false);
        }
        catch (Exception) { /* Response already determined. Observe late failures without exposing host data. */ }
        finally
        {
            execution.Dispose();
            _capacity.Release();
        }
    }

    private int _droppedReplies;
    internal int DroppedReplies => Volatile.Read(ref _droppedReplies);

    private void Reply(string id, JsonNode? value, string? code, string? detail = null)
    {
        var response = new JsonObject { ["functionCallId"] = id };
        if (code == null) response["value"] = value;
        else response["error"] = new JsonObject { ["code"] = code, ["message"] = detail ?? (code == "EXECUTION_ERROR"
            ? "An error occurred during function execution." : "Function call rejected.") };
        if (!Send("rendererFunctionResponse", response)) Interlocked.Increment(ref _droppedReplies);
    }

    internal void Reset()
    {
        if (_disposed) return;
        var old = _generation;
        _generation = new();
        EndLifetime(old);
    }

    // Linked tokens run host callbacks synchronously. Cancel invokes all callbacks before
    // aggregating errors. A host failure must not retain the old generation or its views.
    internal static void EndLifetime(CancellationTokenSource lifetime)
    {
        try { lifetime.Cancel(); }
        catch (AggregateException) { /* Host exceptions may contain private data. */ }
        finally { lifetime.Dispose(); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        EndLifetime(_generation);
        _received.Clear();
        _assigned.Clear();
    }
}
