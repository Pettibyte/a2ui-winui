// UI RPC scenarios. Native Text, synthetic peer and stub container, check owner and action source.
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using TextRenderer = A2UI.WinUI.Rendering.Renderers.Text;

internal sealed class RpcUiTests : IVersionOnePeer
{
    private readonly List<JsonObject> _sent = [];
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);
    public bool TrySend(JsonObject envelope, JsonObject? metadata) { _sent.Add(envelope); return true; }

    internal static async Task RunAsync(StackPanel panel, string corpus)
    {
        foreach (var row in JsonNode.Parse(File.ReadAllText(Path.Combine(corpus, "rpc_ui.json")))!.AsArray())
        {
            var test = row!["case"]!;
            var key = $"{row["suite"]} {test["name"]}";
            try { await new RpcUiTests().ReplayAsync(panel, test); }
            catch (Exception ex) { throw new InvalidOperationException(key, ex); }
            NativeEvidence.Emit(new Receipt.Passed((string)row["suite"]!, (string)test["name"]!));
        }
    }

    private static void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); }
    private async Task ReplayAsync(StackPanel panel, JsonNode test)
    {
        var scenario = test["args"]!["uiBindingScenario"] ?? test["args"]!["uiActionFallbackScenario"]!;
        var expected = test["expect"]!.AsObject();
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new() { Peer = this, AllowDisclosure = (_, metadata) => metadata == null });
        var catalog = (string)scenario["catalogId"]!;
        router.ConfigureAgentRouting(catalog, null, allowUndeclared: true);
        var native = router.Catalog!;
        native.Register(catalog, "Text", TextRenderer.Factory);
        native.Register(catalog, "Column", new(_ => true, def => def["children"]!.AsArray().Select(n => (string)n!), (_, node) =>
        {
            var stack = new StackPanel();
            foreach (var child in node.Children) stack.Children.Add(child.View);
            return stack;
        }));
        native.Register(catalog, "TextField", new(_ => true, _ => [], (_, _) => new Border()));
        native.Register(catalog, "Probe", new(_ => true, _ => [], (_, _) => new Button()));
        foreach (var (name, function) in scenario["localFunctions"]?.AsObject() ?? [])
        {
            var effect = function!["effect"]!["setData"]!;
            native.RegisterAction(catalog, name, (data, _) => data.Write((string)effect["path"]!, effect["value"]));
        }
        VersionedSurface? surface = null;
        router.VersionedCreated += s => { surface = s; panel.Children.Add(s.Root); };
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        var components = scenario["components"]?.DeepClone() ?? new JsonArray(scenario["component"]?.DeepClone() ??
            new JsonObject { ["id"] = "root", ["component"] = "Probe" });
        router.Push(new JsonObject { ["version"] = "1.0", ["createSurface"] = new JsonObject
        {
            ["surfaceId"] = scenario["surfaceId"]!.DeepClone(), ["catalogId"] = catalog, ["components"] = components,
        } }.ToJsonString());
        var root = surface!.Tree!;
        var owner = scenario["observe"] is { } observe ? root.Children.Single(c => c.DefinitionId == (string?)observe["componentId"]) : root;
        var invocation = scenario["actionPayload"] is JsonObject action ? root.InvokeWithResultAsync(action, null) : null;
        if (expected.ContainsKey("initialValue")) Check(((TextBlock)owner.View).Text == "" && expected["initialValue"] == null, "pending text");
        if (expected.ContainsKey("validationResult")) Check(owner.Checks.Pending && !owner.Checks.IsValid, "pending check");
        var outbound = _sent.Single().DeepClone();
        var request = outbound["callAgentFunction"]!.AsObject();
        var id = (string)request["functionCallId"]!;
        request.Remove("functionCallId");
        Check(id.Length > 0 && JsonNode.DeepEquals(expected["outboundCall"], outbound), "outbound");
        var reply = new JsonObject { ["functionCallId"] = id };
        if (scenario["inboundResponseError"] is { } error) reply["error"] = error.DeepClone();
        else reply["value"] = scenario["inboundResponseValue"]?.DeepClone();
        router.Push(new JsonObject { ["version"] = "1.0", ["agentFunctionResponse"] = reply }.ToJsonString());
        if (invocation != null)
        {
            var result = await invocation.WaitAsync(Deadline);
            Check(result.Succeeded == !expected.ContainsKey("surfaceError"), "action completion");
            if (expected.ContainsKey("result")) Check(JsonNode.DeepEquals(result.Value, expected["result"]), "action answer");
        }
        else Check(!expected.ContainsKey("result"), "missing invocation");
        await owner.WhenSettledAsync().WaitAsync(Deadline);
        var drain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Check(panel.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => drain.SetResult()), "queue");
        await drain.Task.WaitAsync(Deadline);
        if (expected.ContainsKey("resolvedValue"))
            Check(JsonNode.DeepEquals(expected["resolvedValue"], owner.ValueOf("text")) &&
                ((TextBlock)owner.View).Text == ((string?)expected["resolvedValue"] ?? ""), "resolved text");
        if (expected["dataModel"] != null) Check(JsonNode.DeepEquals(surface.Data.Read("/"), expected["dataModel"]), "effects");
        if (expected["validationResult"] != null) Check(!owner.Checks.Pending && !owner.Checks.IsValid &&
            JsonNode.DeepEquals(expected["validationResult"], owner.Checks.Errors.Single().Details), "failed check");
        foreach (var (key, sibling) in expected["siblings"]?.AsObject() ?? [])
            Check(((TextBlock)root.Children.Single(n => n.DefinitionId == key).View).Text == (string?)sibling!["text"], "unaffected sibling");
        if (expected["surfaceError"] is { } fault)
        {
            var actual = _sent[1]["error"]!;
            Check(_sent.Count == 2 && (string?)fault["functionCallId"] == "$outboundCallId" &&
                (string?)actual["functionCallId"] == id && JsonNode.DeepEquals(actual["code"], fault["code"]), "surface error");
        }
        else Check(_sent.Count == 1, "unexpected error");
        router.ResetAll();
        Check(panel.Children.Count == 0 && router.Session!.PendingCount == 0, "teardown");
    }
}
