// Public-only sample library. The same catalog must respect each router's activation policy.
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using Microsoft.UI.Xaml.Controls;
using RendererSample.Controls;

internal static class ExternalCatalogTests
{
    private sealed class RecordingPeer : IVersionOnePeer
    {
        internal List<JsonObject> Messages { get; } = [];

        public bool TrySend(JsonObject envelope, JsonObject? metadata)
        {
            Messages.Add(envelope);
            return true;
        }
    }

    private static void CheckEvents(StackPanel panel, string create)
    {
        var peer = new RecordingPeer();
        var rows = new List<RowButton>();
        var diagnostics = new List<RendererDiagnostic>();
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new()
        {
            Catalogs = [RowButton.CreateCatalog(rows.Add)], Peer = peer, Diagnostic = diagnostics.Add,
            AllowDisclosure = (message, _) => (string?)message["action"]?["context"]?["row_id"] != "private"
        });
        router.VersionOneCreated += surface => panel.Children.Add(surface.Root);
        router.Push(JsonNode.Parse(create)!.ToJsonString());
        if (!rows[0].TrySendCommand("view", "location-123") ||
            !rows[1].TrySendCommand("edit", "location-456") ||
            !rows[1].TrySendCommand("dismiss") || peer.Messages.Count != 3)
            throw new InvalidOperationException("External command enqueue");
        CheckEvent(0, "view", """{"row_id":"location-123"}""");
        CheckEvent(1, "edit", """{"row_id":"location-456"}""");
        CheckEvent(2, "dismiss", "{}");
        if (rows[0].TrySendCommand("view", "private") || rows[0].TrySendCommand(" ") || peer.Messages.Count != 3)
            throw new InvalidOperationException("Denied command reached peer");
        if (!diagnostics.Contains(new("action", DiagnosticReason.DisclosureDenied)) ||
            router.Capacity != new SessionCapacity(16384, 16384, 0))
            throw new InvalidOperationException("Local denial or capacity missing");
        panel.Children.Clear();
        router.Dispose();
        if (!rows[1].Retired || rows[1].TrySendCommand("edit", "location-456") || peer.Messages.Count != 3)
            throw new InvalidOperationException("Disposed command source retained authority");
        Console.WriteLine("External events: row IDs, dismissal, denial and disposal passed");

