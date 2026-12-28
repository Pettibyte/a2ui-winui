// Synthetic peer, one session per upstream route_agent_function case. Run via A2UI_CORPUS.
using System.Text.Json.Nodes;
using A2UI.WinUI.Expressions;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;

internal sealed class RoutingTests : IVersionOnePeer
{
    private Exception? _peerFailure;
    private readonly List<string> _ids = [];
    private readonly JsonArray _calls = [], _actions = [], _values = [];
    private readonly List<(string Code, string Message)> _errors = [];
    private readonly List<PropertyBinding> _leases = [];
    private readonly List<Task<bool>> _invocations = [];
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(3);

    public bool TrySend(JsonObject envelope, JsonObject? metadata)
    {
        try { return Record(envelope); }
        catch (Exception error) { _peerFailure ??= error; return false; }
    }

    private bool Record(JsonObject envelope)
    {
        if (envelope["callAgentFunction"] is JsonObject request)
        {
            var id = request["functionCallId"]!.GetValue<string>();
            Check(id.Length != 0 && !_ids.Contains(id) && (string?)request["surfaceId"] == "s", "correlation");
            _ids.Add(id);
            _calls.Add(request["callFunction"]!.DeepClone());
        }
        else if (envelope["action"] is JsonObject action)
        {
            var body = action.DeepClone().AsObject();
            Check((string?)body["surfaceId"] == "s" && (string?)body["sourceComponentId"] == "root" &&
                DateTimeOffset.TryParse((string?)body["timestamp"], out _), "source");
            foreach (var field in new[] { "surfaceId", "sourceComponentId", "timestamp" }) body.Remove(field);
            _actions.Add(body);
        }
        else Check((string?)envelope["error"]?["code"] is "EXPRESSION_ERROR" or "INVALID_ACTION", "unexpected envelope");
        return true;
    }

