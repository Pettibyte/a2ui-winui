// Host catalog mount proof with internal rejection diagnostics. Run with A2UI_CARD=HostCatalogs.
// The card registers two host components in a host-owned catalog next to Basic and
// observes native output, pending slots, late fills and atomic setup failures.
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

internal static class HostCatalogCard
{
    private const string BasicId = "https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json";

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }

    private static JsonObject Schema() => JsonNode.Parse("""
        {
          "catalogId": "example",
          "protocolVersion": "1.0",
          "components": {
            "Frame": {
              "type": "object",
              "properties": {
                "component": { "const": "Frame" },
                "heading": { "$ref": "common_types.json#/$defs/Child" },
                "body": { "$ref": "common_types.json#/$defs/ChildList" }
              },
              "required": ["component", "heading", "body"]
            },
            "Caption": {
              "type": "object",
              "properties": {
                "component": { "const": "Caption" },
                "text": { "$ref": "common_types.json#/$defs/DynamicString" }
              },
              "required": ["component", "text"]
            }
          }
        }
        """)!.AsObject();

    // Keep exercising the internal explicit-plan adapter and its invalid callback controls.
    private static Catalog Adapter(JsonObject document, Dictionary<string, VersionOneComponent> components)
    {
        var catalog = Catalog.FromJson(document);
        foreach (var pair in components) catalog.Builders.Add(pair.Key, pair.Value);
        return catalog;
    }

    [CardTest("HostCatalogs")]
    internal static async Task RunAsync(StackPanel panel)
    {
        int created = 0, plans = 0, cleanups = 0, observerCalls = 0;
        bool failRow = false;
        var captions = new List<IComponentContext>();
        var snapshots = new List<IReadOnlyList<ChildView>>();
        var components = new Dictionary<string, VersionOneComponent>(StringComparer.Ordinal)
        {
            ["Frame"] = new((definition, context) =>
            {
                created++;
                var stack = new StackPanel();
                context.ObserveChildren(slots =>
                {
                    snapshots.Add(slots);
                    stack.Children.Clear();
                    foreach (var slot in slots) stack.Children.Add(slot.View);
                });
                return stack;
            }, ChildSlots: _ => { plans++; return ["/heading", "/body"]; }),
            ["Caption"] = new((definition, context) =>
            {
                captions.Add(context);
                context.OnDispose(() => cleanups++);
                if (failRow) throw new InvalidOperationException("private staging detail");
                var label = new TextBlock();
                context.Bind(definition["text"], value => label.Text = value?.ToString() ?? "");
                return label;
            }),
        };

        // Invalid input fails synchronously and leaves the router unconfigured for a corrected attempt.
        using (var broken = A2UIRouter.Create(panel.DispatcherQueue))
        {
            ArgumentException? invalid = null;
            try
            {
                // The same catalogId twice is a duplicate registration.
                broken.EnableVersionOne(new VersionOneHost
                {
                    Catalogs = [BasicCatalog.V1, Adapter(Schema(), components), Adapter(Schema(), components)],
                });
            }
            catch (ArgumentException error) { invalid = error; }
            Check(invalid != null && invalid.Message.Contains("duplicates the catalogId"), "duplicate catalog rejected");
            Check(broken.Catalog == null && broken.Session == null, "failed setup leaves the router unconfigured");
            broken.EnableVersionOne(new VersionOneHost { Catalogs = [BasicCatalog.V1, Adapter(Schema(), components)] });
            Check(broken.Catalog != null, "corrected setup succeeds");
        }

        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new VersionOneHost { Catalogs = [BasicCatalog.V1, Adapter(Schema(), components)] });
        Check(created == 0, "setup never invokes view factories");
        // Mutate the host's original inputs after enable; the snapshot must not change.
        components.Remove("Caption");
        components["Intruder"] = new VersionOneComponent((_, _) => null!, null, null);

        VersionOneView? surface = null;
        SurfaceFault? rejected = null;
        router.VersionOneCreated += current => { surface = current; panel.Children.Add(current.Root); };
        router.Rejected += fault => rejected ??= fault;

        // One tree mixes host selection and an explicit Basic component. cap2 is a pending slot.
        router.Push("""
            {"version":"1.0","createSurface":{"surfaceId":"demo","catalogId":"example","dataModel":{"rows":[{"name":"Ada"},{"name":"Lin"}]},"components":[{"id":"root","component":"Frame","heading":"title","body":["cap1","cap2"]},{"id":"cap1","component":"Caption","text":{"@path":"rows/0/name"}},{"id":"title","component":"Text","@catalogId":"BASICID","text":"Names"}]}}
            """.Replace("BASICID", BasicId));
        Check(surface != null && rejected == null,
            $"host surface mounted: surface={surface != null} rejected={rejected?.Code}/{rejected?.Message}/{rejected?.Path}");
        var stack = (StackPanel)((Border)surface!.Root).Child;
        Check(created == 1, "one occurrence owns one view");
        Check(plans == 1, $"one plan per definition, observed {plans}");
        Check(stack.Children.Count == 3 && stack.Children[0] is TextBlock { Text: "Names" }, "Basic heading renders first");
        Check(stack.Children[1] is TextBlock { Text: "Ada" }, "host caption binds its resolved value");
        Check(stack.Children[2] is Border { Child: null } && snapshots[^1][2].Pending, "pending child occupies its position inertly");
        Check(snapshots[^1].Select(view => view.Slot).SequenceEqual(["/heading", "/body", "/body"]), "slot pointers repeat for list items");

        // A late fill replaces the inert view in place; the parent re-arranges from the snapshot.
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"demo","components":[{"id":"cap2","component":"Caption","text":"Second"}]}}""");
        Check(rejected == null && stack.Children.Count == 3, "late fill accepted");
        Check(stack.Children[2] is Border { Child: TextBlock { Text: "Second" } } && !snapshots[^1][2].Pending,
            "filled slot presents its stable container");

        // A model change reaches the host binding without feedback loops.
        router.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"demo","path":"/rows/0/name","value":"Lin"}}""");
        Check(stack.Children[1] is TextBlock { Text: "Lin" }, "binding follows the model");

        // An unknown catalog on another router is never resolved.
        using (var isolated = A2UIRouter.Create(panel.DispatcherQueue))
        {
            isolated.EnableVersionOne(new VersionOneHost());
            VersionOneView? leaked = null;
            isolated.VersionOneCreated += current => leaked = current;
            isolated.Push("""{"version":"1.0","createSurface":{"surfaceId":"elsewhere","catalogId":"example"}}""");
            Check(leaked == null, "another router cannot resolve the additions");
        }

        // A template slot expands at its position in model order. Each row owns a distinct
        // occurrence, resolves its binding in its own scope, and repeats the source pointer.
        router.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"demo","path":"/rows","value":[{"name":"Ada"},{"name":"Lin"}]}}""");
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"demo","components":[{"id":"root","component":"Frame","heading":"title","body":{"componentId":"cap1","path":"/rows"}},{"id":"cap1","component":"Caption","text":{"@path":"name"}}]}}""");
        Check(rejected == null, $"template slot accepted: {rejected?.Code}/{rejected?.Message}");
        var expanded = (StackPanel)((Border)surface!.Root).Child;
        Check(expanded.Children.Count == 3 && expanded.Children[0] is TextBlock { Text: "Names" }, "heading stays first");
        Check(expanded.Children[1] is TextBlock { Text: "Ada" } && expanded.Children[2] is TextBlock { Text: "Lin" },
            "template expands in model order with row-scoped bindings");
        Check(snapshots[^1].Select(view => view.Slot).SequenceEqual(["/heading", "/body", "/body"]),
            "template pointer repeats for rows");

        var secondRow = captions[^1];
        var name = JsonNode.Parse("""{"@path":"name"}""")!.AsObject();
        Check(secondRow.TryWrite(name, "Grace") && expanded.Children[2] is TextBlock { Text: "Grace" }
            && expanded.Children[1] is TextBlock { Text: "Ada" }, "relative write changes only its own row");
        secondRow.Bind(name, _ =>
        {
            if (++observerCalls > 1) throw new InvalidOperationException("private observer detail");
        });
        Check(secondRow.TryWrite(name, "Lin") && secondRow.TryWrite(name, "Lin2") && observerCalls == 2,
            "a failed observer stops without blocking other writes");

        // Rejected growth must release staged leases and permit the same revision to retry.
        int before = cleanups;
        failRow = true;
        router.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"demo","path":"/rows","value":[{},{},{}]}}""");
        failRow = false;
        Check(rejected != null && !rejected.Message.Contains("private") && cleanups == before + 1
            && expanded.Children.Count == 3 && expanded.Children[2] is TextBlock { Text: "Lin2" },
            "failed growth preserves the previous tree and releases the rejected row");
        rejected = null;
        // Model growth appends rows at the template slot; shrink releases them.
        router.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"demo","path":"/rows","value":[{"name":"Ada"},{"name":"Lin"},{"name":"Cy"}]}}""");
        Check(rejected == null && expanded.Children.Count == 4 && expanded.Children[3] is TextBlock { Text: "Cy" },
            "template grows with the model");
        router.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"demo","path":"/rows","value":[{"name":"Ada"}]}}""");
        Check(rejected == null && expanded.Children.Count == 2 && expanded.Children[1] is TextBlock { Text: "Ada" },
            "template shrinks and releases removed rows");

        Check(secondRow.Lifetime.IsCancellationRequested && !secondRow.TryWrite(name, "stale"), "removed rows cannot write");
        Check(plans == 2, "model writes reuse the committed child plan");

        // Slot pointers that are not declared child fields, or repeat, fail atomically.
        using (var crossed = A2UIRouter.Create(panel.DispatcherQueue))
        {
            crossed.EnableVersionOne(new VersionOneHost { Catalogs = [BasicCatalog.V1, Adapter(Schema(),
                new Dictionary<string, VersionOneComponent>(StringComparer.Ordinal)
                {
                    ["Frame"] = new((_, _) => null!, _ => ["/heading", "/heading"], null),
                    ["Caption"] = new((_, _) => null!, _ => ["/text"], null),
                })] });
            SurfaceFault? firstFault = null;
            var crossedFaults = new List<SurfaceFault>();
            var mounted = false;
            crossed.Rejected += fault => { crossedFaults.Add(fault); firstFault ??= fault; };
            crossed.VersionOneCreated += _ => mounted = true;
            crossed.Push("""{"version":"1.0","createSurface":{"surfaceId":"crossed","catalogId":"example","components":[{"id":"root","component":"Caption","text":"x"}]}}""");
            Check(crossedFaults.Count == 1 && crossedFaults[0].Code == "VALIDATION_FAILED"
                && crossedFaults[0].Message.Contains("declared child field"), "invented slot pointer rejected");
            crossed.Push("""{"version":"1.0","createSurface":{"surfaceId":"dup","catalogId":"example","components":[{"id":"root","component":"Frame","heading":"t","body":[]}]}}""");
            Check(crossedFaults.Count == 2 && crossedFaults[1].Message.Contains("Duplicate child slot pointer"),
                "duplicate slot pointer rejected");
            Check(!mounted && firstFault != null, "invalid slot plans never reach native creation");
        }

        // Reset preserves the registration snapshot for a corrected attempt.
        router.ResetAll();
        surface = null;
        rejected = null;
        router.Push("""
            {"version":"1.0","createSurface":{"surfaceId":"again","catalogId":"example","components":[{"id":"root","component":"Frame","heading":"title","body":[]},{"id":"title","component":"Text","@catalogId":"BASICID","text":"Names"}]}}
            """.Replace("BASICID", BasicId));
        Check(surface != null && rejected == null, "reset preserves registration");

        router.SurfaceDeleted += (_, _) => { panel.Children.Clear(); surface = null; };
        router.Push("""{"version":"1.0","deleteSurface":{"surfaceId":"again"}}""");
        router.Dispose();
        panel.Children.Clear();
        RejectInvalidCandidates(panel);
        PublicCatalogs(panel);
        await ReplayCatalogAsync(panel, import: false);
        await ReplayCatalogAsync(panel, import: true);
        InboundAuthority(panel);
        await RowActionsAsync(panel);
        NativeEvidence.Emit(new Receipt.Check("host-catalogs"));
    }

    private static void RejectInvalidCandidates(StackPanel panel)
    {
        var schema = Schema();
        schema["components"]!["Frame"]!["allowedChildren"] = new JsonArray("Caption");
        schema["components"]!["Caption"]!["allowedParents"] = new JsonArray("Frame");
        var foreign = new TextBlock();
        var owner = new Border { Child = foreign };
        var cached = new TextBlock();
        var contexts = new List<IComponentContext>();
        int released = 0;
        var components = new Dictionary<string, VersionOneComponent>
        {
            ["Frame"] = new((_, context) =>
            {
                var stack = new StackPanel();
                context.ObserveChildren(children =>
                {
                    stack.Children.Clear();
                    foreach (var item in children) stack.Children.Add(item.View);
                });
                return stack;
            }, _ => ["/heading", "/body"]),
            ["Caption"] = new((definition, context) =>
            {
                contexts.Add(context);
                context.OnDispose(() => released++);
                var label = (string?)definition["@metadata"]?["extensions"]?["label"];
                return (string?)definition["text"] switch
                {
                    "missing" => null!,
                    "parented" => foreign,
                    "cached" => cached,
                    _ => new TextBlock { Text = label ?? "" },
                };
            }),
        };
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new VersionOneHost { Catalogs = [BasicCatalog.V1, Adapter(schema, components)] });
        string? fault = null;
        router.Rejected += failure => fault = failure.Code;
        // Keep this tree off-window so WinUI cannot retain a XamlRoot on retired children.
        var published = new List<FrameworkElement>();
        router.VersionOneCreated += surface => published.Add(surface.Root);
        router.Push("""{"version":"1.0","createSurface":{"surfaceId":"bad","catalogId":"example","components":[{"id":"root","component":"Caption","text":"invalid"}]}}""");
        Check(fault == "UNALLOWED_PARENT" && contexts.Count == 0 && published.Count == 0, "Surface parent checked before creation");
        fault = null;
        router.Push("""{"version":"1.0","createSurface":{"surfaceId":"tree","catalogId":"example","components":[{"id":"root","component":"Frame","heading":"title","body":[]},{"id":"title","component":"Caption","text":"cached"}]}}""");
        var root = (Border)published.Single();
        var original = (StackPanel)root.Child;
        Check(fault == null && original.Children.Single() == cached, "valid child mounted");
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"tree","components":[{"id":"title","component":"Frame","heading":"next","body":[]}]}}""");
        Check(fault == "UNALLOWED_CHILD" && contexts.Count == 1, "parent rejects incompatible replacement");

        void Replace(string text) => router.Push("""
            {"version":"1.0","updateComponents":{"surfaceId":"tree","components":[{"id":"title","component":"Caption","text":"VALUE"}]}}
            """.Replace("VALUE", text));
        fault = null;
        Replace("fresh");
        Check(fault == null && contexts.Count == 2 && released == 1 && contexts[0].Lifetime.IsCancellationRequested,
            "valid replacement releases original occurrence");
        var live = root.Child;
        // Detach the retired element so only the renderer's freshness check can reject reuse.
        original.Children.Clear();
        Check(cached.Parent == null && cached.XamlRoot == null, "retired view is unparented");
        foreach (var invalid in new[] { "missing", "parented", "cached" })
        {
            fault = null;
            int before = released;
            Replace(invalid);
            Check(fault == "VALIDATION_FAILED" && released == before + 1 && contexts[^1].Lifetime.IsCancellationRequested &&
                !contexts[1].Lifetime.IsCancellationRequested && root.Child == live && owner.Child == foreign,
                $"invalid {invalid} view rejected without disturbing live or foreign trees");
        }
        fault = null;
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"tree","components":[{"id":"title","component":"Caption","text":"fresh","@metadata":{"extensions":{"label":"updated"}}}]}}""");
        Check(fault == null && ((StackPanel)root.Child).Children.Single() is TextBlock { Text: "updated" },
            "a metadata-only edit reaches the host factory");
        router.Dispose();
        Check(released == contexts.Count, "each candidate released exactly once");
        panel.Children.Clear();
    }

    private sealed class Peer : IVersionOnePeer
    {
        internal readonly List<(JsonObject Envelope, JsonObject? Model)> Sends = [];

        public bool TrySend(JsonObject envelope, JsonObject? metadata)
        {
            Sends.Add((envelope, metadata));
            return true;
        }
    }

    private static void PublicCatalogs(StackPanel panel)
    {
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        var peer = new Peer();
        var nodes = new List<ComponentNode>();
        int cleanup = 0, calls = 0;
        var caption = new ComponentImplementation("Caption",
            ComponentSchema.Object([Property.DynamicString("text")]), node =>
            {
                nodes.Add(node);
                node.OnDispose(() => cleanup++);
                var view = new TextBlock();
                node.Props.Observe("text", value => view.Text = value?.ToString() ?? "");
                return view;
            });
        var frame = new ComponentImplementation("Frame",
            ComponentSchema.Object([Property.Child("heading"), Property.ChildList("body")]), node =>
            {
                var stack = new StackPanel();
                node.ObserveChildren(children =>
                {
                    stack.Children.Clear();
                    stack.Children.Add(children.Single("heading").View);
                    foreach (var child in children.List("body")) stack.Children.Add(child.View);
                });
                return stack;
            });
        var combined = BasicCatalog.V1.Derive("combined",
            [Catalog.Keep("Text"), Catalog.Add(caption), Catalog.Add(frame)], [Catalog.Keep("formatNumber")]);
        router.EnableVersionOne(new VersionOneHost
        {
            Catalogs = [combined], Peer = peer, AllowDisclosure = (_, _) => true, AgentRouting = AgentRoutingMode.ExplicitOnly,
        });
        var mounted = new Dictionary<string, Border>();
        router.VersionOneCreated += surface => mounted.Add(surface.SurfaceId, (Border)surface.Root);
        router.Push("""
            {"version":"1.0","createSurface":{"surfaceId":"old","catalogId":"combined","dataModel":{"rows":[]},"components":[{"id":"root","component":"Frame","body":{"componentId":"row","path":"/rows"},"heading":"title"},{"id":"row","component":"Caption","text":{"@path":"name"}},{"id":"title","component":"Text","text":{"@call":"formatNumber","args":{"value":25}}}]}}
            """);
        var stack = (StackPanel)mounted["old"].Child;
        Check(stack.Children.Count == 1 && stack.Children[0] is TextBlock { Text: "25" }, "retained Basic builder and function");
        router.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"old","path":"/rows","value":[{"name":"Ada"}]}}""");
        var row = nodes.Single();
        Check(row.Props.TryGetValue("text", out var value) && (string?)value == "Ada" &&
            row.Props.TryWrite("text", "Lin") && stack.Children[1] is TextBlock { Text: "Lin" }, "named scoped property");
        var before = router.GetRendererCapabilities();
        Check(before["1.0"]!["supportedCatalogIds"]!.AsArray().Count == 1 &&
            before["1.0"]!["inlineCatalogs"] == null, "explicit set and no inline by default");
        bool failed = false;
        try { router.AddCatalog(Catalog.FromJson(Schema())); }
        catch (ArgumentException) { failed = true; }
        Check(failed && JsonNode.DeepEquals(before, router.GetRendererCapabilities()), "missing builder leaves live set unchanged");
        var function = JsonNode.Parse("""{"returnType":"string","allowedCallers":"rendererOrAgent"}""")!.AsObject();
        var extra = new Catalog("example", [caption], [new("read", function, _ => { calls++; return "ready"; })]);
        router.AddCatalog(extra);
        failed = false;
        try { router.AddCatalog(extra); }
        catch (ArgumentException) { failed = true; }
        var after = router.GetRendererCapabilities(true);
        Check(failed && after["1.0"]!["inlineCatalogs"]!.AsArray().Count == 2 &&
            after["1.0"]!["supportedCatalogIds"]!.AsArray().Count == 2, "duplicate is atomic");
        after["1.0"]!["inlineCatalogs"]![1]!["components"] = null;
        Check(router.GetRendererCapabilities(true)["1.0"]!["inlineCatalogs"]![1]!["components"] != null &&
            peer.Sends.Count == 0, "capabilities are detached and local");
        const string update = """
            {"version":"1.0","updateComponents":{"surfaceId":"TARGET","components":[{"id":"root","component":"Caption","@catalogId":"example","text":{"@call":"read","catalogId":"example"}}]}}
            """;
        router.Push(update.Replace("TARGET", "old"));
        Check(mounted["old"].Child == stack && calls == 0 && !row.Lifetime.IsCancellationRequested, "old snapshot rejects late entry");
        router.Push("""{"version":"1.0","createSurface":{"surfaceId":"fresh","catalogId":"combined"}}""");
        router.Push(update.Replace("TARGET", "fresh"));
        Check(mounted["fresh"].Child is TextBlock { Text: "ready" } && calls == 1, "new surface sees addition");
        const string inbound = """
            {"version":"1.0","callRendererFunction":{"functionCallId":"TARGET","surfaceId":"TARGET","callFunction":{"catalogId":"example","@call":"read"}}}
            """;
        router.Push(inbound.Replace("TARGET", "old"));
        Check(calls == 1, "old scoped inbound call denied");
        router.Push(inbound.Replace("TARGET", "fresh"));
        Check(calls == 2, "new scoped inbound call accepted");
        router.AddCatalog(new Catalog("partial", functions: [new("unknown", function)]));
        Check(JsonNode.DeepEquals(router.GetRendererCapabilities()["1.0"]!["supportedCatalogIds"],
            after["1.0"]!["supportedCatalogIds"]), "declaration alone is not advertised");
        router.ResetAll();
        Check(row.Lifetime.IsCancellationRequested && !row.Props.TryWrite("text", "stale") && cleanup == 2,
            "reset retires both rows exactly once");
        Check(router.GetRendererCapabilities()["1.0"]!["supportedCatalogIds"]!.AsArray().Count == 2, "reset retains registration");
    }

    // Replay identical messages against code-defined and document-backed implementations.
    private static async Task ReplayCatalogAsync(StackPanel panel, bool import)
    {
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        var peer = new Peer();
        bool active = false;
        int executions = 0, cleanups = 0;
        var rows = new List<ComponentNode>();
        FrameworkElement BuildRow(ComponentNode node)
        {
            if (!node.Props.TryGetValue("text", out var initial) || (string?)initial != "Ada")
                throw new InvalidOperationException("Expected the initial resolved property before building.");
            rows.Add(node);
            node.OnDispose(() => cleanups++);
            var view = new TextBlock();
            node.Props.Observe("text", value => view.Text = value?.ToString() ?? "");
            return view;
        }
        static FrameworkElement BuildList(ComponentNode node)
        {
            var stack = new StackPanel();
            node.ObserveChildren(children =>
            {
                stack.Children.Clear();
                foreach (var item in children.List("items")) stack.Children.Add(item.View);
            });
            return stack;
        }
        var action = JsonNode.Parse("""{"$ref":"common_types.json#/$defs/Action"}""")!.AsObject();
        var lookup = JsonNode.Parse("""{"returnType":"string","requiresUserActivation":true}""")!.AsObject();
        JsonNode? Execute(JsonObject _) { executions++; return "ok"; }
        var catalog = new Catalog("portable", [
            new("Rows", ComponentSchema.Object([Property.ChildList("items")]), BuildList),
            new("Input", ComponentSchema.Object([Property.DynamicString("text"),
                new("edit", action), new("lookup", action)]), BuildRow)],
            [new("edit", lookup, Execute), new("lookup", lookup, AgentRoute: args => args.Count == 0)]);
        if (import)
            catalog = Catalog.FromJson(catalog.ToJson()).WithComponent("Input", BuildRow).WithComponent("Rows", BuildList)
                .WithFunction("edit", Execute).WithFunction("lookup", agentRoute: args => args.Count == 0);
        router.EnableVersionOne(new VersionOneHost
        {
            Catalogs = [catalog], Peer = peer, AllowDisclosure = (_, _) => true, HasUserActivation = _ => active,
        });
        Border? root = null;
        router.VersionOneCreated += view => root = (Border)view.Root;
        router.Push("""
            {"version":"1.0","createSurface":{"surfaceId":"list","catalogId":"portable","dataModel":{"items":[{"name":"Ada"}]},"components":[{"id":"root","component":"Rows","items":{"componentId":"row","path":"/items"}}]}}
            """);
        const string update = """
            {"version":"1.0","updateComponents":{"surfaceId":"list","components":[{"id":"row","component":"Input","text":{"@path":"name"},"edit":{"functionCall":{"@call":"edit"}},"lookup":{"functionCall":{"@call":"lookup"}}}]}}
            """;
        Check(((StackPanel)root!.Child).Children.Single() is Border, "late template reference starts pending");
        router.Push(update);
        var old = rows.Single();
        Check(old.Props.TryWrite("text", "Lin") && ((StackPanel)root.Child).Children.Single() is TextBlock { Text: "Lin" },
            "late row accepts scoped write");
        Check(!await old.InvokeAsync("edit") && executions == 0, "no activation denies local handler");
        active = true;
        Check(await old.InvokeAsync("edit") && executions == 1, "activated local action");
        var pending = old.InvokeAsync("lookup");
        Check(!pending.IsCompleted && peer.Sends[^1].Envelope.ContainsKey("callAgentFunction"), "catalog route started");
        router.Push(update.Replace("\"@path\":\"name\"", "\"@path\":\"missing\""));
        Check(!old.Lifetime.IsCancellationRequested && cleanups == 0, "failed replacement retained original");
        router.Push(update.Replace("{\"@path\":\"name\"}", "\"Ada\""));
        Check(rows.Count == 2 && old.Lifetime.IsCancellationRequested && !await pending &&
            !old.Props.TryWrite("text", "stale") && cleanups == 1, "replacement fences old row and pending action");
        router.ResetAll();
        Check(cleanups == 2, "each mounted row cleaned up once");
    }

    private static void InboundAuthority(StackPanel panel)
    {
        var schema = JsonNode.Parse("""
            {"catalogId":"example","protocolVersion":"1.0","functions":{
              "lookup":{"type":"object","properties":{"@call":{"const":"lookup"}},"required":["@call"],
                        "returnType":"string","allowedCallers":"rendererOnly","requiresUserActivation":true},
              "local":{"type":"object","properties":{"@call":{"const":"local"}},"required":["@call"],"returnType":"string"},
              "needsArgs":{"type":"object","properties":{"@call":{"const":"needsArgs"},"args":{"type":"object"}},
                           "required":["@call","args"],"returnType":"string","allowedCallers":"rendererOrAgent"},
              "read":{"type":"object","properties":{"@call":{"const":"read"}},"required":["@call"],
                      "returnType":"string","allowedCallers":"agentOnly"}}}
            """)!.AsObject();
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        var peer = new Peer();
        router.EnableVersionOne(new VersionOneHost
        {
            Catalogs = [BasicCatalog.V1, Adapter(schema, new Dictionary<string, VersionOneComponent>())],
            Peer = peer, AllowDisclosure = (_, _) => true,
        });
        var executed = new List<string>();
        foreach (var name in new[] { "lookup", "local", "undeclared", "needsArgs", "read" })
        {
            router.RegisterAgentCallable("example", name, _ => true, (_, _) =>
            {
                executed.Add(name);
                return ValueTask.FromResult<JsonNode?>("ok");
            });
            router.Push("""
                {"version":"1.0","callRendererFunction":{"functionCallId":"NAME","callFunction":{"catalogId":"example","@call":"NAME"}}}
                """.Replace("NAME", name));
            if (name != "read")
                Check(executed.Count == 0 && (string?)peer.Sends[^1].Envelope["rendererFunctionResponse"]?["functionCallId"] == name &&
                    (string?)peer.Sends[^1].Envelope["rendererFunctionResponse"]?["error"]?["code"]
                    == "INVALID_FUNCTION_CALL", "host declaration denies inbound " + name);
        }
        Check(executed.SequenceEqual(["read"]), "explicit agent handler remains callable");
    }

    private static async Task RowActionsAsync(StackPanel panel)
    {
        var schema = Schema();
        schema["components"]!["Caption"]!["allOf"] = JsonNode.Parse("""[{"$ref":"common_types.json#/$defs/Checkable"}]""");
        schema["functions"] = JsonNode.Parse("""
            {"lookup":{"type":"object","properties":{"@call":{"const":"lookup"}},"required":["@call"],
                       "returnType":"string","allowedCallers":"rendererOnly","requiresUserActivation":true}}
            """);
        var select = JsonNode.Parse("""{"event":{"name":"select","context":{"who":{"@path":"name"}}}}""")!.AsObject();
        var rows = new List<IComponentContext>();
        var checks = new Dictionary<IComponentContext, List<(bool Pending, bool Valid)>>();
        var components = new Dictionary<string, VersionOneComponent>
        {
            ["Frame"] = new((_, context) =>
            {
                var stack = new StackPanel();
                context.ObserveChildren(slots =>
                {
                    stack.Children.Clear();
                    foreach (var slot in slots) stack.Children.Add(slot.View);
                });
                return stack;
            }, _ => ["/heading", "/body"]),
            ["Caption"] = new((_, context) =>
            {
                rows.Add(context);
                checks[context] = [];
                context.ObserveChecks((pending, valid) => checks[context].Add((pending, valid)));
                Check(context.InvokeAsync(select) is { IsCompletedSuccessfully: true, Result: false } &&
                    !context.TryWrite(new JsonObject { ["@path"] = "name" }, "staged"), "staging is inert");
                return new TextBlock();
            }),
        };
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        var peer = new Peer();
        bool disclose = false;
        FrameworkElement? active = null;
        router.EnableVersionOne(new VersionOneHost
        {
            Catalogs = [BasicCatalog.V1, Adapter(schema, components)],
            Peer = peer,
            AllowDisclosure = (_, _) => disclose,
            AllowModelSync = id => id == "actions",
            HasUserActivation = view => view == active,
        });
        router.DeclareAgentFunction("example", "lookup", args => args.Count == 0);
        router.VersionOneCreated += surface => panel.Children.Add(surface.Root);
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        const string create = """
            {"version":"1.0","createSurface":{"surfaceId":"actions","catalogId":"example","sendDataModel":true,
              "dataModel":{"rows":[{"name":"Ada","valid":true},{"name":"Lin","valid":false}]},
              "components":[{"id":"root","component":"Frame","heading":"pending","body":{"componentId":"row","path":"/rows"}},
                {"id":"row","component":"Caption","text":{"@path":"name"},"@checks":[{"condition":{"@path":"valid"}}]}]}}
            """;
        router.Push(JsonNode.Parse(create)!.ToJsonString());
        Check(rows.Count == 2 && panel.Children.Count == 1 && peer.Sends.Count == 0, "action rows mounted");
        var second = rows[1];
        Check(checks[rows[0]].SequenceEqual([(false, true)]) && checks[second].SequenceEqual([(false, false)]),
            "each factory observes its initial row check");
        disclose = true;
        Check(!await second.InvokeAsync(select) && peer.Sends.Count == 0, "blocking check prevents dispatch");
        Check(second.TryWrite(new JsonObject { ["@path"] = "valid" }, true) && checks[second][^1] == (false, true),
            "row check follows its binding");
        disclose = false;
        Check(!await second.InvokeAsync(select) && peer.Sends.Count == 0, "denied disclosure never reaches peer");
        disclose = true;
        var metadata = JsonNode.Parse("""{"extensions":{"origin":"card"}}""")!.AsObject();
        Check(second.TryWrite(new JsonObject { ["@path"] = "name" }, "Grace") &&
            await second.InvokeAsync(select, metadata), "peer accepted selection");
        var (message, model) = peer.Sends.Single();
        var action = message["action"]!;
        Check((string?)action["surfaceId"] == "actions" && (string?)action["sourceComponentId"] == "row" &&
            (string?)action["context"]!["who"] == "Grace" && JsonNode.DeepEquals(action["metadata"], metadata) &&
            (string?)model!["a2uiRendererDataModel"]!["surfaces"]!["actions"]!["rows"]![1]!["name"] == "Grace",
            "dispatch resolves current row, definition ID, metadata and approved model");

        var stack = (StackPanel)((Border)panel.Children[0]).Child;
        var lookup = JsonNode.Parse("""{"functionCall":{"@call":"lookup"}}""")!.AsObject();
        active = (FrameworkElement)stack.Children[1];
        Check(!await second.InvokeAsync(lookup) && !peer.Sends.Any(s => s.Envelope.ContainsKey("callAgentFunction")),
            "another row's activation grants no authority");
        active = (FrameworkElement)stack.Children[2];
        var pending = second.InvokeAsync(lookup);
        Check(!pending.IsCompleted && peer.Sends[^1].Envelope.ContainsKey("callAgentFunction"), "activated row starts lookup");
        int sent = peer.Sends.Count;
        router.Push("""{"version":"1.0","deleteSurface":{"surfaceId":"actions"}}""");
        router.Push(JsonNode.Parse(create)!.ToJsonString());
        Check(rows.Count == 4 && second.Lifetime.IsCancellationRequested && !await pending &&
            !await second.InvokeAsync(select) && peer.Sends.Count == sent, "deletion cancels lookup and fences reused IDs");
        Check(await rows[2].InvokeAsync(select) && peer.Sends.Count == sent + 1, "new occurrence can act");
        router.ResetAll();
        panel.Children.Clear();
    }
}