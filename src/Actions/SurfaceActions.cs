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
internal sealed class SurfaceActions(string id, SurfaceContext surface, BindingScope scope, NativeCatalog catalog, VersionOneSession session)
{
    internal async Task<bool> InvokeAsync(JsonObject action, FrameworkElement source, CancellationToken cancellation, JsonObject? metadata = null, Action<JsonNode?>? completed = null)
    {
        if (cancellation.IsCancellationRequested) return false;
        bool Reject(string message)
        {
            if (!cancellation.IsCancellationRequested)
            {
                session.LocalError("INVALID_ACTION", message);
                session.Report(surface.Id, "INVALID_ACTION", message);
            }
            return false;
        }
        if (action.Count != 1) return Reject("Invalid action.");
        try
        {
            if (metadata != null && !VersionedEnvelope.Metadata(metadata))
            {
                session.LocalError("ValidationError", "Invalid dispatch metadata.");
                return false;
            }
            ValueTask<JsonNode?> Dispatch(string catalogId, string name, JsonObject args)
            {
                cancellation.ThrowIfCancellationRequested();
                if (action.ContainsKey("functionCall") && catalog.ActionFor(catalogId, name) is { } execute)
                    return ValueTask.FromResult(execute(surface.Data, args)?.DeepClone());
                return session.ResolveAgentAsync(surface,
                    catalog.RemoteCall(catalogId, name, args, () => session.Host.HasUserActivation?.Invoke(source) == true), cancellation);
            }
            var evaluator = new Evaluation(surface.Data, scope, surface.Catalog, catalog.Functions)
            {
                Remote = Dispatch, SequentialArguments = true,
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
                            session.LocalError("EXPRESSION_ERROR", $"Action event context entry '{field.Key}' is invalid");
                            return false;
                        }
                    }
                var body = new JsonObject
                {
                    ["surfaceId"] = surface.Id, ["sourceComponentId"] = id, ["name"] = eventName,
                    ["timestamp"] = session.Host.Clock.GetUtcNow().ToString("O"),
                    ["context"] = context,
                };
                if (metadata != null) body["metadata"] = metadata.DeepClone();
                if (evt.ContainsKey("userMessage"))
                {
                    var result = await evaluator.ResolveAsync(evt["userMessage"]);
                    if (result is JsonValue text && text.TryGetValue<string>(out var message)) body["userMessage"] = message;
                    else if (result != null)
                    {
                        return Reject("userMessage must be a string.");
                    }
                }
                return !cancellation.IsCancellationRequested && session.Send("action", body);
            }
            if (action["functionCall"] is not JsonObject call || call["@call"] is not JsonValue function ||
                !function.TryGetValue<string>(out var fn) || call.ContainsKey("args") && call["args"] is not JsonObject ||
                call.ContainsKey("catalogId") && call["catalogId"]?.GetValueKind() != System.Text.Json.JsonValueKind.String ||
                call.Any(p => p.Key is not ("@call" or "catalogId" or "args"))) return Reject("Invalid function call.");
            if (fn == "openUrl" &&
                (call["catalogId"]?.GetValue<string>() ?? surface.Catalog) == NativeCatalog.Basic)
            {
                if (call["args"] is not JsonObject { Count: 1 } args ||
                    await evaluator.ResolveAsync(args["url"]) is not JsonValue url || !url.TryGetValue<string>(out var address) ||
                    !TryLink(session.Host.LinkBase, address, out var link))
                {
                    session.LocalError("EXPRESSION_ERROR", "Invalid openUrl argument.");
                    return false;
                }
                if (session.Host.HasUserActivation?.Invoke(source) != true) return Reject("openUrl requires user activation.");
                return !cancellation.IsCancellationRequested && session.Host.OpenUrl?.Invoke(link!) == true;
            }
            var answer = await evaluator.ResolveAsync(call);
            cancellation.ThrowIfCancellationRequested();
            completed?.Invoke(answer);
            return true;
        }
        catch (AgentCallException error)
        {
            if (!cancellation.IsCancellationRequested) session.ReportFailure(surface.Id, error.Result);
            return false;
        }
        catch (OperationCanceledException) { return false; }
        catch (SurfaceFault fault)
        {
            if (!cancellation.IsCancellationRequested) session.LocalError(fault.Code, fault.Message);
            return false;
        }
        catch (FormatException)
        {
            if (!cancellation.IsCancellationRequested) session.LocalError("EXPRESSION_ERROR", "Invalid expression.");
            return false;
        }
        catch (Exception)
        {
            if (!cancellation.IsCancellationRequested) session.Report(surface.Id, "EXECUTION_ERROR");
            return false;
        }
    }

    internal static bool TryLink(Uri? baseUri, string address, out Uri? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(address) || address.Any(char.IsControl) || address.Contains('\\')) return false;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
            (baseUri == null || !Uri.TryCreate(baseUri, address, out uri))) return false;
        if (uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 || uri.UserInfo.Length != 0) return false;
        result = uri;
        return true;
    }
}