        void CheckEvent(int index, string name, string context)
        {
            var message = peer.Messages[index];
            if ((string?)message["version"] != "1.0" || message["action"] is not JsonObject action ||
                (string?)action["surfaceId"] != "demo" || (string?)action["sourceComponentId"] != "row" ||
                (string?)action["name"] != name || !DateTimeOffset.TryParse((string?)action["timestamp"], out _) ||
                action.ContainsKey("metadata") || !JsonNode.DeepEquals(action["context"], JsonNode.Parse(context)))
                throw new InvalidOperationException($"Unexpected external event {index}");
        }
    }

    private static void CheckFallbacks(StackPanel panel)
    {
        var document = BasicCatalog.V1.Derive("unbound", [Catalog.Keep("Text")], []).ToJson();
        var item = Catalog.FromJson(document).Components["Text"];
        var catalog = Catalog.Compose("mixed", [BasicComponents.Column, item]);
        var shared = new TextBlock { Text = "Unavailable" };
        var failures = new List<string>();
        int calls = 0;
        var partial = new List<string> { catalog.Id };
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new()
        {
            Catalogs = [], PartialCatalogIds = partial, Fallbacks = new()
            {
                Error = _ => ++calls == 3 ? throw new Exception("private") : shared
            }
        });
        partial.Clear();
        router.AddCatalog(catalog);
        router.Session!.EvaluationFailed += (code, _) => failures.Add(code);
        router.VersionOneCreated += surface => panel.Children.Add(surface.Root);
        router.Push("""{"version":"1.0","createSurface":{"surfaceId":"s","catalogId":"mixed","components":[{"id":"root","component":"Column","children":["x","x","y"]},{"id":"x","component":"Text","text":"a"},{"id":"y","component":"Text","text":"b"}]}}""");
        if (calls != 3 || failures.Count(c => c == "MissingImplementation") != 3 ||
            failures.Count(c => c == "FALLBACK_FAILED") != 2 || shared.Parent is not Grid { Children.Count: 1 })
            throw new InvalidOperationException("Fallback occurrence diagnostics or view isolation: " + string.Join(",", failures));
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"s","components":[{"id":"y","component":"Text","text":"changed"}]}}""");
        if (failures.Count(c => c == "MissingImplementation") != 3) throw new InvalidOperationException("Repeated diagnostic");
        panel.Children.Clear();
        router.ResetAll();
    }

    private static void CheckStringConstraint(StackPanel panel)
    {
        var catalog = Catalog.FromJson(JsonNode.Parse("""
            {"catalogId":"names","protocolVersion":"1.0","components":{"Name":{"type":"object",
              "properties":{"component":{"const":"Name"},"value":{"type":"string","minLength":2}},
              "required":["component","value"]}}}
            """)!.AsObject(), new Dictionary<string, Func<ComponentNode, Microsoft.UI.Xaml.FrameworkElement>>
            {
                ["Name"] = node =>
                {
                    var text = new TextBlock();
                    node.Props.Observe("value", value => text.Text = (string?)value);
                    return text;
                }
            });
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new() { Catalogs = [catalog] });
        int created = 0;
        router.VersionOneCreated += surface => { created++; panel.Children.Add(surface.Root); };
        void Push(string value) => router.Push(new JsonObject
        {
            ["version"] = "1.0",
            ["createSurface"] = new JsonObject
            {
                ["surfaceId"] = "n", ["catalogId"] = "names",
                ["components"] = new JsonArray(new JsonObject { ["id"] = "root", ["component"] = "Name", ["value"] = value })
            },
        }.ToJsonString());
        Push("😀");
        if (created != 0) throw new InvalidOperationException("minLength accepted one scalar");
        Push("😀a");
        if (created != 1 || panel.Children.Last() is not Border { Child: TextBlock { Text: "😀a" } })
            throw new InvalidOperationException("minLength recovery did not mount two scalars");
        panel.Children.Clear();
        Console.WriteLine("External catalog: minLength rejected one scalar and mounted two");
    }

    private static void CheckActiveCatalog(StackPanel panel)
    {
        var initial = new Catalog("initial");
        var late = BasicCatalog.V1.Derive("late", [Catalog.Keep("Text")]);
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new() { Catalogs = [initial] });
        router.VersionOneCreated += view => panel.Children.Add(view.Root);
        router.Push("""{"version":"1.0","createSurface":{"surfaceId":"early","catalogId":"initial"}}""");
        router.AddCatalog(late);
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"early","components":[{"id":"root","component":"Text","@catalogId":"late","text":"mounted"}]}}""");
        if (panel.Children.Single() is not Border { Child: TextBlock { Text: "mounted" } })
            throw new InvalidOperationException("Active surface did not mount the added catalog");
        var inventory = router.Catalogs;
        try { router.AddCatalog(late); throw new InvalidOperationException("Duplicate active catalog registration succeeded"); }
        catch (ArgumentException) { }
        if (!router.Catalogs.SequenceEqual(inventory) ||
            panel.Children.Single() is not Border { Child: TextBlock { Text: "mounted" } })
            throw new InvalidOperationException("Duplicate registration changed the active catalog or view");
        router.Push("""{"version":"1.0","createSurface":{"surfaceId":"later","catalogId":"late","components":[{"id":"root","component":"Text","text":"later"}]}}""");
        if (panel.Children.Count != 2 || panel.Children.Last() is not Border { Child: TextBlock { Text: "later" } })
            throw new InvalidOperationException("Later surface did not use the added catalog");
        panel.Children.Clear();
    }

    private static async Task CheckPendingActionCatalog(StackPanel panel)
    {
        var mounted = new List<RowButton>();
        var rows = RowButton.CreateCatalog(mounted.Add);
        var secondary = rows.Derive("secondary");
        var peer = new RecordingPeer();
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new()
        {
            Catalogs = [rows, secondary], Peer = peer, AllowDisclosure = (_, _) => true,
            AgentRouting = AgentRoutingMode.ExplicitOnly
        });
        router.DeclareAgentFunction("secondary", "search", args => args["query"] is JsonValue);
        router.ConfigureAgentRouting("secondary", null);
        router.VersionOneCreated += surface => panel.Children.Add(surface.Root);

        JsonObject Definition(string? catalog, bool pending = false)
        {
            var component = new JsonObject
            {
                ["id"] = "root", ["component"] = "RowButton", ["label"] = "Label",
                ["value"] = new JsonObject { ["@path"] = "/name" },
                ["action"] = new JsonObject { ["event"] = new JsonObject { ["name"] = "tap" } }
            };
            if (catalog != null) component["@catalogId"] = catalog;
            if (pending)
                component["action"] = new JsonObject
                {
                    ["event"] = new JsonObject
                    {
                        ["name"] = "checkout",
                        ["context"] = new JsonObject
                        {
                            ["token"] = new JsonObject
                            {
                                ["@call"] = "search", ["catalogId"] = "secondary",
                                ["args"] = new JsonObject { ["query"] = "token" }
                            }
                        }
                    }
                };
            return component;
        }

        router.Push(new JsonObject
        {
            ["version"] = "1.0",
            ["createSurface"] = new JsonObject
            {
                ["surfaceId"] = "pending", ["catalogId"] = "rows",
                ["dataModel"] = new JsonObject { ["name"] = "Ada" },
                ["components"] = new JsonArray(Definition("secondary", true))
            }
        }.ToJsonString());
        var pending = mounted.Single().ConfirmAsync();
        var call = peer.Messages.Single(message => message["callAgentFunction"] != null);
        var callId = call["callAgentFunction"]!["functionCallId"]!.DeepClone();
        router.Push(new JsonObject
        {
            ["version"] = "1.0",
            ["updateComponents"] = new JsonObject
            {
                ["surfaceId"] = "pending", ["components"] = new JsonArray(Definition(null))
            }
        }.ToJsonString());
        if (mounted.Count != 2 || !mounted[0].Retired)
            throw new InvalidOperationException("Pending source replacement did not retire the old occurrence");
        router.Push(new JsonObject
        {
            ["version"] = "1.0",
            ["agentFunctionResponse"] = new JsonObject { ["functionCallId"] = callId, ["value"] = "token-value" }
        }.ToJsonString());
        if (!await pending.WaitAsync(TimeSpan.FromSeconds(5)))
            throw new InvalidOperationException("Pending event was canceled by component replacement");
        var action = peer.Messages.Single(message => message["action"] != null)["action"]!.AsObject();
        if ((string?)action["catalogId"] != "secondary" ||
            (string?)action["context"]?["token"] != "token-value")
            throw new InvalidOperationException($"Pending event lost its source catalog: {action}");
        peer.Messages.Clear();
        router.Push(new JsonObject
        {
            ["version"] = "1.0",
            ["createSurface"] = new JsonObject
            {
                ["surfaceId"] = "reset-pending", ["catalogId"] = "rows",
                ["dataModel"] = new JsonObject { ["name"] = "Ada" },
                ["components"] = new JsonArray(Definition("secondary", true))
            }
        }.ToJsonString());
        var resetPending = mounted.Last().ConfirmAsync();
        var resetCall = peer.Messages.Single(message => message["callAgentFunction"] != null);
        var resetCallId = resetCall["callAgentFunction"]!["functionCallId"]!.DeepClone();
        router.ResetAll();
        if (await resetPending.WaitAsync(TimeSpan.FromSeconds(5)))
            throw new InvalidOperationException("Surface reset did not cancel the pending event");
        router.Push(new JsonObject
        {
            ["version"] = "1.0",
            ["agentFunctionResponse"] = new JsonObject { ["functionCallId"] = resetCallId, ["value"] = "stale" }
        }.ToJsonString());
        if (peer.Messages.Any(message => message["action"] != null))
            throw new InvalidOperationException("Reset surface emitted a stale event");
        panel.Children.Clear();
        Console.WriteLine("External action catalog: pending replacement preserved origin and reset canceled stale work");
    }

    private static async Task CheckActionCatalog(StackPanel panel)
    {
        var mounted = new List<RowButton>();
        var rows = RowButton.CreateCatalog(mounted.Add);
        var secondary = rows.Derive("secondary");
        var peer = new RecordingPeer();
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new()
        {
            Catalogs = [rows, secondary], Peer = peer, AllowDisclosure = (_, _) => true
        });
        router.VersionOneCreated += surface => panel.Children.Add(surface.Root);

        void Create(string id, string? defaultCatalog, string? componentCatalog)
        {
            var component = new JsonObject
            {
                ["id"] = "root", ["component"] = "RowButton", ["label"] = "Label",
                ["value"] = new JsonObject { ["@path"] = "/name" },
                ["action"] = new JsonObject { ["event"] = new JsonObject { ["name"] = "tap" } }
            };
            if (componentCatalog != null) component["@catalogId"] = componentCatalog;
            var creation = new JsonObject
            {
                ["surfaceId"] = id, ["dataModel"] = new JsonObject { ["name"] = "Ada" },
                ["components"] = new JsonArray(component)
            };
            if (defaultCatalog != null) creation["catalogId"] = defaultCatalog;
            router.Push(new JsonObject { ["version"] = "1.0", ["createSurface"] = creation }.ToJsonString());
        }

        Create("implicit", "rows", null);
        Create("explicit", "rows", "rows");
        Create("secondary", "rows", "secondary");
        Create("defaultless", null, "secondary");
        for (var i = 0; i < mounted.Count; i++)
        {
            var sent = i == 2 ? mounted[i].TrySendCommand("tap") : await mounted[i].ConfirmAsync();
            if (!sent) throw new InvalidOperationException($"Action catalog event {i} was not sent");
        }
        if (mounted.Count != 4 || peer.Messages.Count != 4)
            throw new InvalidOperationException("Action catalog fixtures did not mount and send exactly four events");
        for (var i = 0; i < peer.Messages.Count; i++)
        {
            var action = peer.Messages[i]["action"]!.AsObject();
            if (i < 2 && action.ContainsKey("catalogId") ||
                i >= 2 && (string?)action["catalogId"] != "secondary")
                throw new InvalidOperationException($"Unexpected action catalog for event {i}: {action}");
        }
        panel.Children.Clear();
        Console.WriteLine("External action catalog: default omission and non-default/defaultless emission passed");
    }

    private static void CheckEnvelopeReferences(StackPanel panel)
    {
        var catalog = BasicCatalog.V1.Derive("childrefs", [Catalog.Keep("Card"), Catalog.Keep("Text")], []);
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new() { Catalogs = [catalog] });
        Exception? rejected = null;
        router.Rejected += fault => rejected ??= fault;
        router.VersionOneCreated += surface => panel.Children.Add(surface.Root);
        router.Push(JsonNode.Parse("""
            {"version":"1.0","createSurface":{"surfaceId":"childrefs","catalogId":"childrefs","components":[
              {"id":"root","component":"Card","child":"leaf"},
              {"id":"leaf","component":"Text","text":"mounted"}
            ]}}
            """)!.ToJsonString());
        if (rejected != null || !ModalTests.Descendants<TextBlock>(panel).Any(text => text.Text == "mounted"))
            throw new InvalidOperationException($"Envelope ID prevented a valid native child tree: {rejected?.GetType().Name}/{rejected?.Message}; views={panel.Children.Count}; texts={string.Join(',', ModalTests.Descendants<TextBlock>(panel).Select(text => text.Text))}");
        var mounted = panel.Children.Single();
        router.Push(JsonNode.Parse("""
            {"version":"1.0","updateComponents":{"surfaceId":"childrefs","components":[
              {"id":"root","component":"Card","child":"root"}
            ]}}
            """)!.ToJsonString());
        if (rejected == null || !ReferenceEquals(mounted, panel.Children.Single()) ||
            !ModalTests.Descendants<TextBlock>(panel).Any(text => text.Text == "mounted"))
            throw new InvalidOperationException("A real self-child did not preserve the prior native view");
        panel.Children.Clear();
        Console.WriteLine("External catalog: envelope IDs are not child references; real cycles remain atomic");
    }

    private static void CheckStrictChecks(StackPanel panel)
    {
        var catalog = BasicCatalog.V1.Derive("strict", [Catalog.Keep("TextField")], []);
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new() { Catalogs = [catalog] });
        var errors = new List<string>();
        router.Rejected += fault => errors.Add(fault.Message);
        router.VersionOneCreated += surface => panel.Children.Add(surface.Root);
        router.Push("""{"version":"1.0","createSurface":{"surfaceId":"strict","catalogId":"strict","dataModel":{"name":"Ada","valid":true},"components":[{"id":"root","component":"TextField","label":"Name","value":{"@path":"/name"},"@checks":[{"condition":{"@path":"/valid"}}]}]}}""");
        if (errors.Count != 0 || panel.Children.Count != 1 ||
            ModalTests.Descendants<TextBox>(panel).Single().Text != "Ada")
            throw new InvalidOperationException("Valid normalized checks did not mount");
        var mounted = panel.Children.Single();
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"strict","components":[{"id":"root","component":"TextField","label":"Name","value":{"@path":"/name"},"@checks":[{"condition":true}]}]}}""");
        if (errors.Count != 1 || !ReferenceEquals(mounted, panel.Children.Single()) ||
            ModalTests.Descendants<TextBox>(panel).Single().Text != "Ada")
            throw new InvalidOperationException("Invalid checks replaced the prior native view");
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"strict","components":[{"id":"root","component":"TextField","label":"Updated","value":{"@path":"/name"},"@checks":[{"condition":{"@path":"/valid"}}]}]}}""");
        if (errors.Count != 1 || !ReferenceEquals(mounted, panel.Children.Single()) ||
            ModalTests.Descendants<TextBox>(panel).Single().Header as string != "Updated")
            throw new InvalidOperationException("Valid checks did not recover after rejection");
        panel.Children.Clear();
        Console.WriteLine("External catalog: normalized checks mount, reject atomically, and recover");
    }

    internal static async Task RunAsync(StackPanel panel)
    {
        await ComponentNodeTests.RunAsync(panel);
        await CheckActionCatalog(panel);
        await CheckPendingActionCatalog(panel);
        CheckActiveCatalog(panel);
        CheckStringConstraint(panel);
        CheckEnvelopeReferences(panel);
        CheckStrictChecks(panel);
        CheckFallbacks(panel);
        const string create = """
            {"version":"1.0","createSurface":{"surfaceId":"demo","catalogId":"rows",
             "dataModel":{"rows":[{"name":"Ada"},{"name":"Lin"}]},
             "components":[{"id":"root","component":"Rows","body":{"componentId":"row","path":"/rows"}},
              {"id":"row","component":"RowButton","value":{"@path":"name"},
               "label":{"@call":"rowLabel","args":{"name":{"@path":"name"},"index":{"@call":"@index"}}},
               "action":{"functionCall":{"@call":"confirm"}}}]}}
            """;
        CheckEvents(panel, create);
        var mounted = new List<RowButton>();
        var catalog = RowButton.CreateCatalog(mounted.Add);
        using var denied = Create(false);
        using var allowed = Create(true);
        var original = allowed.Catalogs;
        var schemaOnly = new Catalog("inspection", functions: [new("inspect", new() { ["returnType"] = "string" })]);
        allowed.AddCatalog(schemaOnly);
        try { allowed.AddCatalog(schemaOnly); throw new InvalidOperationException("Duplicate registration succeeded"); }
        catch (ArgumentException) { }
        if (original.Count != 1 || !allowed.Catalogs.SequenceEqual([catalog, schemaOnly]) ||
            allowed.GetRendererCapabilities()["1.0"]!["supportedCatalogIds"]!.AsArray().Any(n => (string?)n == "inspection"))
            throw new InvalidOperationException("Inventory snapshot changed or unavailable function advertised");
        try
        {
            if (mounted.Count != 4 || mounted[0].Content as string != "0: Ada" ||
                mounted[1].Content as string != "1: Lin") throw new InvalidOperationException("External row labels");
            if (await mounted[1].ConfirmAsync() || !await mounted[3].ConfirmAsync() ||
                (await mounted[1].SubmitAsync()).Succeeded ||
                await mounted[3].SubmitAsync() is not { Succeeded: true, Value: JsonValue answer } || !(bool)answer)
                throw new InvalidOperationException("Activation crossed routers");
            if (!mounted[1].Rename("Bea") || mounted[1].Content as string != "1: Bea" ||
                mounted[0].Content as string != "0: Ada" || mounted[3].Content as string != "1: Lin")
                throw new InvalidOperationException("External row write");
            denied.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"demo","path":"/rows","value":[{"name":"Ada"}]}}""");
            if (mounted[1].Rename("stale") || !mounted[1].Retired || mounted[3].Retired)
                throw new InvalidOperationException("Retired occurrence retained authority");
            var links = BasicCatalog.V1.Derive("links", [], [Catalog.Keep("openUrl"), Catalog.Keep("formatString")]);
            bool active = false;
            Uri? opened = null;
            using var derived = A2UIRouter.Create(panel.DispatcherQueue);
            derived.EnableVersionOne(new()
            {
                Catalogs = [catalog, links], HasUserActivation = view => active && view == mounted[^1],
                OpenUrl = uri => { opened = uri; return true; }
            });
            derived.VersionOneCreated += surface => panel.Children.Add(surface.Root);
            var definition = System.Text.Json.Nodes.JsonNode.Parse(create)!;
            var row = definition["createSurface"]!["components"]![1]!;
            row["label"] = System.Text.Json.Nodes.JsonNode.Parse("""
                {"catalogId":"links","@call":"formatString","args":{"value":"${@index()}: ${name}"}}
                """);
            row["action"] = System.Text.Json.Nodes.JsonNode.Parse("""
                {"functionCall":{"catalogId":"links","@call":"openUrl","args":{"url":"https://example.org/"}}}
                """);
            derived.Push(definition.ToJsonString());
            if (mounted.Count != 6 || mounted[^1].Content as string != "1: Lin" ||
                await mounted[^1].ConfirmAsync() || opened != null)
                throw new InvalidOperationException("Derived template or activation");
            active = true;
            if (!await mounted[^1].ConfirmAsync() || opened?.AbsoluteUri != "https://example.org/")
                throw new InvalidOperationException("Derived navigation approval");
            Console.WriteLine("External catalog: scoped labels, activation, isolation and retirement passed");
        }
        finally { panel.Children.Clear(); }

        A2UIRouter Create(bool authorize)
        {
            var router = A2UIRouter.Create(panel.DispatcherQueue);
            router.EnableVersionOne(new() { Catalogs = [catalog], HasUserActivation = view => authorize && view is RowButton });
            router.VersionOneCreated += surface => panel.Children.Add(surface.Root);
            router.Push(System.Text.Json.Nodes.JsonNode.Parse(create)!.ToJsonString());
            return router;
        }
    }
}
