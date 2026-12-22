// Standalone recording peer and test-only action source. Run via dotnet run --project Tests/WinUI.Tests.
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using A2UI.WinUI.Expressions;
using A2UI.WinUI.Protocol;
using Microsoft.UI.Xaml.Controls;

internal sealed class SessionTests : IVersionOnePeer
{
    private readonly List<JsonObject> _messages = [];
    private readonly TaskCompletionSource _completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private const string Update = """{"version":"1.0","updateDataModel":{"surfaceId":"s","path":"/name","value":"Lin"}}""";
    private const string Remote = """{"version":"1.0","createSurface":{"surfaceId":"s","catalogId":"test","dataModel":{"name":"Ada"},"components":[{"id":"root","component":"Text","@catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","text":{"@call":"greet","args":{"name":{"@path":"/name"}}}}]}}""";

    private TaskCompletionSource<JsonObject>? _nextCall;

    public bool TrySend(JsonObject envelope, JsonObject? metadata)
    {
        _messages.Add(envelope);
        if (envelope["callAgentFunction"] != null) _nextCall?.TrySetResult(envelope);
        if (envelope["rendererFunctionResponse"] != null) _completed.TrySetResult();
        return true;
    }

    private static void Check(bool good, string operation)
    {
        if (!good) throw new InvalidOperationException(operation);
    }

    private static string Reply(JsonObject envelope, string value) => new JsonObject
    {
        ["version"] = "1.0", ["agentFunctionResponse"] = new JsonObject
        {
            ["functionCallId"] = envelope["callAgentFunction"]!["functionCallId"]!.DeepClone(), ["value"] = value,
        },
    }.ToJsonString();

    internal static void Inbound(StackPanel panel, string corpus)
    {
        foreach (var row in JsonNode.Parse(File.ReadAllText(Path.Combine(corpus, "inbound.json")))!.AsArray())
        {
            var test = row!["case"]!;
            var key = $"{row["suite"]} {test["name"]}";
            var args = test["args"]!;
            var message = args["message"]!;
            var call = message["callRendererFunction"]!["callFunction"]!;
            var peer = new SessionTests();
            using var router = A2UIRouter.Create(panel.DispatcherQueue);
            router.EnableVersionOne(new() { Peer = peer, AllowDisclosure = (_, metadata) => metadata == null });
            var native = router.Catalog!;
            foreach (var known in new[] { "media_catalog", "system_catalog", "helper_catalog", "basic" })
                router.ConfigureAgentRouting(known, null);
            if (args["catalogVersion"] is { } version)
                native.AddSchema(CatalogSchema.Read(new JsonObject { ["protocolVersion"] = version.DeepClone() }, (string)args["catalogId"]!));
            int invoked = 0;
            foreach (var (name, metadata) in args["functionMetadata"]!.AsObject())
            {
                var catalog = (string?)metadata!["catalogId"] ?? (string)call["catalogId"]!;
                if (!native.Contains(catalog) && native.ProtocolOf(catalog) == null) continue;
                var callers = (string?)metadata["allowedCallers"] switch
                {
                    "rendererOrAgent" => Callers.Both, "agentOnly" => Callers.AgentOnly, _ => Callers.RendererOnly,
                };
                bool activation = (bool?)metadata["requiresUserActivation"] == true;
                if (name == "renderTemplate") native.Functions.RegisterTemplate(catalog, name, callers);
                else native.Functions.Register(catalog, name, (_, values) =>
                {
                    invoked++;
                    return name == "tagValue" ? "tagged:" + values["value"] : values;
                }, callers, activation);
                var schema = CatalogSchema.Read(new JsonObject(), catalog);
                router.Session!.Register(catalog, name, new(
                    values => metadata["parameters"] is not { } spec || schema.Matches(spec, values, new BasicSchema(catalog)),
                    (values, _) => { invoked++; return ValueTask.FromResult<JsonNode?>(values); },
                    callers != Callers.RendererOnly, activation));
            }
            if (args["surfaceId"] != null)
                router.Push(new JsonObject { ["version"] = "1.0", ["createSurface"] = new JsonObject
                {
                    ["surfaceId"] = args["surfaceId"]!.DeepClone(), ["dataModel"] = args["dataModel"]!.DeepClone(),
                } }.ToJsonString());
            router.Push(message.ToJsonString());
            var actual = peer._messages.Single();
            var expected = test["expect"]!["response"]!;
            if (expected["rendererFunctionResponse"]!["error"] is JsonObject failure)
            {
                Check(invoked == 0, key + " ran a denied function");
                var error = actual["rendererFunctionResponse"]!["error"]!;
                Check(((string)error["message"]!).Contains((string)failure["message"]!, StringComparison.Ordinal), key + " " + error);
                error["message"] = failure["message"]!.DeepClone();
            }
            Check(JsonNode.DeepEquals(expected, actual), key + " " + actual);
            Console.WriteLine("PASS: " + key);
        }
    }

