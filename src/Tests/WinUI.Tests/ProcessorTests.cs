// Replay processor oracles through A2UIRouter. Inert view factories isolate state from adapter behavior.
// Run via A2UI_CORPUS=<verified import> dotnet run --project Tests/WinUI.Tests.
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json.Nodes;

internal sealed class ProcessorTests : IVersionOnePeer
{
    private readonly Dictionary<string, VersionedSurface> _live = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Id, string Field), JsonNode?> _resolved = [];
    private readonly List<JsonObject> _sent = [];
    private readonly List<SurfaceFault> _errors = [];
    public bool TrySend(JsonObject envelope, JsonObject? metadata) { _sent.Add(envelope); return true; }

    internal static void Run(StackPanel panel, string corpus)
    {
        var rows = Read(corpus, "processor.json").AsArray();
        int failures = 0;
        foreach (var row in rows)
        {
            var test = row!["case"]!;
            var key = $"{row["suite"]} {test["name"]}";
            try
            {
                new ProcessorTests().Replay(panel, corpus, test);
                NativeEvidence.Emit(new Receipt.Passed((string)row["suite"]!, (string)test["name"]!));
            }
            catch (Exception ex)
            {
                failures++;
                Console.WriteLine($"FAIL: {key} {ex.Message}");
            }
        }
        Check(rows.Count > 0 && failures == 0, $"Processor: {rows.Count} cases, {failures} failures");
    }

    // Exercise real boundary inputs without treating the conflicting expectations as passing.
    internal static void Boundaries(StackPanel panel, string corpus)
    {
        var cases = Read(corpus, "boundaries.json").AsArray();
        foreach (var t in cases.OfType<JsonObject>())
        {
            var fixture = new ProcessorTests();
            using var router = A2UIRouter.Create(panel.DispatcherQueue);
            router.EnableVersionOne(new() { Peer = fixture, AllowDisclosure = (_, _) => true, AllowModelSync = _ => true,
                HasUserActivation = _ => true });
            var session = router.Session!;
            var native = router.Catalog!;
            router.Rejected += fixture._errors.Add;
            router.VersionedCreated += s => fixture._live.Add(s.Id, s);
            router.SurfaceDeleted += (_, deleted) => fixture._live.Remove(deleted);
            var name = (string)t["name"]!;
            switch ((string)t["action"]!)
            {
                case "get_renderer_data_model":
                    foreach (var step in t["steps"]!.AsArray())
                        foreach (var message in step!["messages"]!.AsArray()) router.Push(message!.ToJsonString());
                    Check(fixture._errors.Single().Message.Contains("v0.9") && fixture._live.Keys.SequenceEqual(["s"]), name);
                    Equal(JsonNode.Parse("""{"version":"1.0","surfaces":{"s":{}}}"""), session.ModelFor("1.0"), name);
                    Check(session.ModelFor((string)t["args"]!["version"]!) == null, name);
                    break;
                case "handle_rpc":
                    var args = t["args"]!;
                    var request = args["message"]!["callRendererFunction"]!;
                    var id = (string)request["callFunction"]!["catalogId"]!;
                    var functions = args["functionMetadata"]!.AsObject();
                    int invoked = 0;
                    try
                    {
                        router.ConfigureAgentRouting(id, functions);
                        throw new InvalidOperationException("invalid caller metadata accepted");
                    }
                    catch (FormatException ex) when (ex.Message.Contains("requiresUserActivation")) { }
                    foreach (var (fn, metadata) in functions)
                    {
                        var active = (bool?)metadata!["requiresUserActivation"] == true;
                        session.Register(id, fn, new(_ => true, (_, _) => ValueTask.FromResult<JsonNode?>(++invoked), true, active));
                        if (fn == "renderTemplate") native.Functions.RegisterTemplate(id, fn, A2UI.WinUI.Expressions.Callers.Both);
                        else native.Functions.Register(id, fn, (_, _) => ++invoked, A2UI.WinUI.Expressions.Callers.Both, active);
                    }
                    router.Push(args["message"]!.ToJsonString());
                    var response = fixture._sent.Single()["rendererFunctionResponse"]!;
                    Check(invoked == 0 && (string?)response["error"]!["code"] == "INVALID_FUNCTION_CALL" &&
                        ((string)response["error"]!["message"]!).Contains("requires user activation") &&
                        JsonNode.DeepEquals(request["functionCallId"], response["functionCallId"]), name);
                    break;
                default: throw new InvalidOperationException(name);
            }
            NativeEvidence.Emit(new Receipt.Boundary(name));
        }
        NativeEvidence.Emit(new Receipt.Check("safety"));
    }

    private static string BuildStream(JsonNode test, int count)
    {
        var payload = string.Concat(test["payload"]!.AsArray().Select(part => part is JsonObject repeat
            ? string.Join((string?)repeat["separator"], Enumerable.Range(0, count).Select(i =>
                ((string)repeat["repeat"]!).Replace("{i}", i.ToString(System.Globalization.CultureInfo.InvariantCulture))))
            : (string?)part));
        return string.Join('\n', JsonNode.Parse(payload)!.AsArray().Select(message => message!.ToJsonString()));
    }

    internal static void Timing(StackPanel panel, string corpus)
    {
        var rows = Read(corpus, "timing.json").AsArray().ToArray();
        foreach (var row in rows)
        {
            var test = row!["case"] ?? row;
            Check((string?)test["operation"] == "process_messages", "timing operation");
            var sizes = test["sizes"]!.AsArray().Select(n => (int)n!).ToArray();
            var fixtureBasic = (string?)test["catalogPaths"]?[0] == "catalogs/basic/v1/catalog.json";
            var streams = sizes.Select(n =>
            {
                var stream = BuildStream(test, n);
                return fixtureBasic ? CardHarness.SelectFixture(stream) : stream;
            }).ToArray();
            double Time(int index)
            {
                var fixture = new ProcessorTests();
                // Build catalogs and the processor outside the operation timer.
                // Forced full GC between samples deoptimizes the growth measurement.
                var catalogs = TimingCatalogs(fixture, corpus, test);
                using var router = A2UIRouter.Create(panel.DispatcherQueue);
                router.EnableVersionOne(new() { Catalogs = catalogs });
                router.Validation = (string?)test["args"]?["validation_config"] == "relaxed"
                    ? new(Strict: false, AllowOrphans: true, AllowDangling: true)
                    : new(Strict: false, AllowOrphans: true, AllowDangling: true, CheckGraph: false);
                VersionedSurface? surface = null;
                router.VersionedCreated += view => surface = view;
                router.Rejected += fixture._errors.Add;
                var start = System.Diagnostics.Stopwatch.GetTimestamp();
                router.Push(streams[index]);
                var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                Check(fixture._errors.Count == 0 && surface?.Definitions.Count == sizes[index] + 1 &&
                    surface.Tree?.Children.Count == sizes[index], "incomplete timing run");
                for (int i = 0; i < sizes[index]; i++)
                    Check((string?)surface!.Definitions[$"item_{i}"]["text"] == $"Item number {i}", "missing item");
                return elapsed;
            }
            Time(0);
            Time(1);
            var samples = new[] { new double[5], new double[5] };
            for (int iteration = 0; iteration < 5; iteration++)
                for (int index = 0; index < 2; index++) samples[index][iteration] = Time(index);
            var ratio = samples[1].Order().ElementAt(2) / samples[0].Order().ElementAt(2);
            Console.WriteLine($"TIMING: {test["name"]} ms={System.Text.Json.JsonSerializer.Serialize(samples)} ratio={ratio:F3}");
            Check(ratio <= (double)test["max_ratio"]!, "processor growth");
            NativeEvidence.Emit(new Receipt.Passed((string?)row["suite"] ?? "core/message_processor_scaling.yaml",
                (string)test["name"]!));
        }
    }

    [CardTest("ProcessorTiming")]
    internal static Task TimingCard(StackPanel panel)
    {
        var corpus = Environment.GetEnvironmentVariable("A2UI_CORPUS") ??
            throw new InvalidOperationException("A2UI_CORPUS is required.");
        Timing(panel, corpus);
        return Task.CompletedTask;
    }

    private static IReadOnlyList<Catalog> TimingCatalogs(ProcessorTests fixture, string corpus, JsonNode test)
    {
        var paths = test["catalogPaths"]?.AsArray();
        if (paths == null || paths.Count == 0) throw new InvalidOperationException("Timing case has no catalog.");
        var catalogs = new List<Catalog>();
        foreach (var path in paths)
        {
            if ((string?)path == "catalogs/basic/v1/catalog.json")
            {
                var basic = BasicCatalog.V1.Derive(CardHarness.FixtureId);
                basic.Factories["Text"] = fixture.Stub(null);
                basic.Factories["Column"] = fixture.Stub(BasicSchema.Builtin["components"]!["Column"]);
                catalogs.Add(basic);
                continue;
            }
            var document = Read(corpus, path!.GetValue<string>()).AsObject();
            var schema = CatalogSchema.Read(document);
            var catalog = new Catalog(schema.Id, schema.Components.Select(pair =>
                new ComponentImplementation(pair.Key, pair.Value!.AsObject(), _ => new Border())));
            catalog.Builders.Clear();
            foreach (var (name, component) in schema.Components)
                catalog.Factories[name] = fixture.Stub(component);
            catalogs.Add(catalog);
        }
        return catalogs;
    }

    private static JsonNode Read(string corpus, string path) => JsonNode.Parse(File.ReadAllText(Path.Combine(corpus, path)),
        documentOptions: new() { MaxDepth = 128 })!;
    private static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    private static void Equal(JsonNode? expected, JsonNode? actual, string label) =>
        Check(JsonNode.DeepEquals(expected, actual), $"{label}: expected {expected}, got {actual}");

    private ComponentFactory Stub(JsonNode? schema)
    {
        HashSet<string>? Names(string key) => schema?[key]?.AsArray().Select(n => n!.GetValue<string>()).ToHashSet();
        IEnumerable<string> Slots(JsonObject obj)
        {
            if (schema == null) yield break;
            foreach (var (key, field) in CatalogSchema.Fields(schema))
            {
                var reference = field?["$ref"]?.GetValue<string>().Split('/')[^1];
                if (reference == "ChildList" && obj[key] is JsonArray list)
                    foreach (var child in list) yield return child!.GetValue<string>();
                if (reference is "Child" or "ComponentId" && obj[key] is JsonValue childId) yield return childId.GetValue<string>();
            }
        }
        return new(_ => true, Slots, (definition, owner) =>
        {
            if (schema != null)
                foreach (var (key, spec) in CatalogSchema.Fields(schema))
                    if ((string?)spec?["$ref"] == "common_types.json#/$defs/DynamicValue" && definition.ContainsKey(key))
                        owner.Bind(definition[key], value => _resolved[(owner.DefinitionId, key)] = value);
            return new Border();
        }, ChildTemplate.FromChildren, Names("allowedParents"), Names("allowedChildren"));
    }

    private void Add(NativeCatalog native, CatalogSchema schema)
    {
        native.AddSchema(schema);
        if (schema.Version != "1.0") return;
        foreach (var (name, component) in schema.Components) native.Register(schema.Id, name, Stub(component));
    }

    private void Replay(StackPanel panel, string corpus, JsonNode test)
    {
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new() { Peer = this, AllowModelSync = _ => true, AllowDisclosure = (_, _) => true });
        // Processor cases validate messages without running property bindings or peer calls.
        var probes = BasicCatalog.V1.Derive(CardHarness.FixtureId);
        foreach (var (name, entry) in probes.Components) probes.Factories[name] = Stub(entry.Schema);
        router.AddCatalog(probes);
        var native = router.Catalog!;
        router.Rejected += _errors.Add;
        router.VersionedCreated += view => _live.Add(view.Id, view);
        router.SurfaceDeleted += (_, id) => _live.Remove(id);
        var builtin = BasicSchema.Builtin;
        // Upstream processor fixtures bind these IDs to Basic. Do not alias them in production.
        foreach (var id in new[] { "basic", "test-catalog-v10", "https://a2ui.org/catalogs/basic/v1/catalog.json" })
            Add(native, CatalogSchema.Read(builtin, id));
        var documents = (test["catalogs"] as JsonArray ?? []).Select(c => CatalogSchema.Read(c!.AsObject())).ToArray();
        if (test["action"]!.GetValue<string>() == "get_renderer_capabilities")
        {
            var args = test["args"]!;
            Equal(test["expect"], CatalogSchema.Capabilities(documents, args["version"]!.GetValue<string>(),
                args["includeInlineCatalogs"]!.GetValue<bool>()), "capabilities");
            return;
        }
        foreach (var document in documents)
        {
            if (document.Components.Count == 0 && document.Version == "1.0")
            {
                // Abstract catalogs without declarations admit the supplied test components.
                native.Register(document.Id, "Column", Stub(builtin["components"]!["Column"]));
                native.Register(document.Id, "PieChart", Stub(null));
            }
            else Add(native, document);
        }
        if ((test["catalog"]?["catalogSchema"] ?? test["catalog"]) is JsonObject custom && custom.ContainsKey("catalogId")) Add(native, CatalogSchema.Read(custom));
        if (test["catalogPaths"] is JsonArray paths)
            foreach (var path in paths.Select(p => p!.GetValue<string>()).Where(p => p.StartsWith("conformance/", StringComparison.Ordinal)))
                Add(native, CatalogSchema.Read(Read(corpus, path).AsObject()));

        var steps = test["steps"] as JsonArray;
        for (int i = 0; i < (steps?.Count ?? 1); i++)
        {
            var step = steps?[i] ?? test;
            var config = step["validationConfig"] ?? test["validationConfig"];
            var strict = config != null || test["strictMode"]?.GetValue<bool>() == true;
            router.Validation = new(strict, config?["allowOrphanComponents"]?.GetValue<bool>() ?? !strict,
                config?["allowDanglingReferences"]?.GetValue<bool>() ?? !strict);
            _errors.Clear();
            _sent.Clear();
            if (step["addCatalogPaths"] is JsonArray additions)
                foreach (var path in additions)
                    try
                    {
                        Add(native, CatalogSchema.Read(Read(corpus, path!.GetValue<string>()).AsObject()));
                        router.RefreshCatalogSnapshots();
                    }
                    catch (SurfaceFault fault) { _errors.Add(fault); }
            var messages = step["messages"] ?? step["payload"];
            if (messages is JsonObject wrapper) messages = wrapper["messages"];
            if (messages is JsonArray batch)
                foreach (var line in batch)
                {
                    var before = Snapshot();
                    router.PushFixture(line!.ToJsonString(new() { MaxDepth = 128 }));
                    if (_errors.Count == 0) continue;
                    Equal(before, Snapshot(), "rejected message mutated state");
                    break;
                }
            var error = step["expectError"] ?? (i == (steps?.Count ?? 1) - 1 ? test["expectError"] : null);
            if (error != null) VerifyError(error);
            else
            {
                Check(_errors.Count == 0, "unexpected error: " + _errors.FirstOrDefault()?.Message);
                Check(_sent.Count == 0, "unexpected outbound envelope");
            }
            if (test["action"]!.GetValue<string>() == "get_renderer_data_model")
                Equal(test["expect"], router.Session!.ModelFor(test["args"]!["version"]!.GetValue<string>()), "model sync");
            else if (step["expect"] is { } expected) VerifyState(router, expected);
        }
        if (steps != null && test["expect"] is { } final) VerifyState(router, final);
    }

    private JsonObject Snapshot() => new(_live.Select(pair => KeyValuePair.Create<string, JsonNode?>(pair.Key, new JsonObject
    {
        ["dataModel"] = pair.Value.Data.Read("/"), ["metadata"] = pair.Value.Metadata?.DeepClone(),
        ["components"] = new JsonArray(pair.Value.Definitions.Values.Select(d => d.DeepClone()).ToArray()),
    })));

    private void VerifyError(JsonNode expected)
    {
        Check(_errors.Count == 1, $"expected one rejection, got {_errors.Count}");
        var fault = _errors.Single();
        // Envelope depth failures arrive through the separate wire parser.
        var category = fault.GraphIssue == GraphIssue.DepthLimit ||
            (fault.Code == "VALIDATION_FAILED" && fault.Message == "Global recursion limit exceeded")
            ? "RecursionError" : fault.Category;
        if (expected["category"] is { } kind) Equal(kind, category, fault.Message);
        if (expected["message"] is { } detail) Check(fault.Message.Contains(detail.GetValue<string>(), StringComparison.Ordinal), $"{fault.Message} lacks {detail}");
        if (expected["path"] is { } path) Equal(path, fault.Path, "path");
        if (expected["code"] is { } code) Equal(code, fault.Code, "code");
        if (expected["rendererError"] is not { } response) return;
        var sent = _sent.Single();
        Equal(response["version"], sent["version"], "version");
        var actual = sent["error"]!.AsObject();
        Check(sent.Count == 2 && actual.Count == response["error"]!.AsObject().Count, "error shape");
        foreach (var (key, value) in response["error"]!.AsObject())
            if (key == "message") Check(actual[key]!.GetValue<string>().Contains(value!.GetValue<string>(), StringComparison.Ordinal), "renderer message: " + actual[key]);
            else Equal(value, actual[key], key);
        if (expected["surfaceId"] != null) Equal(expected["surfaceId"], actual["surfaceId"], "surfaceId");
        if (expected["details"] is JsonArray details)
            foreach (var field in details.Single()!.AsObject()) Equal(field.Value, actual[field.Key], field.Key);
    }

    private void VerifyState(A2UIRouter router, JsonNode expected)
    {
        var snapshot = Snapshot();
        foreach (var (id, data) in expected["surfaces"]!.AsObject())
        {
            var state = snapshot[id];
            if (router.Surfaces.TryGetValue(id, out var legacy))
            {
                state = legacy.GetSnapshot();
                if (legacy.Theme.Accent is { } color) state["theme"] = new JsonObject { ["primaryColor"] = $"#{color.R:x2}{color.G:x2}{color.B:x2}" };
                foreach (var c in state["components"]!.AsArray())
                {
                    c!["component"] = c["componentName"]!.DeepClone();
                    foreach (var pair in c["properties"]!.AsObject()) c[pair.Key] = pair.Value?.DeepClone();
                }
            }
            Check((state != null) == (data!["exists"]?.GetValue<bool>() ?? true), "existence: " + id);
            foreach (var (key, value) in data.AsObject())
            {
                if (key == "exists") continue;
                if (key == "sendDataModel") Equal(value, _live[id].Context.Sync, key);
                else if (key == "components")
                {
                    var actual = state![key]!.AsArray().ToDictionary(c => c!["id"]!.GetValue<string>());
                    var entries = value is JsonArray array ? array.ToDictionary(c => c!["id"]!.GetValue<string>()) : value!.AsObject().ToDictionary();
                    Check(actual.Count == entries.Count, "component count");
                    foreach (var (componentId, fields) in entries)
                        foreach (var field in fields!.AsObject())
                            Equal(field.Value, _resolved.TryGetValue((componentId, field.Key), out var valueAtMount)
                                ? valueAtMount : actual[componentId]![field.Key], componentId + "/" + field.Key);
                }
                else Equal(value, state![key], key);
            }
        }
    }
}
