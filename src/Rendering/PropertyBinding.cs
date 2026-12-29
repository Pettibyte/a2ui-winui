// One per mounted property. Stage with Refresh(true); activate only after the tree commits.
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Expressions;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;

namespace A2UI.WinUI.Rendering;

/// <summary>Owns watches and a replaceable evaluation. Late results cannot overwrite newer values.</summary>
internal sealed class PropertyBinding(SurfaceContext surface, BindingScope scope, NativeCatalog catalog,
    VersionOneSession? session, JsonNode? value, Action<JsonNode?, bool> apply,
    Action<RendererDiagnostic>? diagnostic = null) : IDisposable
{
    private readonly Dictionary<string, IDisposable> _watches = new(StringComparer.Ordinal);
    private CancellationTokenSource? _running;
    private Action? _start;
    private bool _disposed;
    private bool _active;
    private long _revision = -1;
    private bool _cancelled;
    private readonly HashSet<string> _failed = new(StringComparer.Ordinal);
    private HashSet<string> _requested = new(StringComparer.Ordinal);

    internal Task Completion { get; private set; } = Task.CompletedTask;

    private void Diagnose(DiagnosticReason reason)
    {
        session?.Diagnose("binding", reason);
        diagnostic?.Invoke(new("binding", reason));
    }

    private void Fail(FaultCode code, string detail)
    {
        session?.LocalError(code, detail);
        diagnostic?.Invoke(new("binding", DiagnosticReason.EvaluationFailed));
    }

    private void Fail(CallResult failure)
    {
        session?.ReportFailure(surface.Id, failure);
        diagnostic?.Invoke(new("binding", failure.Failure ?? DiagnosticReason.EvaluationFailed));
    }

    internal void Activate()
    {
        _active = true;
        var start = _start;
        _start = null;
        start?.Invoke();
    }

    internal void Refresh(bool initial)
    {
        if (_disposed || _revision == surface.Data.Revision) return;
        _revision = surface.Data.Revision;
        Cancel();
        foreach (var watch in _watches.Values) watch.Dispose();
        _watches.Clear();
        var revision = _revision;
        _cancelled = false;
        _requested = new(StringComparer.Ordinal);
        var evaluation = new Evaluation(surface.Data, scope, surface.Catalog, catalog.Functions)
        {
            OnMissing = () => Diagnose(DiagnosticReason.MissingData),
            OnRead = key =>
            {
                if (_disposed || revision != _revision) throw new OperationCanceledException();
                if (!_watches.ContainsKey(key)) _watches.Add(key, surface.Data.Watch(key, () => Refresh(false), () => _cancelled));
            },
            TemplateFailure = session == null ? null : name => Fail(FaultCode.ExpressionError, name),
            Remote = session == null ? null : (id, name, args, _) => Remote(catalog.RemoteCall(id, name, args), revision),
        };
        var pending = evaluation.ResolveAsync(value);
        _failed.IntersectWith(_requested);
        if (!pending.IsCompleted)
        {
            Diagnose(DiagnosticReason.Pending);
            apply(null, true);
            Completion = CompleteAsync(pending, revision);
            return;
        }
        JsonNode? result;
        try { result = pending.GetAwaiter().GetResult(); }
        catch (AgentCallException error) { Fail(error.Result); result = null; }
        catch (SurfaceFault error) { Fail(error.Kind, error.Message); result = null; }
        catch (OperationCanceledException) { _cancelled = true; return; }
        catch (FormatException) when (!initial || _active)
        {
            Fail(FaultCode.ExpressionError, "Invalid expression.");
            result = null;
        }
        apply(result, false);
    }

    private ValueTask<JsonNode?> Remote(JsonObject call, long revision)
    {
        if (_disposed || revision != _revision) throw new OperationCanceledException();
        var token = (_running ??= new()).Token;
        var key = surface.Reactive.Key(call);
        _requested.Add(key);
        if (_failed.Contains(key)) throw new OperationCanceledException();
        async Task<JsonNode?> ReadAsync()
        {
            var result = await surface.Reactive.ResolveAsync(session!, surface, call, key, token);
            if (result.LocallyCancelled) throw new OperationCanceledException();
            if (result.Error == null) return result.Value;
            if (!_disposed && revision == _revision) _failed.Add(key);
            throw new AgentCallException(result with { Detail = result.Detail ?? call[EnvelopeKeys.Call]?.GetValue<string>() });
        }
        if (_active) return new(ReadAsync());
        // A rejected candidate tree must not emit RPCs. Invoke synchronously on activation
        // so the next inbound envelope can already correlate with this request.
        var ready = new TaskCompletionSource<Task<JsonNode?>>(TaskCreationOptions.RunContinuationsAsynchronously);
        token.Register(() => ready.TrySetCanceled(token));
        _start += () => ready.TrySetResult(ReadAsync());
        return new(ready.Task.Unwrap());
    }

    private async Task CompleteAsync(ValueTask<JsonNode?> pending, long revision)
    {
        JsonNode? result = null;
        CallResult? failure = null;
        try { result = await pending; }
        catch (OperationCanceledException)
        {
            session!.Post(() => { if (!_disposed && revision == _revision) _cancelled = true; });
            return;
        }
        catch (AgentCallException ex) { failure = ex.Result; }
        catch (SurfaceFault fault)
        {
            session!.Post(() =>
            {
                if (_disposed || revision != _revision) return;
                Fail(fault.Kind, fault.Message);
                apply(null, false);
            });
            return;
        }
        catch (Exception) { failure = new(null, FaultCode.ExpressionError.Wire()); }
        session!.Post(() =>
        {
            if (_disposed || revision != _revision) return;
            if (failure != null) Fail(failure);
            apply(result, false);
        });
    }

    private void Cancel()
    {
        _start = null;
        var previous = _running;
        _running = null;
        previous?.Cancel();
        previous?.Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Cancel();
        foreach (var watch in _watches.Values) watch.Dispose();
        _watches.Clear();
    }
}