    internal static async Task OutboundAsync(string corpus)
    {
        var rows = JsonNode.Parse(File.ReadAllText(Path.Combine(corpus, "outbound.json")))!.AsArray();
        foreach (var row in rows)
        {
            var test = row!["case"]!;
            var key = $"{row["suite"]} {test["name"]}";
            var args = test["args"]!;
            var request = args["outboundCall"]!;
            var expected = test["expect"];
            var peer = new SessionTests();
            var listening = (bool?)args["outboundListener"] != false;
            using var surface = new SurfaceContext((string)request["surfaceId"]!, (string?)request["callFunction"]!["catalogId"], new(null), false);
            using var session = new VersionOneSession(new()
            {
                Peer = listening ? peer : null, AllowDisclosure = (_, meta) => meta == null,
                CallTimeout = (int?)request["timeoutMs"] is int ms ? TimeSpan.FromMilliseconds(ms) : Deadline,
            }, run => { run(); return true; }, () => [surface]);
            using var cancellation = new CancellationTokenSource();
            Task<CallResult> Send(JsonNode call) => session.CallAgentAsync(surface, call["callFunction"]!.AsObject(),
                cancellation.Token, (string)call["functionCallId"]!);
            void Receive(JsonNode response)
            {
                var envelope = A2UI.WinUI.Protocol.VersionedEnvelope.Read(response.AsObject());
                Check(envelope.Operation == EnvelopeOperation.AgentFunctionResponse, key);
                session.Accept(envelope.Body);
            }
            var pending = Send(request);
            if (listening)
            {
                var body = request.DeepClone().AsObject();
                body.Remove("timeoutMs");
                Check(JsonNode.DeepEquals(peer._messages.Single(), new JsonObject
                    { ["version"] = "1.0", ["callAgentFunction"] = body }), key);
            }
            if (args["inboundResponse"] is { } reply) Receive(reply);
            CallResult? second = null;
            if (args["secondOutboundCall"] is { } duplicate)
            {
                second = await Send(duplicate).WaitAsync(Deadline);
                Check(!pending.IsCompleted, key);
                cancellation.Cancel();
            }
            switch ((string?)args["afterCall"])
            {
                case "cancel": cancellation.Cancel(); break;
                case "dispose": session.Dispose(); second = await Send(request); break;
            }
            var result = await pending.WaitAsync(Deadline);
            if (second != null) Check(result.Error == "CANCELLED", key);
            if (expected?["inFlightError"] is { } error) Check(result.Error == (string?)error["code"], key);
            Check((second ?? result).Error == (string?)test["expectError"]?["code"], key);
            if (expected?["result"] != null)
                Check(result.Id == (string?)request["functionCallId"] && JsonNode.DeepEquals(result.Value, expected["result"]), key);
            if (expected?["correlatedCallId"] != null) Check(result.Id == (string?)expected["correlatedCallId"], key);
            if (args["lateInboundResponse"] is { } late)
            {
                Receive(late);
                Check((bool?)expected?["lateResponseIgnored"] == true && await pending == result && result.Value == null, key);
            }
            Check(session.PendingCount == 0 && peer._messages.Count == (listening ? 1 : 0), key);
            Console.WriteLine("PASS: " + key);
        }
    }

