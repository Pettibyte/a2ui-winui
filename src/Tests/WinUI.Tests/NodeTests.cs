// Node lifetime oracle. Production Text and mounted slots with test-only Card, Button, Column and custom probes.
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Xaml.Controls;
using TextRenderer = A2UI.WinUI.Rendering.Renderers.Text;

internal sealed class NodeTests : IVersionOnePeer
{
    private readonly JsonArray _events = [];
    private readonly Dictionary<MountedComponent, int> _props = [], _metadata = [];
    private readonly Dictionary<MountedComponent, JsonObject> _actions = [];
    private readonly Dictionary<MountedComponent, JsonObject> _fields = [];
    private VersionedSurface? _surface;
    private readonly List<JsonObject> _sent = [];

    public bool TrySend(JsonObject envelope, JsonObject? metadata)
    {
        _sent.Add(envelope);
        return true;
    }

    internal static async Task RunAsync(StackPanel panel, string corpus)
    {
        foreach (var row in JsonNode.Parse(File.ReadAllText(Path.Combine(corpus, "nodes.json")))!.AsArray())
        {
            var test = row!["case"]!;
            var key = $"{row["suite"]} {test["name"]}";
            try { await new NodeTests().ReplayAsync(panel, corpus, test); }
            catch (Exception ex) { throw new InvalidOperationException(key, ex); }
            NativeEvidence.Emit(new Receipt.Passed((string)row["suite"]!, (string)test["name"]!));
        }
    }

    private void Watch(MountedComponent node)
    {
        node.PropertyChanged += _ => _props[node] = _props.GetValueOrDefault(node) + 1;
        node.MetadataChanged += () => _metadata[node] = _metadata.GetValueOrDefault(node) + 1;
    }

    private ComponentFactory Probe(JsonNode schema) => new(_ => true, d => d["child"] is { } child ? [(string)child!] : [],
        (definition, node) =>
        {
            Watch(node);
            var fields = _fields[node] = new JsonObject();
            foreach (var (key, spec) in CatalogSchema.Fields(schema))
            {
                if (!definition.ContainsKey(key) || key is "component" or "children" or "child") continue;
                var reference = ((string?)spec?["$ref"])?.Split('/')[^1];
                if (reference == "Action") _actions[node] = definition[key]!.AsObject();
                else if (reference is "DataBinding" or "FunctionCall" || spec?["oneOf"] is JsonArray)
                    node.BindProperty(key, definition[key], _ => { }, boolean: spec?["oneOf"] is JsonArray choices && choices.Any(c => (string?)c?["type"] == "boolean"));
                else node.Bind(definition[key], v => fields[key] = v?.DeepClone());
            }
            var view = new StackPanel();
            foreach (var slot in node.Children) view.Children.Add(slot.View);
            return view;
        }, ChildTemplate.FromChildren);

