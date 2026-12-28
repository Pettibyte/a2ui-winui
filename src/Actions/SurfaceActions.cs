// Actions for one mounted occurrence. Example: await actions.InvokeAsync(action, source, token).
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Expressions;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using A2UI.WinUI.Protocol;
using Microsoft.UI.Xaml;

namespace A2UI.WinUI.Actions;

/// <summary>Resolve arguments at invocation, not mount. Never infer activation from a protocol message.</summary>
internal sealed class SurfaceActions(string id, SurfaceContext surface, BindingScope scope, NativeCatalog catalog, VersionOneSession session,
    string? sourceCatalog = null)
{
    private readonly string? _sourceCatalog = sourceCatalog ?? surface.Catalog;

    private JsonObject EventBody(string name, JsonObject context, JsonObject? metadata, string? userMessage)
    {
        var body = new JsonObject
        {
            ["surfaceId"] = surface.Id, ["sourceComponentId"] = id, ["name"] = name,
            ["timestamp"] = session.Host.Clock.GetUtcNow().ToString("O"),
            ["context"] = context,
        };
        if (!string.IsNullOrEmpty(_sourceCatalog) &&
            !string.Equals(_sourceCatalog, surface.Catalog, StringComparison.Ordinal))
            body["catalogId"] = _sourceCatalog;
        if (metadata != null) body["metadata"] = metadata.DeepClone();
        if (userMessage != null) body["userMessage"] = userMessage;
        return body;
    }

    private static ComponentActionResult Failed(DiagnosticReason reason = DiagnosticReason.EvaluationFailed) =>
        new(ComponentActionStatus.Failed, Reason: reason);
    private static ComponentActionResult Cancelled => new(ComponentActionStatus.Cancelled, Reason: DiagnosticReason.Cancelled);

    private ComponentActionResult Enqueue(JsonObject body, CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested) return Cancelled;
        return session.SendFailure("action", body, surface, cancellation) switch
        {
            null => new(ComponentActionStatus.Succeeded),
            DiagnosticReason.Cancelled => Cancelled,
            { } reason => Failed(reason)
        };
    }

    internal ComponentActionResult DispatchEvent(string name, JsonObject? context, JsonObject? metadata,
        string? userMessage, CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested) return Cancelled;
        if (string.IsNullOrWhiteSpace(name) || metadata != null && !VersionedEnvelope.Metadata(metadata)) return Failed();
        // Interaction data is already resolved. Never evaluate @path or @call in a payload.
        return Enqueue(EventBody(name, context?.DeepClone().AsObject() ?? new(), metadata, userMessage), cancellation);
    }

    // Already resolved: do not run the expression evaluator or fall back from a local implementation.
    internal async Task<ComponentActionResult> CallAgentAsync(string name, JsonObject arguments,
        string? catalogId, FrameworkElement source, CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested) return Cancelled;
        if ((catalogId ?? surface.Catalog) is not string selected) return Failed();
        try
        {
            var call = catalog.RemoteCall(selected, name, arguments.DeepClone().AsObject(),
                () => !cancellation.IsCancellationRequested && session.Host.HasUserActivation?.Invoke(source) == true);
            var answer = await session.ResolveAgentAsync(surface, call, cancellation);
            return new(ComponentActionStatus.Succeeded, answer);
        }
        catch (AgentCallException error) { return Failed(error.Result.Failure ?? DiagnosticReason.EvaluationFailed); }
        catch (OperationCanceledException) { return Cancelled; }
        catch (SurfaceFault) { return Failed(); }
        catch (Exception) { return Failed(DiagnosticReason.HostFailure); }
    }

    internal async Task<bool> InvokeAsync(JsonObject action, FrameworkElement source,
        CancellationToken cancellation, JsonObject? metadata = null) =>
        (await InvokeWithResultAsync(action, source, cancellation, metadata)).Succeeded;

    internal async Task<bool> InvokeFunctionAsync(JsonObject action, FrameworkElement source,
        CancellationToken cancellation, JsonObject? metadata = null) =>
        (await InvokeWithResultAsync(action, source, cancellation, metadata, directFunction: true)).Succeeded;

    internal async Task<ComponentActionResult> InvokeWithResultAsync(JsonObject action, FrameworkElement source,
        CancellationToken cancellation, JsonObject? metadata, bool directFunction = false)
    {
        if (cancellation.IsCancellationRequested) return Cancelled;
        ComponentActionResult Reject(string message, FaultCode outboundCode = FaultCode.InvalidAction,
            FaultCode? localCode = null)
        {
            if (!cancellation.IsCancellationRequested)
            {
                session.LocalError(localCode ?? FaultCode.InvalidAction, message);
                session.Report(surface.Id, outboundCode, message);
            }
            return cancellation.IsCancellationRequested ? Cancelled : Failed();
        }
        if (action.Count != 1) return Reject("Invalid action.");
        try
        {
            if (metadata != null && !VersionedEnvelope.Metadata(metadata))
            {
                session.LocalError(FaultCode.ValidationError, "Invalid dispatch metadata.");
                return Failed();
            }
            ValueTask<JsonNode?> Dispatch(string catalogId, string name, JsonObject args, Func<bool>? activation)
            {
                cancellation.ThrowIfCancellationRequested();
                if (action.ContainsKey("functionCall") && catalog.ActionFor(catalogId, name) is { } execute)
                    return ValueTask.FromResult(execute(surface.Data, args)?.DeepClone());
                return session.ResolveAgentAsync(surface,
                    catalog.RemoteCall(catalogId, name, args, activation), cancellation);
            }
            var evaluator = new Evaluation(surface.Data, scope, surface.Catalog, catalog.Functions)
            {
                Remote = Dispatch, SequentialArguments = true,
                ActionActivation = action.ContainsKey("functionCall")
                    ? () => !cancellation.IsCancellationRequested && session.Host.HasUserActivation?.Invoke(source) == true
                    : null,
            };
            if (action["event"] is JsonObject evt)
            {
                if (evt.Any(p => p.Key is not ("name" or "context" or "userMessage")) ||
                    evt["name"] is not JsonValue name || !name.TryGetValue<string>(out var eventName) ||
                    string.IsNullOrWhiteSpace(eventName) || evt.ContainsKey("context") && evt["context"] is not JsonObject)
                    return Reject("Invalid event.");
                var context = new JsonObject();
                if (evt["context"] is JsonObject fields)
                    foreach (var field in fields)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        try { context.Add(field.Key, await evaluator.ResolveAsync(field.Value)); }
                        catch (FormatException)
                        {
                            session.LocalError(FaultCode.ExpressionError, $"Action event context entry '{field.Key}' is invalid");
                            return Failed();
                        }
                    }
                string? userMessage = null;
                if (evt.ContainsKey("userMessage"))
                {
                    var result = await evaluator.ResolveAsync(evt["userMessage"]);
                    if (result is JsonValue text && text.TryGetValue<string>(out var message)) userMessage = message;
                    else if (result != null)
                    {
                        return Reject("userMessage must be a string.");
                    }
                }
                return Enqueue(EventBody(eventName, context, metadata, userMessage), cancellation);
            }
            if (action["functionCall"] is not JsonObject call || call[EnvelopeKeys.Call] is not JsonValue function ||
                !function.TryGetValue<string>(out var fn) || call.ContainsKey("args") && call["args"] is not JsonObject ||
                call.ContainsKey("catalogId") && call["catalogId"]?.GetValueKind() != System.Text.Json.JsonValueKind.String ||
                call.Any(p => p.Key is not (EnvelopeKeys.Call or "catalogId" or "args"))) return Reject("Invalid function call.");
            if (fn == "openUrl" &&
                (call["catalogId"]?.GetValue<string>() ?? surface.Catalog) is string selected &&
                catalog.Functions.IsBuiltin(selected, fn))
            {
                if (call["args"] is not JsonObject { Count: 1 } args ||
                    await evaluator.ResolveAsync(args["url"]) is not JsonValue url || !url.TryGetValue<string>(out var address))
                {
                    session.LocalError(FaultCode.ExpressionError, "Invalid openUrl argument.");
                    return Failed();
                }
                if (session.Host.HasUserActivation?.Invoke(source) != true)
                    return Reject("openUrl requires user activation.", FaultCode.ExpressionError);
                var approved = catalog.UrlPolicy.Apply(address, UrlContext.Navigation, new UrlCheckInfo
                {
                    SurfaceId = surface.Id,
                    CatalogId = selected,
                    ComponentId = id,
                    FunctionName = fn,
                    PropertyName = "url",
                });
                if (approved == null)
                {
                    if (directFunction)
                    {
                        session.LocalError(FaultCode.ExpressionError, "Invalid openUrl argument.");
                        return Failed();
                    }
                    return Reject($"URL blocked: {UrlSecurityPolicy.Redact(address)}",
                        FaultCode.ExecutionError, FaultCode.UrlBlocked);
                }
                if (!TryLink(session.Host.LinkBase, approved, out var link))
                {
                    session.LocalError(FaultCode.ExpressionError, "Invalid openUrl argument.");
                    return Failed();
                }
                if (cancellation.IsCancellationRequested) return Cancelled;
                return session.Host.OpenUrl?.Invoke(link!) == true ? new(ComponentActionStatus.Succeeded) : Failed();
            }
            var answer = await evaluator.ResolveAsync(call);
            cancellation.ThrowIfCancellationRequested();
            return new(ComponentActionStatus.Succeeded, answer?.DeepClone());
        }
        catch (AgentCallException error)
        {
            if (!cancellation.IsCancellationRequested) session.ReportFailure(surface.Id, error.Result);
            return cancellation.IsCancellationRequested ? Cancelled : Failed(error.Result.Failure ?? DiagnosticReason.EvaluationFailed);
        }
        catch (OperationCanceledException) { return Cancelled; }
        catch (SurfaceFault fault)
        {
            if (!cancellation.IsCancellationRequested) session.LocalError(fault.Kind, fault.Message);
            return cancellation.IsCancellationRequested ? Cancelled : Failed();
        }
        catch (FormatException)
        {
            if (!cancellation.IsCancellationRequested) session.LocalError(FaultCode.ExpressionError, "Invalid expression.");
            return cancellation.IsCancellationRequested ? Cancelled : Failed();
        }
        catch (Exception)
        {
            if (!cancellation.IsCancellationRequested) session.Report(surface.Id, FaultCode.ExecutionError);
            return cancellation.IsCancellationRequested ? Cancelled : Failed(DiagnosticReason.HostFailure);
        }
    }

    internal static bool TryLink(Uri? baseUri, string address, out Uri? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(address) || address.Any(char.IsControl) || address.Contains('\\')) return false;
        if (!Uri.TryCreate(address, UriKind.RelativeOrAbsolute, out var uri)) return false;
        if (!uri.IsAbsoluteUri)
        {
            if (baseUri == null) return false;
            if (!Uri.TryCreate(baseUri, address, out uri)) return false;
        }
        if (uri.IsAbsoluteUri && uri.Scheme is not ("http" or "https" or "mailto" or "tel")) return false;
        if (uri.IsAbsoluteUri && (uri.Scheme is "http" or "https") &&
            (uri.Host.Length == 0 || uri.UserInfo.Length != 0)) return false;
        result = uri;
        return true;
    }
}