    private void PinnedEnvelopes(StackPanel panel)
    {
        var smoke = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "smoke.json")))!;
        // The renderer consumes the decoded wire, not chat chunks or Express.
        var turns = smoke["e2e/missing_surface_error.yaml"]![0]!["turns"]!.AsArray();
        void Replay(JsonArray? parsed)
        {
            using var missing = A2UIRouter.Create(panel.DispatcherQueue);
            missing.EnableVersionOne(new() { Peer = this, AllowDisclosure = (_, metadata) => metadata == null });
            int created = 0;
            missing.VersionOneCreated += _ => created++;
            for (int i = 0; i < turns.Count; i++)
            {
                var turn = turns[i]!;
                var wire = parsed == null ? turn["expectWire"]! : parsed[i]!;
                Check(JsonNode.DeepEquals(wire, turn["expectWire"]), "agent transcript mismatch");
                _messages.Clear();
                foreach (var chunk in wire.AsArray())
                    if (chunk!["a2ui"] is JsonArray lines)
                        foreach (var line in lines) missing.Push(line!.ToJsonString());
                    else Check((string?)chunk["text"] == "Sorry about that.", "apology remains plain text");
                var outbound = turn["expectOutbound"]!.AsArray();
                Check(created == 0 && _messages.Count == outbound.Count, "missing surface lifecycle");
                if (outbound.Count != 0)
                {
                    var sent = _messages.Single();
                    Check(sent.Count == 2 && sent["version"]!.GetValue<string>() == "1.0" &&
                        sent["error"]!["surfaceId"]!.GetValue<string>() == "missing" &&
                        sent["error"]!["message"]!.GetValue<string>().Length > 0 &&
                        JsonNode.DeepEquals(sent["error"]!["code"], outbound.Single()!["error"]!["code"]), "missing surface response");
                }
            }
        }
        Replay(null);
        Console.WriteLine("PASS: missing surface decoded wire, no view, one INTEGRITY_ERROR, no replay");
        if (Environment.GetEnvironmentVariable("A2UI_CORPUS") is { Length: > 0 } corpus &&
            File.Exists(Path.Combine(corpus, "agent-wire.json")))
        {
            var bytes = File.ReadAllBytes(Path.Combine(corpus, "agent-wire.json"));
            var parsed = JsonNode.Parse(bytes)!["parsed"]!.AsObject();
            foreach (var key in new[] { "direct_json/stream", "direct_json/single", "express/stream", "express/single" })
            {
                var transcript = parsed[key]!.AsArray();
                Check(transcript.Count == turns.Count, "missing agent turn");
                Replay(transcript);
            }
            Console.WriteLine("AGENT-WIRE: " + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
            Console.WriteLine("PASS: e2e/missing_surface_error.yaml missing_surface_error");
        }
        foreach (var suite in new[] { "core/error_responses.yaml", "core/rpc_functions.yaml" })
        foreach (var test in smoke[suite]!.AsArray())
        {
            var name = test!["name"]!.GetValue<string>();
            using var router = A2UIRouter.Create(panel.DispatcherQueue);
            router.EnableVersionOne(new() { Peer = this, AllowDisclosure = (_, metadata) => metadata == null });
            _messages.Clear();
            if (test["payload"] is JsonArray payload)
            {
                router.Push(string.Join('\n', payload.Select(line => line!.ToJsonString())));
                var expected = test["expectError"]!["rendererError"]!;
                var actual = _messages.Single();
                Check(actual["version"]!.GetValue<string>() == "1.0" && actual.Count == 2, name);
                var error = actual["error"]!.AsObject();
                Check(error.Count == expected["error"]!.AsObject().Count, name);
                foreach (var pair in expected["error"]!.AsObject())
                    Check(pair.Key == "message" ? error[pair.Key]!.GetValue<string>().Contains(pair.Value!.GetValue<string>(), StringComparison.Ordinal)
                        : JsonNode.DeepEquals(pair.Value, error[pair.Key]), name);
            }
            else
            {
                var args = test["args"]!;
                if (args["surfaceId"] != null)
                {
                    var create = new JsonObject
                    {
                        ["surfaceId"] = args["surfaceId"]!.DeepClone(), ["dataModel"] = args["dataModel"]!.DeepClone(),
                    };
                    router.Push(new JsonObject { ["version"] = "1.0", ["createSurface"] = create }.ToJsonString());
                }
                // Fixture-only host functions. The router, not the stub, selects the model and resolves arguments.
                var message = args["message"]!;
                if (test["expect"]!["error"] == null && message["callRendererFunction"]?["callFunction"] is JsonObject call)
                {
                    var fn = call["@call"]!.GetValue<string>();
                    var catalog = call["catalogId"]!.GetValue<string>();
                    var metadata = args["functionMetadata"]![fn]!;
                    var allowed = metadata["allowedCallers"]!.GetValue<string>();
                    router.Session!.Register(catalog, fn, new(_ => true, (values, _) => fn switch
                    {
                        "playMedia" when values["mediaId"]?.GetValue<string>() == "video-789" &&
                            values["autoplay"]?.GetValue<bool>() == true =>
                            ValueTask.FromResult<JsonNode?>(new JsonObject { ["playing"] = true, ["timestamp"] = 0 }),
                        "echoArgs" => ValueTask.FromResult<JsonNode?>(values),
                        "syncState" => ValueTask.FromResult<JsonNode?>(null),
                        "failingFunction" => throw new InvalidOperationException("private handler details"),
                        _ => throw new NotSupportedException(),
                    }, allowed is "agentOnly" or "rendererOrAgent", metadata["requiresUserActivation"]!.GetValue<bool>()));
                    if (fn == "echoArgs") router.Catalog!.Functions.Register(catalog, fn, (_, values) => values, A2UI.WinUI.Expressions.Callers.Both);
                    if (args["functionMetadata"]!["agentSecret"] is { } nested)
                    {
                        Check(nested["allowedCallers"]!.GetValue<string>() == "agentOnly" &&
                            !nested["requiresUserActivation"]!.GetValue<bool>(), name);
                        router.Catalog!.Functions.Register(catalog, "agentSecret", (_, _) => "AGENT_OK",
                            A2UI.WinUI.Expressions.Callers.AgentOnly);
                    }
                }
                router.Push(message.ToJsonString());
                if (test["expect"]!["response"] is { } response)
                    Check(JsonNode.DeepEquals(response, _messages.Single()), name);
                else if (test["expect"]!["error"] is JsonObject expected)
                {
                    var envelope = _messages.Single();
                    var error = envelope["error"]!.AsObject();
                    Check(envelope.Count == 2 && envelope["version"]!.GetValue<string>() == "1.0" &&
                        error.Count == 3 && error["code"]!.GetValue<string>() == "INVALID_FUNCTION_CALL" &&
                        JsonNode.DeepEquals(error["functionCallId"], message["callRendererFunction"]!["functionCallId"]), name);
                    foreach (var pair in expected)
                        Check(pair.Key == "message" ? error["message"]!.GetValue<string>().Contains(pair.Value!.GetValue<string>(), StringComparison.Ordinal)
                            : JsonNode.DeepEquals(pair.Value, error[pair.Key]), name);
                }
                else Check(_messages.Count == 0 && router.Session!.PendingCount == 0, name);
            }
            Console.WriteLine($"PASS: {suite} {name}");
        }
        _messages.Clear();
    }

    [CardTest("CancellationCleanup")]
    internal static Task CancellationCleanupAsync(StackPanel panel)
    {
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new() { Peer = new SessionTests(), AllowDisclosure = (_, _) => true });
        VersionedSurface? current = null;
        router.VersionedCreated += surface => { current = surface; panel.Children.Add(surface.Root); };
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        int started = 0, cancelled = 0;
        router.RegisterAgentCallable("test", "wait", _ => true, (_, token) =>
        {
            started++;
            var pending = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
            token.Register(() =>
            {
                cancelled++;
                pending.TrySetCanceled(token);
                throw new InvalidOperationException("synthetic host callback");
            });
            return new(pending.Task);
        });
        const string create = """{"version":"1.0","createSurface":{"surfaceId":"s","catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","dataModel":{"name":"Ada"},"components":[{"id":"root","component":"Text","text":{"@path":"/name"}}]}}""";
        const string call = """{"version":"1.0","callRendererFunction":{"surfaceId":"s","functionCallId":"request","callFunction":{"catalogId":"test","@call":"wait","args":{}}}}""";
        foreach (var operation in new[] { "reset", "delete", "dispose" })
        {
            router.Push(create);
            var surface = current!;
            Check(panel.Children.Count == 1 && surface.Data.SubscriptionCount == 1, operation + " live binding");
            int before = cancelled;
            router.Push(call.Replace("request", operation));
            Check(started == before + 1 && cancelled == before, operation + " pending handler");
            if (operation == "reset") router.ResetAll();
            else if (operation == "delete") router.Push("""{"version":"1.0","deleteSurface":{"surfaceId":"s"}}""");
            else router.Dispose();
            Check(cancelled == before + 1 && panel.Children.Count == 0 && surface.Data.SubscriptionCount == 0 &&
                !surface.Data.Write("/name", "late"), operation + " after throwing callback");
        }
        Console.WriteLine("PASS: cancellation cleanup, surface reuse and disposal despite host callback failure");
        return Task.CompletedTask;
    }

    public async Task RunAsync(StackPanel panel)
    {
        await CancellationCleanupAsync(panel);
        new SessionTests().PinnedEnvelopes(panel);
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        bool active = false;
        Uri? opened = null;
        router.EnableVersionOne(new()
        {
            Peer = this, AllowDisclosure = (message, metadata) => metadata == null && !message.ToJsonString().Contains("sensitive"),
            HasUserActivation = _ => active, OpenUrl = uri => { opened = uri; return true; },
            LinkBase = new("https://example.org/help/"),
        });
        router.VersionOneCreated += view => panel.Children.Add(view.Root);
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        router.DeclareAgentFunction("test", "greet", args => args.Count == 1 && args["name"] is JsonValue);
        var deferred = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? observed = null;
        router.RegisterAgentCallable("test", "snapshot", args => args.Count == 1, (args, _) =>
        {
            observed = args["name"]?.GetValue<string>();
            return new(deferred.Task);
        });
        MountedComponent? source = null;
        router.Catalog!.Register("test", "Probe", new(_ => true, _ => [], (_, instance) =>
        {
            source = instance;
            return new Button { Content = "Test only" };
        }));
        router.Push(Remote);
        var text = (TextBlock)((Border)panel.Children.Single()).Child;
        Check(text.Text == "" && _messages.Count == 1, "pending remote binding");
        var initial = _messages.Single();
        Check(initial["callAgentFunction"]!["callFunction"]!["catalogId"]!.GetValue<string>() == "test", "surface function catalog");
        router.Push(Update);
        var latest = _messages.Last();
        Check(_messages.Count == 2 && latest["callAgentFunction"]!["callFunction"]!["args"]!["name"]!.GetValue<string>() == "Lin", "argument refresh");
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observer = text.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
        {
            if (text.Text == "Hello Lin") changed.TrySetResult();
        });
        router.Push(Reply(initial, "stale") + "\n" + Reply(latest, "Hello Lin") + "\n" + Reply(latest, "duplicate"));
        await changed.Task.WaitAsync(Deadline);
        text.UnregisterPropertyChangedCallback(TextBlock.TextProperty, observer);
        Check(text.Text == "Hello Lin" && _messages.Count == 2, "only current reply applied");
        const string rpc = """{"version":"1.0","callRendererFunction":{"surfaceId":"s","functionCallId":"snapshot1","callFunction":{"catalogId":"test","@call":"snapshot","args":{"name":{"@path":"/name"}}}}}""";
        router.Push(Update.Replace("Lin", "before") + "\n" + rpc + "\n" + Update.Replace("Lin", "after"));
        Check(observed == "before" && _messages.Last()["callAgentFunction"]!["callFunction"]!["args"]!["name"]!.GetValue<string>() == "after", "ordered asynchronous dispatch");
        deferred.SetResult(null);
        await _completed.Task.WaitAsync(Deadline);
        var response = _messages.Last()["rendererFunctionResponse"]!.AsObject();
        Check(response["functionCallId"]!.GetValue<string>() == "snapshot1" && response.ContainsKey("value") && response["value"] == null && !response.ContainsKey("error"), "void reply");
        var late = _messages[^2];
        router.ResetAll();
        router.Push(Reply(late, "late"));
        Check(panel.Children.Count == 0 && text.Text == "Hello Lin", "reset fence");
        Console.WriteLine("PASS: recording peer, reactive RPC correlation, stream order, void response, reset fence");

        router.Push("""{"version":"1.0","createSurface":{"surfaceId":"s","catalogId":"test","dataModel":{"name":"Ada","other":"sensitive","check":{"valid":false,"severity":"warning"}},"components":[{"component":"Probe","id":"root","@checks":[{"condition":{"@path":"/check"},"message":"Fallback"}]}]}}""");
        var probe = source!;
        Check(probe.Checks.IsValid && probe.Checks.Results.Single().Message == "Fallback", "nonblocking warning");
        var ordered = JsonNode.Parse("""
            {"event":{"name":"checkout","context":{
                "first":{"@call":"greet","args":{"name":{"@path":"/name"}}},
                "second":{"@call":"greet","args":{"name":{"@call":"greet","args":{"name":"nested"}}}},
                "literal":{"@@path":"/other"}
            }}}
            """)!.AsObject();
        var start = _messages.Count;
        var dispatch = probe.InvokeAsync(ordered);
        var first = _messages.Last();
        Check(_messages.Count == start + 1 && !dispatch.IsCompleted, "only first context entry pending");
        foreach (var (answer, argument) in new[] { ("one", "nested"), ("inside", "inside") })
        {
            _nextCall = new(TaskCreationOptions.RunContinuationsAsynchronously);
            router.Push(Reply(first, answer));
            first = await _nextCall.Task.WaitAsync(Deadline);
            Check(first["callAgentFunction"]!["callFunction"]!["args"]!["name"]!.GetValue<string>() == argument, "nested argument order");
        }
        _nextCall = null;
        router.Push(Reply(first, "two"));
        Check(await dispatch.WaitAsync(Deadline) && _messages.Count == start + 4 &&
            JsonNode.DeepEquals(_messages.Last()["action"]!["context"], JsonNode.Parse("""{"first":"one","second":"two","literal":{"@path":"/other"}}""")),
            "ordered context and escaped data");
        Console.WriteLine("PASS: nested remote event context, declared order and escaped literal");
        var action = JsonNode.Parse("""{"event":{"name":"save","context":{"name":{"@path":"/name"}}}}""")!.AsObject();
        Check(probe.Write("name", "Sam") && await probe.InvokeAsync(action), "scoped write and event");
        var evt = _messages.Last()["action"]!;
        Check(evt["context"]!.ToJsonString() == """{"name":"Sam"}""" && evt["sourceComponentId"]!.GetValue<string>() == "root", "no implicit model disclosure");
        var count = _messages.Count;
        action["event"]!["context"]!["name"]!["@path"] = "/other";
        Check(!await probe.InvokeAsync(action) && _messages.Count == count, "policy refusal");
        var open = JsonNode.Parse("""{"functionCall":{"@call":"openUrl","args":{"url":"guide"}}}""")!.AsObject();
        open["functionCall"]!["catalogId"] = NativeCatalog.Basic;
        Check(!await probe.InvokeAsync(open) && opened == null, "activation required");
        active = true;
        Check(probe.Write("check", false) && !probe.Checks.IsValid && !await probe.InvokeAsync(open), "blocking check");
        Check(probe.Write("check", true) && await probe.InvokeAsync(open) && opened!.AbsoluteUri == "https://example.org/help/guide", "authorized relative link");
        open["functionCall"]!["args"]!["url"] = "javascript:alert(1)";
        Check(!await probe.InvokeAsync(open), "unsafe link");
        Console.WriteLine("SHARED: local-activation source=Probe");
        router.ResetAll();
        Check(!probe.Write("name", "obsolete") && !await probe.InvokeAsync(action), "inactive source");
        router.Push(Remote.Replace("\"dataModel\":", "\"sendDataModel\":true,\"dataModel\":"));
        Check(panel.Children.Count == 0 && _messages.Last()["error"]!["code"]!.GetValue<string>() == "INTEGRITY_ERROR", "unapproved sync refused");
        Console.WriteLine("PASS: mounted test source, validation, writeback, scoped action, disclosure, simulated activation gate");
    }
}
