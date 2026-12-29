// One connection, no replay. The UI router dispatches requests and responses in wire order.
// CallAgentAsync completes only from a matching response, cancellation, timeout or local rejection.
using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Expressions;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;

namespace A2UI.WinUI.Hosting;

/// <summary>UI-thread local state, separate from normalized definitions and outbound envelopes.</summary>
internal sealed class LocalMetadata(JsonObject? initial)
{
    internal JsonObject? Value { get; private set; } = initial;
    internal event Action? Changed;
    private bool _notifying;

    internal bool Replace(JsonObject? next)
    {
        if (_notifying || next != null && !VersionedEnvelope.Metadata(next) || JsonNode.DeepEquals(Value, next)) return false;
        Value = next?.DeepClone().AsObject();
        _notifying = true;
        try { Changed?.Invoke(); }
        finally { _notifying = false; }
        return true;
    }
}

/// <summary>Identity is the instance, not the reusable surface ID.</summary>
internal sealed class SurfaceContext(string id, string? catalog, SurfaceData data, bool sync, RendererLimits? limits = null) : IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    internal RendererLimits Limits { get; } = limits ?? data.Limits;
    internal ReactiveCalls Reactive { get; } = new(limits ?? data.Limits);
    internal string Id { get; } = id;
    internal string? Catalog { get; } = catalog;
    internal SurfaceData Data { get; } = data;
    internal bool Sync { get; } = sync;
    internal Func<string, ComponentDefinition?>? FindComponent { get; init; }
    internal LocalMetadata SurfaceMetadata { get; } = new(null);
    internal JsonObject? Metadata { get => SurfaceMetadata.Value; init => SurfaceMetadata.Replace(value); }
    // Identity, not ID: staged replacements never see or invalidate committed local edits.
    internal System.Runtime.CompilerServices.ConditionalWeakTable<JsonObject, LocalMetadata> ComponentMetadata { get; } = new();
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
    internal DiagnosticReason? Failure { get; init; }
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
    internal SessionCapacity Capacity => new(SessionCapacity.HistoryLimit - _received.Count,
        SessionCapacity.HistoryLimit - _assigned.Count, DroppedReplies);

    internal void Diagnose(string operation, DiagnosticReason reason)
    {
        try { _host.Diagnostic?.Invoke(new(operation, reason)); }
        catch (Exception) { /* Local observers cannot change delivery or trigger another report. */ }
    }

    private void DropPostedWork()
    {
        Interlocked.Increment(ref _droppedReplies);
        Diagnose("dispatch", DiagnosticReason.DispatchFailed);
    }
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
    internal RendererLimits Limits { get; }
    internal void Post(Action run)
    {
        if (!_post(run)) DropPostedWork();
    }
    internal int PendingCount => _pending.Count;
    internal bool IsPending(string id) => _pending.ContainsKey(id);

    internal VersionOneSession(VersionOneHost host, Func<Action, bool> post, Func<IEnumerable<SurfaceContext>> surfaces,
        RendererLimits? limits = null)
    {
        if (host.CallLimit < 1 || host.CallTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(host));
        _host = host;
        Limits = limits ?? new RendererLimits();
        _post = post;
        _surfaces = surfaces;
        _capacity = new(host.CallLimit, host.CallLimit);
    }

    internal bool HasHandlers(string id) => _handlers.Keys.Any(k => k.Item1 == id);
    internal bool HasHandler(string id, string name) => _handlers.ContainsKey((id, name));

    internal void Register(string catalog, string name, RendererFunction handler)
    {
        if (!ExpressionTemplate.Identifier(name) || catalog == PureFunctions.Basic && name is "openUrl" or "regex" or "formatString")
            throw new ArgumentException("Invalid or reserved name.", nameof(name));
        _handlers.Add((catalog, name), handler);
    }

    internal bool CanSync(string id) => _host.Peer != null && _host.AllowDisclosure != null && _host.AllowModelSync?.Invoke(id) == true;

    private sealed class SyncDeniedException() : InvalidOperationException("Model synchronization denied.");

    internal JsonObject? ModelFor(string version)
    {
        if (version != ProtocolVersions.V1 || _disposed) return null;
        var models = new JsonObject();
        foreach (var surface in _surfaces().Where(s => s.Sync))
        {
            if (!CanSync(surface.Id) || surface.Data.Read("/") is not JsonObject snapshot)
                throw new SyncDeniedException();
            models.Add(surface.Id, snapshot);
        }
        return models.Count == 0 ? null : new JsonObject { ["version"] = version, ["surfaces"] = models };
    }

    internal bool Send(string operation, JsonObject body, SurfaceContext? owner = null, CancellationToken cancellation = default) =>
        SendFailure(operation, body, owner, cancellation) == null;

    // Carry a safe failure to the initiating occurrence, never through a session-wide last error.
    internal DiagnosticReason? SendFailure(string operation, JsonObject body, SurfaceContext? owner, CancellationToken cancellation)
    {
        DiagnosticReason Reject(DiagnosticReason reason)
        {
            Diagnose(operation, reason);
            return reason;
        }
        if (_disposed) return Reject(DiagnosticReason.Cancelled);
        if (_host.Peer == null) return Reject(DiagnosticReason.PeerUnavailable);
        if (_host.AllowDisclosure == null) return Reject(DiagnosticReason.DisclosureDenied);
        try
        {
            var generation = _generation.Token;
            var model = ModelFor(ProtocolVersions.V1);
            JsonObject? metadata = model == null ? null : new JsonObject { ["a2uiRendererDataModel"] = model };
            var message = new JsonObject { ["version"] = ProtocolVersions.V1, [operation] = body.DeepClone() };
            if (!_host.AllowDisclosure(message.DeepClone().AsObject(), metadata?.DeepClone().AsObject()))
                return Reject(DiagnosticReason.DisclosureDenied);
            if (_disposed || generation.IsCancellationRequested || cancellation.IsCancellationRequested ||
                owner != null && !_surfaces().Contains(owner)) return Reject(DiagnosticReason.Cancelled);
            return _host.Peer.TrySend(message, metadata) ? null : Reject(DiagnosticReason.PeerRejected);
        }
        catch (SyncDeniedException) { return Reject(DiagnosticReason.DisclosureDenied); }
        catch (Exception) { return Reject(DiagnosticReason.HostFailure); } // No payloads or host exception strings in diagnostics.
    }

    // Local evaluation details may include untrusted peer text. Never forward it to
    // logs, telemetry, transport, or a different session.
    internal event Action<string, string>? EvaluationFailed;
    internal void LocalError(FaultCode code, string detail)
    {
        Diagnose(code.Wire(), DiagnosticReason.EvaluationFailed);
        EvaluationFailed?.Invoke(code.Wire(), detail);
    }

    internal void LocalWarning(string surfaceId, FaultCode code, string detail)
    {
        try { _host.Warning?.Invoke(new(surfaceId, code.Wire(), detail)); }
        catch (Exception) { /* Local observers cannot change delivery or trigger another report. */ }
    }

    internal void ReportFailure(string surfaceId, CallResult result)
    {
        if (result.LocallyCancelled) return;
        LocalError(FaultCode.ExpressionError, result.Detail ?? "Function evaluation failed.");
        if (result.Id == null) Report(surfaceId, FaultCode.ExpressionError);
        else Send("error", new JsonObject
        {
            ["functionCallId"] = result.Id, ["code"] = FaultCode.ExpressionError.Wire(), ["message"] = "Function evaluation failed.",
        });
    }

    internal void Report(string surfaceId, FaultCode code, string? detail = null, string? path = null)
    {
        var error = new JsonObject { ["surfaceId"] = surfaceId, ["code"] = code.Wire(), ["message"] = detail ?? "Surface operation rejected." };
        if (code is FaultCode.ValidationFailed or FaultCode.UnallowedChild or FaultCode.UnallowedParent) error["path"] = path ?? "/";
        Send("error", error);
    }

    internal async ValueTask<JsonNode?> ResolveAgentAsync(SurfaceContext surface, JsonObject call, CancellationToken cancellation)
    {
        var result = await CallAgentAsync(surface, call, cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (result.LocallyCancelled) throw new OperationCanceledException();
        if (result.Error != null) throw new AgentCallException(result with { Detail = result.Detail ?? call[EnvelopeKeys.Call]?.GetValue<string>() });
        return result.Value;
    }

    internal async Task<CallResult> CallAgentAsync(SurfaceContext surface, JsonObject call, CancellationToken cancellation,
        string? assignedId = null)
    {
        if (_disposed) return new(null, "DISPOSED");
        if (cancellation.IsCancellationRequested || !_surfaces().Contains(surface)) return new(null, "CANCELLED");
        CallResult Reject(string code, DiagnosticReason reason)
        {
            Diagnose("callAgentFunction", reason);
            return new(null, code) { Failure = reason };
        }
        if (_host.Peer == null) return Reject("NO_LISTENER", DiagnosticReason.PeerUnavailable);
        // Explicit host IDs are single use across reset. Reserve the generated ID
        // namespace so a late generated response cannot settle an assigned call.
        if (assignedId != null)
        {
            if (assignedId.Length is 0 or > SessionCapacity.MaxIdLength || Guid.TryParseExact(assignedId, "N", out _))
                return Reject(FaultCode.InvalidFunctionCall.Wire(), DiagnosticReason.InvalidId);
            if (_assigned.Contains(assignedId)) return Reject("DUPLICATE", DiagnosticReason.DuplicateId);
            if (_assigned.Count >= SessionCapacity.HistoryLimit) return Reject("CALL_LIMIT", DiagnosticReason.HistoryFull);
            _assigned.Add(assignedId);
        }
        if (!_capacity.Wait(0)) return Reject("CALL_LIMIT", DiagnosticReason.CallLimit);
        var id = assignedId ?? Guid.NewGuid().ToString("N");
        var completion = new TaskCompletionSource<CallResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_generation.Token, surface.Token, cancellation);
        try
        {
            if (!_pending.TryAdd(id, completion)) return new(null, "DUPLICATE_CALL_ID");
            if (SendFailure("callAgentFunction", new JsonObject
                { ["functionCallId"] = id, ["surfaceId"] = surface.Id, ["callFunction"] = call.DeepClone() }, surface, lifetime.Token) is { } reason)
                return new(null, "NOT_SENT") { Failure = reason };
            return await completion.Task.WaitAsync(_host.CallTimeout, _host.Clock, lifetime.Token);
        }
        catch (TimeoutException) { Diagnose("callAgentFunction", DiagnosticReason.Timeout); return new(null, "TIMEOUT", id) { Failure = DiagnosticReason.Timeout }; }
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
        if (_received.Contains(id)) { Diagnose("callRendererFunction", DiagnosticReason.DuplicateId); return; }
        if (_received.Count >= SessionCapacity.HistoryLimit || id.Length > SessionCapacity.MaxIdLength)
        {
            Diagnose("callRendererFunction", id.Length > SessionCapacity.MaxIdLength
                ? DiagnosticReason.InvalidId : DiagnosticReason.HistoryFull);
            Reply(id, null, FaultCode.InvalidFunctionCall);
            return;
        }
        _received.Add(id);
        var surfaceId = request["surfaceId"]?.GetValue<string>();
        var surface = surfaceId == null ? null : _surfaces().SingleOrDefault(s => s.Id == surfaceId);
        var call = request["callFunction"]!.AsObject();
        var key = (call["catalogId"]!.GetValue<string>(), call[EnvelopeKeys.Call]!.GetValue<string>());
        string? denial = null;
        var function = catalogs?.Handler(key.Item1, key.Item2) ?? _handlers.GetValueOrDefault(key);
        if (surfaceId != null && surface == null) denial = "Surface not found: " + Identifier.Diagnostic(surfaceId);
        else if (catalogs?.ProtocolOf(key.Item1) is string version && version != ProtocolVersions.V1)
            denial = "Catalog protocol version does not match message protocol version.";
        else if (function == null)
            denial = catalogs?.Contains(key.Item1) == true || _handlers.Keys.Any(k => k.Item1 == key.Item1)
                ? "Function not found: " + Identifier.Diagnostic(key.Item2)
                : "Catalog not found: " + Identifier.Diagnostic(key.Item1);
        else if (!function.AgentAllowed || catalogs?.AllowsAgent(key.Item1, key.Item2, call, surface?.Catalog) == false)
            denial = CallBoundary.Denied(key.Item2, true).Message;
        else if (function.RequiresActivation) denial = CallBoundary.Activation(key.Item2).Message;
        if (denial != null || !_capacity.Wait(0))
        {
            if (denial == null) Diagnose("callRendererFunction", DiagnosticReason.CallLimit);
            Reply(id, null, FaultCode.InvalidFunctionCall, denial);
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
        FaultCode? error = null;
        string? detail = null;
        JsonNode? value = null;
        try
        {
            // Resolve synchronously before yielding so later envelopes cannot change the argument snapshot.
            using var isolated = surface == null ? new SurfaceData(null, Limits) : null;
            var evaluation = new Evaluation(surface?.Data ?? isolated!, new("/"), surface?.Catalog, functions, agent: true);
            var resolved = evaluation.Arguments(call["args"] as JsonObject ?? new());
            if (!function.Valid(resolved))
            {
                error = FaultCode.InvalidFunctionCall;
                detail = "Invalid function arguments.";
            }
            else if (functions.IsTemplate((string)call["catalogId"]!, (string)call[EnvelopeKeys.Call]!))
            {
                value = evaluation.Expand((string)call["catalogId"]!, (string)call[EnvelopeKeys.Call]!, resolved);
            }
            else
            {
                operation = function.Execute(resolved, execution.Token).AsTask();
                value = (await operation.WaitAsync(_host.CallTimeout, _host.Clock, authority).ConfigureAwait(false))?.DeepClone();
            }
        }
        catch (CallBoundary fault) { error = FaultCode.InvalidFunctionCall; detail = fault.Message; }
        catch (FormatException ex) when (ex.Message.StartsWith("@index function", StringComparison.Ordinal))
        {
            error = FaultCode.ExecutionError;
            detail = "Invalid @index scope.";
        }
        catch (FormatException) { error = FaultCode.InvalidFunctionCall; }
        catch (TimeoutException)
        {
            error = FaultCode.ExecutionError;
            // Cancellation is a request, not evidence that the handler stopped.
            cancellation = execution.CancelAsync();
            Diagnose("callRendererFunction", DiagnosticReason.Timeout);
        }
        catch (Exception) { error = FaultCode.ExecutionError; }
        finally { _ = ReleaseWhenStoppedAsync(operation, execution, cancellation); }
        if (authority.IsCancellationRequested) return;
        if (!_post(() =>
        {
            if (!_disposed && !generation.IsCancellationRequested && (surface == null || _surfaces().Contains(surface)))
                Reply(id, value, error, detail, surface);
        })) DropPostedWork();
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

    private void Reply(string id, JsonNode? value, FaultCode? code, string? detail = null, SurfaceContext? owner = null)
    {
        var response = new JsonObject { ["functionCallId"] = id };
        if (code == null) response["value"] = value;
        else response["error"] = new JsonObject { ["code"] = code.Value.Wire(), ["message"] = detail ?? (code == FaultCode.ExecutionError
            ? "An error occurred during function execution." : "Function call rejected.") };
        if (!Send("rendererFunctionResponse", response, owner)) Interlocked.Increment(ref _droppedReplies);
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