    internal static async Task RunAsync(string corpus)
    {
        var rows = JsonNode.Parse(File.ReadAllText(Path.Combine(corpus, "routing.json")))!.AsArray();
        int failures = 0;
        foreach (var row in rows)
        {
            var test = row!["case"]!;
            string key = $"{row["suite"]} {test["name"]}";
            try
            {
                await new RoutingTests().ReplayAsync(test);
                NativeEvidence.Emit(new Receipt.Passed((string)row["suite"]!, (string)test["name"]!));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"FAIL: {key} {ex.Message}");
                failures++;
            }
        }
        Check(rows.Count > 0 && failures == 0, $"Routing: {rows.Count} cases, {failures} failures");
    }

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    private static JsonNode? Restore(JsonNode? node) => node switch
    {
        JsonObject obj when obj["$yamlFloat"] is JsonValue marker => JsonValue.Create(marker.GetValue<string>() switch
        {
            "nan" => double.NaN, "inf" => double.PositiveInfinity, "-inf" => double.NegativeInfinity,
            _ => throw new FormatException(),
        }),
        JsonObject obj => new JsonObject(obj.Select(pair => KeyValuePair.Create(pair.Key, Restore(pair.Value)))),
        JsonArray array => new JsonArray(array.Select(Restore).ToArray()),
        _ => node?.DeepClone(),
    };

    private async Task ReplayAsync(JsonNode test)
    {
        var queue = DispatcherQueue.GetForCurrentThread();
        var source = new Button();
        using var router = A2UIRouter.Create(queue);
        router.EnableVersionOne(new()
        {
            Peer = (bool?)test["surface"]!["outboundListener"] == false ? null : this,
            AllowDisclosure = (_, _) => true, HasUserActivation = control => control == source,
        });
        var catalog = router.Catalog!;
        var session = router.Session!;
        foreach (var entry in test["catalogs"]!.AsArray())
        {
            var id = (string)entry!["catalogId"]!;
            router.ConfigureAgentRouting(id, entry["agentFunctions"] as JsonObject, allowUndeclared: true);
            foreach (var fn in entry["localFunctions"]?.AsArray() ?? [])
            {
                if ((string?)fn == "pluralize") catalog.Functions.Register(id, "pluralize", (_, args) => args["other"]?.DeepClone());
                else catalog.Functions.RegisterBuiltin(id, (string)fn!);
            }
        }
        MountedComponent? mounted = null;
        SurfaceContext? current = null;
        // The upstream source belongs to the surface default catalog. Use a
        // synthetic probe only when that default cannot own a test factory.
        string sourceCatalog = (string?)test["surface"]!["catalogId"] is { } catalogId && catalogId != NativeCatalog.Basic ? catalogId : "probe";
        catalog.Register(sourceCatalog, "Source", new(_ => true, _ => [], (_, owner) => { mounted = owner; return source; }));
        router.VersionedCreated += view => current = view.Context;
        router.SurfaceDeleted += (_, _) => current = null;
        var rejections = new List<string>();
        router.Rejected += fault => rejections.Add(fault.Code);
        void Push(string operation, JsonObject body)
        {
            router.Push(new JsonObject { ["version"] = "1.0", [operation] = body }.ToJsonString());
            Check(rejections.Count == 0, "router rejected " + operation);
        }
        var root = new JsonObject { ["id"] = "root", ["component"] = "Source" };
        if (sourceCatalog == "probe") root["@catalogId"] = "probe";
        var create = new JsonObject
        {
            ["surfaceId"] = "s", ["dataModel"] = test["dataModel"]?.DeepClone() ?? new JsonObject(),
            ["components"] = new JsonArray(root),
        };
        if (test["surface"]!["catalogId"] != null) create["catalogId"] = test["surface"]!["catalogId"]!.DeepClone();
        Push("createSurface", create);
        var component = mounted ?? throw new InvalidOperationException("missing source");
        var surface = current ?? throw new InvalidOperationException("missing surface");
        var live = true;
        session.EvaluationFailed += (code, message) => _errors.Add((code, message));
        void Delete()
        {
            if (!live) return;
            live = false;
            Push("deleteSurface", new() { ["surfaceId"] = "s" });
            Check(current == null && surface.Data.SubscriptionCount == 0, "surface cleanup");
        }
        try
        {
            foreach (var item in test["steps"]!.AsArray())
            {
                _calls.Clear(); _actions.Clear(); _errors.Clear();
                var step = item!.AsObject();
                string? replied = null;
                if (step["evaluate"] is { } raw)
                {
                    var expression = Restore(raw)!;
                    var mode = (string?)step["as"];
                    if (mode is "action" or "event")
                        _invocations.Add(component.InvokeAsync(new JsonObject { [mode == "event" ? "event" : "functionCall"] = expression }));
                    else
                    {
                        int slot = _values.Count;
                        _values.Add(null);
                        var lease = component.Observe(expression, (value, pending) =>
                            _values[slot] = mode == "check" ? JsonValue.Create(pending || ValidationResult.From(value, null).Valid) : value);
                        _leases.Add(lease);
                    }
                }
                else if (step["respond"] is JsonObject reply)
                {
                    var body = reply.DeepClone().AsObject();
                    replied = _ids[(int)reply["call"]!];
                    body["functionCallId"] = replied;
                    body.Remove("call");
                    Push("agentFunctionResponse", body);
                }
                else if (step["updateData"] is JsonObject update)
                {
                    var body = update.DeepClone().AsObject();
                    body["surfaceId"] = "s";
                    Push("updateDataModel", body);
                }
                else if ((bool?)step["deleteSurface"] == true) Delete();
                else if ((bool?)step["cancelSurfaceCalls"] == true) surface.Reactive.CancelPending();
                else throw new InvalidOperationException("unknown routing step");
                await DrainAsync(queue, () => !live || step.ContainsKey("cancelSurfaceCalls")
                    ? session.PendingCount == 0 : replied == null || !session.IsPending(replied));
                if (session.PendingCount == 0 && step["expectOutbound"] == null)
                {
                    await Task.WhenAll(_leases.Select(lease => lease.Completion).Concat(_invocations)).WaitAsync(Deadline);
                    await DrainAsync(queue, () => true);
                }
                if (_peerFailure != null) throw new InvalidOperationException("peer assertion", _peerFailure);
                Equal(step["expectOutbound"] ?? new JsonArray(), _calls, "outbound");
                Equal(step["expectActions"] ?? new JsonArray(), _actions, "actions");
                if (step["expectValues"] != null) Equal(step["expectValues"]!, _values, "values");
                var errors = step["expectErrors"]?.AsArray() ?? [];
                Check(errors.Count == _errors.Count, $"expected {errors.Count} errors, got {string.Join(',', _errors)}");
                for (int i = 0; i < errors.Count; i++)
                    Check((string?)errors[i]!["code"] == _errors[i].Code && _errors[i].Message.Contains((string?)errors[i]!["message"] ?? "", StringComparison.Ordinal), $"error {_errors[i]}");
            }
        }
        finally
        {
            Delete();
            await Task.WhenAll(_invocations).WaitAsync(Deadline);
            await DrainAsync(queue, () => session.PendingCount == 0);
            if (_peerFailure != null) throw new InvalidOperationException("peer assertion", _peerFailure);
            Check(session.PendingCount == 0, "unreleased calls");
        }
    }

    private static async Task DrainAsync(DispatcherQueue queue, Func<bool> settled)
    {
        // WaitAsync may first dispatch the response on a worker. Wait for the
        // correlation to retire, then drain normal priority UI continuations.
        using var limit = new CancellationTokenSource(Deadline);
        bool retired;
        do
        {
            retired = settled();
            var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Check(queue.TryEnqueue(DispatcherQueuePriority.Low, () => drained.SetResult()), "dispatcher closed");
            await drained.Task.WaitAsync(limit.Token);
        } while (!retired);
    }

    private static void Equal(JsonNode expected, JsonArray actual, string label) =>
        Check(JsonNode.DeepEquals(expected, actual), $"{label}: expected {expected.ToJsonString()}, got {actual.ToJsonString()}");
}