    private async Task ReplayAsync(StackPanel panel, string corpus, JsonNode test)
    {
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new() { Peer = this, AllowDisclosure = (_, _) => true });
        var native = router.Catalog!;
        var text = TextRenderer.Factory with { Create = (def, node) =>
        {
            Watch(node);
            return TextRenderer.Factory.Create(def, node);
        } };
        var fixture = test["_nodeFixture"]!;
        var path = (string)fixture["catalog"]!;
        var basic = path == "../catalogs/basic/v1/catalog.json";
        var schema = CatalogSchema.Read(basic ? BasicSchema.Builtin : JsonNode.Parse(File.ReadAllText(Path.Combine(corpus, "conformance", path)))!.AsObject());
        if (basic)
        {
            var probes = Catalog.Compose(CardHarness.FixtureId, [BasicComponents.Text, BasicComponents.Button, BasicComponents.Card]);
            probes.Factories["Text"] = text;
            foreach (var name in new[] { "Card", "Button" }) probes.Factories[name] = Probe(schema.Components[name]!);
            router.AddCatalog(probes);
        }
        else
        {
            native.AddSchema(schema);
            foreach (var (name, spec) in schema.Components) native.Register(schema.Id, name, Probe(spec!));
        }
        router.VersionedCreated += s => { _surface = s; panel.Children.Add(s.Root); };
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        var errors = new List<SurfaceFault>();
        router.Rejected += errors.Add;
        if ((bool?)fixture["surface"] != false)
            router.Push(new JsonObject { ["version"] = "1.0", ["createSurface"] = new JsonObject
            {
                ["surfaceId"] = "s", ["catalogId"] = basic ? CardHarness.FixtureId : schema.Id, ["dataModel"] = fixture["data"]!.DeepClone(),
                ["components"] = fixture["components"]!.DeepClone(),
            } }.ToJsonString());
        Check(errors.Count == 0, errors.FirstOrDefault()?.Message ?? "create");
        var before = Inspect(test["expect"]!, []);
        foreach (var step in test["steps"]!.AsArray())
        {
            _props.Clear(); _metadata.Clear(); _sent.Clear(); _events.Clear();
            switch ((string?)step!["op"])
            {
                case "process_messages":
                    router.PushFixture(string.Join('\n', step["messages"]!.AsArray().Select(m => m!.ToJsonString())));
                    break;
                case "update_components":
                    router.Push(new JsonObject { ["version"] = "1.0", ["updateComponents"] = new JsonObject
                        { ["surfaceId"] = "s", ["components"] = step["components"]!.DeepClone() } }.ToJsonString());
                    break;
                case "invoke":
                    var source = before[(string)step["node"]!];
                    Check((string?)step["property"] == "action" && await source.InvokeAsync(_actions[source], step["metadata"] as JsonObject), "action");
                    break;
                case "write":
                    Check(before[(string)step["node"]!].WriteProperty((string)step["property"]!, step["value"]), "write");
                    break;
                case "set_data": Check(_surface!.Data.Write((string)step["path"]!, step["value"]), "model"); break;
                default: throw new InvalidOperationException("unknown node step");
            }
            Check(errors.Count == 0, errors.FirstOrDefault()?.Message ?? "operation");
            before = Inspect(step["expect"]!, before);
        }
        router.ResetAll();
        Check(panel.Children.Count == 0 && _surface!.Data.SubscriptionCount == 0, "teardown");
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }

    private static void Equal(JsonNode? expected, JsonNode? actual, string label) =>
        Check(JsonNode.DeepEquals(expected, actual), $"{label}: {actual} != {expected}");

    private Dictionary<string, MountedComponent> Inspect(JsonNode expected, Dictionary<string, MountedComponent> before)
    {
        var nodes = new Dictionary<string, MountedComponent>();
        void Visit(string key, MountedComponent node)
        {
            nodes.Add(key, node);
            var def = _surface!.Definitions[node.DefinitionId];
            for (int i = 0; i < node.Children.Count; i++) Visit(key + (def.ContainsKey("child") ? "/child" : $"/children/{i}"), node.Children[i]);
        }
        if (_surface?.Tree is { } root) Visit("root", root);
        Check(nodes.Count == expected["nodes"]!.AsObject().Count, "node count");
        foreach (var (key, record) in expected["nodes"]!.AsObject())
        {
            var node = nodes[key];
            var definition = _surface!.Definitions[node.DefinitionId];
            foreach (var (field, value) in record!.AsObject())
            {
                if (field == "props")
                {
                    foreach (var (prop, oracle) in value!.AsObject())
                    {
                        JsonNode? actual = prop switch
                        {
                            "child" => new JsonObject { ["node"] = nodes.Single(p => p.Value == node.Children.Single()).Key },
                            "children" => new JsonArray(node.Children.Select(c => new JsonObject { ["node"] = nodes.Single(p => p.Value == c).Key }).ToArray()),
                            "action" => new JsonObject { ["action"] = _actions.ContainsKey(node) },
                            _ when _fields.TryGetValue(node, out var fields) && fields.ContainsKey(prop) => fields[prop],
                            _ => new JsonObject { ["value"] = node.ValueOf(prop), ["writable"] = node.Writable(prop) },
                        };
                        Equal(oracle, actual, prop);
                        if (prop == "text") Equal(oracle!["value"], ((TextBlock)node.View).Text, "native text");
                    }
                }
                else Equal(value, field switch
                {
                    "metadata" => node.Metadata,
                    "component_id" => node.DefinitionId,
                    "type" => definition["component"],
                    "data_path" => node.Scope.BasePath,
                    "state" => node.View.Parent != null ? "resolved" : "pending",
                    _ => throw new InvalidOperationException(field),
                }, field);
            }
        }
        foreach (var id in expected["same_nodes"]?.AsArray() ?? []) Check(before[(string)id!] == nodes[(string)id!], "identity");
        foreach (var (key, value) in expected["data"]?.AsObject() ?? []) Equal(value, _surface!.Data.Read(key), key);
        foreach (var name in new[] { "emissions", "metadata_emissions", "created_emissions" })
        {
            if (expected[name] is not JsonObject counts) continue;
            var observed = name == "metadata_emissions" ? _metadata : _props;
            foreach (var (id, node) in nodes)
                if (before.ContainsValue(node) == (name != "created_emissions"))
                    Check(observed.GetValueOrDefault(node) == ((int?)counts[id] ?? 0), name + " " + id);
        }
        foreach (var message in _sent)
        {
            var body = message["action"]!.DeepClone().AsObject();
            Check(body.Remove("timestamp") && (string?)body["surfaceId"] == "s", "action envelope");
            body.Remove("surfaceId");
            body["source_component_id"] = body["sourceComponentId"]!.DeepClone();
            body.Remove("sourceComponentId");
            _events.Add(body);
        }
        Equal(expected["events"] ?? new JsonArray(), _events, "events");
        return nodes;
    }
}
