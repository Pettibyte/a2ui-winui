// Public API only. Run from ExternalCatalogTests or link this file into the package-only consumer.
using A2UI.WinUI.Hosting;
using Microsoft.UI.Xaml.Controls;
using RendererSample.Controls;
using System.Text.Json.Nodes;

internal sealed class ComponentNodeTests(A2UIRouter router)
{
    private sealed class Peer : IVersionOnePeer
    {
        internal readonly List<JsonObject> Messages = [];
        internal bool Accept = true;
        public bool TrySend(JsonObject envelope, JsonObject? metadata)
        {
            if (!Accept || metadata != null) return false;
            Messages.Add(envelope);
            return true;
        }
    }

    private sealed class Clock : TimeProvider
    {
        private Action? _expire;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _expire = () => callback(state);
            return new Timer(_ => { }, null, Timeout.Infinite, Timeout.Infinite);
        }
        internal void Expire() => (_expire ?? throw new InvalidOperationException("No call timer"))();
    }

    private static void Check(bool passed, string operation)
    {
        if (!passed) throw new InvalidOperationException(operation);
    }

    // The manual clock controls call expiry, not this real-time harness guard.
    internal static async Task RunAsync(StackPanel panel)
    {
        using var host = A2UIRouter.Create(panel.DispatcherQueue);
        await new ComponentNodeTests(host).ExerciseAsync(panel).WaitAsync(TimeSpan.FromSeconds(30));
    }

    private readonly List<RowButton> rows = [];
    private readonly Peer peer = new();
    private readonly Clock clock = new();
    private readonly Dictionary<RowButton, List<RendererDiagnostic>> diagnostics = [];
    private bool activated = true;
    private bool allow = true;
    private bool rejectMount;
    private int stagedNotifications;
    private bool stagedWrite;

    private async Task ExerciseAsync(StackPanel panel)
    {
        router.EnableVersionOne(new()
        {
            Catalogs = [RowButton.CreateCatalog(row =>
            {
                if (rejectMount)
                {
                    row.Node.ObserveMetadata(_ => stagedNotifications++, surface: true);
                    stagedWrite = row.Review() || row.Node.TrySetExtension("leak", true, surface: true);
                    throw new InvalidOperationException("reject candidate");
                }
                rows.Add(row);
                diagnostics[row] = [];
                row.Node.ObserveDiagnostics(diagnostics[row].Add);
            })],
            Peer = peer, Clock = clock, CallLimit = 1, AllowDisclosure = (_, _) => allow,
            AgentRouting = AgentRoutingMode.ExplicitOnly,
            HasUserActivation = view => activated && view is RowButton
        });
        router.DeclareAgentFunction("rows", "search", args => args["query"] is JsonValue);
        router.ConfigureAgentRouting("rows", JsonNode.Parse("""
            {"lookup":{"allowedCallers":"rendererOnly","requiresUserActivation":true,
              "args":{"type":"object","required":["query"],"properties":{"query":{"type":"string"},"limit":{"type":"integer","default":5}}}},
             "privateTask":{"allowedCallers":"agentOnly"}}
            """)!.AsObject());
        router.VersionOneCreated += surface => panel.Children.Add(surface.Root);
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        var create = JsonNode.Parse("""
            {"version":"1.0","createSurface":{"surfaceId":"demo","catalogId":"rows",
             "metadata":{"extensions":{"themeHint":{"kind":"local"}}},
             "dataModel":{"valid":true,"totals":{"count":3},"groups":[{"items":[{"id":"a","name":"Ada"},{"id":"b","name":"Bea"}]},{"items":[{"id":"c","name":"Cal"}]}]},
             "components":[{"id":"root","component":"Rows","body":{"componentId":"group","path":"/groups"}},
               {"id":"group","@catalogId":"rows","component":"Rows","body":{"componentId":"row","path":"items"}},
               {"id":"row","component":"RowButton","value":{"@path":"name"},"label":{"@path":"name"},
                "@checks":[{"condition":{"@path":"/valid"}}],"@metadata":{"extensions":{"tag":null}},"action":{"functionCall":{"@call":"search","args":{"query":{"@path":"name"}}}}}]}}
            """)!;
        router.Push(create.ToJsonString());
        Check(rows.Count == 3 && rows.Select(r => r.Node.Index).SequenceEqual(new int?[] { 0, 1, 0 }), "nested index");
        var row = rows[1];
        var snapshot = row.Describe()!;
        Check(snapshot.CatalogId == "rows" && JsonNode.DeepEquals(snapshot.Definition, rows[0].Describe()!.Definition) &&
            row.Node.FindComponent("group")?.CatalogId == "rows" && row.Node.FindComponent("missing") == null, "definition resolution");
        snapshot.Definition.Clear();
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"demo","components":[{"id":"row","component":"RowButton","label":"invalid"}]}}""");
        Check((string?)row.Describe()?.Definition["label"]?["@path"] == "name", "detached committed definition");
        Check(peer.Messages.Single()["error"] != null, "invalid update rejected");
        peer.Messages.Clear();
        var observed = ObserveRow(row.Node);
        CheckMetadata(row, create);
        await CheckCallsAsync(row);
        await CheckProgrammaticAsync(row);
        var constructed = CheckEvents(row);
        await CheckRetirementAsync(row, observed);
        await CheckReplacementAsync(create, constructed);
        await CheckBindingDiagnosticsAsync(create);
        Check(row.Describe() == null, "retired lookup");
        Console.WriteLine("External node: scoped data, index, definitions, local metadata, diagnostics, authored actions, agent calls and events passed");
    }

    private void Update(string path, JsonNode? value) => router.Push(new JsonObject
    {
        ["version"] = "1.0", ["updateDataModel"] = new JsonObject { ["surfaceId"] = "demo", ["path"] = path, ["value"] = value }
    }.ToJsonString());

    private List<ComponentData> ObserveRow(ComponentNode node)
    {
        var snapshot = node.Read(".").Value!.AsObject();
        snapshot.Clear();
        Check((string?)node.Read("id").Value == "b" && (int?)node.Read("/totals/count").Value == 3, "detached scoped reads");
        var observed = new List<ComponentData>();
        node.ObserveData("note", observed.Add);
        // A null write deletes an object key. Replace the parent to supply an explicit null.
        Update("/groups/0/items/1", JsonNode.Parse("""{"id":"b","name":"Bea","note":null}"""));
        Update("/groups/0/items/1/note", "ready");
        Check(observed.Select(v => v.State).SequenceEqual([ComponentDataState.Missing, ComponentDataState.Null, ComponentDataState.Value]) &&
            (string?)observed.Last().Value == "ready", "missing, null and present");
        node.Metadata!.Clear();
        Check(node.TryGetExtension("tag", out var tag) && tag == null && !node.TryGetExtension("other", out _), "null extension");
        Check(node.TryGetExtension("themeHint", out var hint, surface: true), "surface extension");
        hint!.AsObject().Clear();
        Check((string?)node.SurfaceMetadata!["extensions"]!["themeHint"]!["kind"] == "local", "detached metadata");

        return observed;
    }

    private void CheckMetadata(RowButton row, JsonNode create)
    {
        var node = row.Node;
        var other = rows[0].Node;
        int changes = 0;
        other.ObserveMetadata(value => { changes++; value?.Clear(); });
        var input = new JsonObject { ["extensions"] = new JsonObject { ["tag"] = "shared" } };
        Check(node.TrySetMetadata(input), "replace metadata");
        input.Clear();
        Check(other.TryGetExtension("tag", out var tag) && (string?)tag == "shared" &&
            !node.TrySetExtension("tag", "shared") && !node.TrySetExtension("bad key", null) &&
            !node.TrySetMetadata(new() { ["extra"] = true }) && changes == 2, "copy, validation and equality");
        Check(other.TryRemoveExtension("tag") && !other.TryRemoveExtension("tag") && node.Metadata == null &&
            node.TrySetExtension("tag", null) && other.TryGetExtension("tag", out tag) && tag == null &&
            row.Review() && changes == 5, "remove, null and shared review");
        var candidate = create["createSurface"]!["components"]![2]!.DeepClone();
        void Replace() => router.Push(new JsonObject { ["version"] = "1.0", ["updateComponents"] = new JsonObject
            { ["surfaceId"] = "demo", ["components"] = new JsonArray(candidate.DeepClone()) } }.ToJsonString());
        Replace();
        Check(!row.Retired && node.TryGetExtension("reviewed", out _) && changes == 5, "identical replay");
        candidate["label"] = "candidate";
        rejectMount = true;
        Replace();
        rejectMount = false;
        Check(!stagedWrite && stagedNotifications == 1 && node.TrySetExtension("review", true, surface: true) &&
            stagedNotifications == 1 && other.TryGetExtension("review", out _, surface: true) &&
            node.TryGetExtension("reviewed", out _) && (string?)row.Describe()?.Definition["label"]?["@path"] == "name" &&
            peer.Messages.Single()["error"] != null, "failed staging isolation");
        peer.Messages.Clear();
    }

    private void Reply(JsonObject request, JsonNode? value) => router.Push(new JsonObject
    {
        ["version"] = "1.0", ["agentFunctionResponse"] = new JsonObject
        {
            ["functionCallId"] = request["callAgentFunction"]!["functionCallId"]!.DeepClone(), ["value"] = value
        }
    }.ToJsonString());

    private async Task CheckCallsAsync(RowButton row)
    {
        var search = row.SubmitAsync();
        var request = peer.Messages.Single();
        Check((string?)request["callAgentFunction"]!["callFunction"]!["args"]!["query"] == "Bea", "authored arguments");
        Check((await rows[0].SubmitAsync()).Reason == DiagnosticReason.CallLimit &&
            diagnostics[rows[0]].Single().Reason == DiagnosticReason.CallLimit && diagnostics[row].Count == 0, "scoped capacity");
        Reply(request, new JsonArray("match"));
        var result = await search;
        Check(result.Succeeded && (string?)result.Value![0] == "match", "search answer");
        var empty = row.SubmitAsync();
        Reply(peer.Messages.Last(), null);
        Check(await empty is { Succeeded: true, Value: null }, "successful null");
        var timeout = row.SubmitAsync();
        clock.Expire();
        Check(await timeout is { Status: ComponentActionStatus.Failed, Reason: DiagnosticReason.Timeout }, "timeout");
        allow = false;
        int count = peer.Messages.Count;
        Check((await row.SubmitAsync()).Reason == DiagnosticReason.DisclosureDenied && !row.TrySelect("denied") &&
            diagnostics[row].Last().Reason == DiagnosticReason.DisclosureDenied && peer.Messages.Count == count, "denied disclosure");
        allow = true;
    }

    private async Task CheckProgrammaticAsync(RowButton row)
    {
        var node = row.Node;
        int count = peer.Messages.Count;
        foreach (var name in new[] { "unknown", "confirm", "rowLabel", "privateTask", "@index", "search", "lookup" })
            Check(!(await node.CallAgentAsync(name, new())).Succeeded, "denied " + name);
        Check(!(await node.CallAgentAsync("lookup", new() { ["query"] = 7 })).Succeeded &&
            !(await node.CallAgentAsync("search", new() { ["query"] = "q" }, catalogId: "unregistered")).Succeeded, "schema and catalog");
        var input = new JsonObject { ["query"] = "${name}" };
        activated = false;
        Check(!(await node.CallAgentAsync("lookup", input)).Succeeded, "activation");
        activated = true;
        Update("/valid", false);
        Check(!(await row.SearchAsync("blocked")).Succeeded, "checks");
        Update("/valid", true);
        allow = false;
        Check((await row.SearchAsync("blocked")).Reason == DiagnosticReason.DisclosureDenied, "disclosure");
        allow = true;
        peer.Accept = false;
        Check((await row.SearchAsync("blocked")).Reason == DiagnosticReason.PeerRejected, "refusal");
        peer.Accept = true;
        Check(peer.Messages.Count == count, "no unauthorized send");
        var lookup = node.CallAgentAsync("lookup", input, catalogId: "rows");
        var request = peer.Messages.Last();
        Check(input.Count == 1 && JsonNode.DeepEquals(request["callAgentFunction"]?["callFunction"],
            JsonNode.Parse("""{"@call":"lookup","catalogId":"rows","args":{"query":"${name}","limit":5}}""")), "literal and defaults");
        Check((await row.SearchAsync("busy")).Reason == DiagnosticReason.CallLimit, "shared capacity");
        Reply(request, null);
        Check(await lookup is { Succeeded: true, Value: null }, "programmatic null");
        var timeout = row.SearchAsync("timeout");
        clock.Expire();
        Check((await timeout).Reason == DiagnosticReason.Timeout, "programmatic timeout");
        using var source = new CancellationTokenSource();
        var obsolete = row.SearchAsync("old", source.Token);
        var old = peer.Messages.Last();
        source.Cancel();
        Check((await obsolete).Status == ComponentActionStatus.Cancelled, "cancel search");
        var current = row.SearchAsync("new");
        var latest = peer.Messages.Last();
        Reply(old, "obsolete");
        Reply(latest, "match");
        Reply(latest, "duplicate");
        Check((string?)latest["callAgentFunction"]?["callFunction"]?["args"]?["query"] == "new" &&
            (string?)(await current).Value == "match" && peer.Messages.Count == count + 4, "fresh result and no retries");
    }

    private JsonObject CheckEvents(RowButton row)
    {
        var node = row.Node;
        int count = peer.Messages.Count;
        peer.Accept = false;
        Check(!row.TrySelect("refused") && diagnostics[row].Last().Reason == DiagnosticReason.PeerRejected, "peer refusal");
        peer.Accept = true;
        Check(!node.TryDispatchEvent("bad", null, new() { ["invalid"] = true }) && peer.Messages.Count == count, "invalid metadata");
        var literal = JsonNode.Parse("""{"@path":"/totals","@call":"search"}""")!.AsObject();
        Check(node.TryDispatchEvent("literal", literal, null, "${name}") && peer.Messages.Count == count + 1 &&
            JsonNode.DeepEquals(peer.Messages.Last()["action"]!["context"], literal) &&
            (string?)peer.Messages.Last()["action"]!["userMessage"] == "${name}", "literal event details");
        Check(row.TrySelect("Pick"), "constructed action");
        return peer.Messages.Last();
    }

    private async Task CheckRetirementAsync(RowButton row, List<ComponentData> observed)
    {
        var node = row.Node;
        int notifications = 0;
        node.ObserveMetadata(_ => notifications++);
        var pending = row.SubmitAsync();
        var late = peer.Messages.Last();
        Update("/groups/0/items", JsonNode.Parse("""[{"id":"a","name":"Ada"}]"""));
        Check((await pending).Status == ComponentActionStatus.Cancelled && row.Retired && node.Index == null && row.Describe() == null &&
            node.Read(".").State == ComponentDataState.Retired && node.Metadata == null && node.SurfaceMetadata == null, "retired row");
        Check(!row.Review() && !node.TrySetMetadata(null, surface: true) &&
            rows.First(r => !r.Retired).Node.TrySetExtension("later", true) && notifications == 1, "observer cleanup");
        Reply(late, "late");
        Update("/groups/0/items", JsonNode.Parse("""[{"id":"a","name":"Ada"},{"id":"b","name":"Bea","note":"new"}]"""));
        Check(observed.Count == 3 && !row.TrySelect("stale") && peer.Messages.Last() == late, "retired observer and reply");

    }

    private async Task CheckReplacementAsync(JsonNode create, JsonObject constructed)
    {
        var previous = rows.Last();
        var retiring = previous.SearchAsync("retire");
        var retiringRequest = peer.Messages.Last();
        Check(previous.Node.TryGetExtension("reviewed", out _), "new occurrence inherits local edits");
        var definition = create["createSurface"]!["components"]![2]!.AsObject();
        definition["@metadata"]!["extensions"]!["tag"] = "new";
        void Replace() => router.Push(new JsonObject
        {
            ["version"] = "1.0", ["updateComponents"] = new JsonObject
            {
                ["surfaceId"] = "demo", ["components"] = new JsonArray(definition.DeepClone())
            }
        }.ToJsonString());
        Replace();
        Check((await retiring).Status == ComponentActionStatus.Cancelled, "replacement cancels search");
        Reply(retiringRequest, "obsolete");
        Check(previous.Retired && previous.Describe() == null &&
            (string?)rows.Last().Describe()?.Definition["@metadata"]?["extensions"]?["tag"] == "new" && rows.Last().Node.TryGetExtension("tag", out var updated) && (string?)updated == "new", "metadata replacement");
        Check(!rows.Last().Node.TryGetExtension("reviewed", out _) && rows.Last().Node.TryGetExtension("review", out _, true),
            "replacement resets only definition edits");
        definition["action"] = JsonNode.Parse("""{"event":{"name":"select","context":{"id":{"@path":"id"},"index":1},"userMessage":"Pick"}}""");
        Replace();
        var replacement = rows.Single(r => !r.Retired && r.Node.Index == 1);
        Check((await replacement.SubmitAsync(JsonNode.Parse("""{"extensions":{"origin":"row"}}""")!.AsObject())).Succeeded &&
            JsonNode.DeepEquals(constructed, peer.Messages.Last()), "constructed and authored event equivalence");
        var pending = replacement.SearchAsync("before reset");
        var old = peer.Messages.Last();
        router.ResetAll();
        router.Push(create.ToJsonString());
        Check((await pending).Status == ComponentActionStatus.Cancelled, "reset cancels pending");
        var fresh = rows.Last().SearchAsync("after reset");
        Reply(old, "obsolete");
        Reply(peer.Messages.Last(), "fresh");
        Check((string?)(await fresh).Value == "fresh", "surface reuse");
        router.ResetAll();
    }

    private async Task CheckBindingDiagnosticsAsync(JsonNode create)
    {
        var definition = create["createSurface"]!["components"]![2]!.AsObject();
        definition["id"] = "root";
        create["createSurface"]!["dataModel"]!["name"] = "ordinary";
        definition["label"] = JsonNode.Parse("""{"@path":"/missing"}""");
        create["createSurface"]!["components"] = new JsonArray(definition.DeepClone());
        router.Push(create.ToJsonString());
        Check(!rows.Last().Node.TryGetExtension("review", out _, true) && rows.First().Node.FindComponent("root") == null && rows.Last().Node.Index == null && diagnostics[rows.Last()].Any(d => d.Reason == DiagnosticReason.MissingData), "ordinary child missing binding");
        router.ResetAll();
        definition["label"] = JsonNode.Parse("""{"@call":"search","args":{"query":"secret"}}""");
        create["createSurface"]!["components"] = new JsonArray(definition.DeepClone());
        router.Push(create.ToJsonString());
        var bound = rows.Last();
        Check(!bound.Retired && diagnostics[bound].Single() == new RendererDiagnostic("binding", DiagnosticReason.Pending),
            "staged pending binding");
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bound.Node.ObserveDiagnostics(d =>
        {
            if (d == new RendererDiagnostic("binding", DiagnosticReason.EvaluationFailed)) failed.TrySetResult();
        });
        router.Push(new JsonObject
        {
            ["version"] = "1.0", ["agentFunctionResponse"] = new JsonObject
            {
                ["functionCallId"] = peer.Messages.Last()["callAgentFunction"]!["functionCallId"]!.DeepClone(),
                ["error"] = new JsonObject { ["code"] = "EXECUTION_ERROR", ["message"] = "private detail" }
            }
        }.ToJsonString());
        await failed.Task;
        router.ResetAll();
    }
}
