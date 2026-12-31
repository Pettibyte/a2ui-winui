#if A2UI_CORPUS
using System.Text.Json;
using System.Text.Json.Nodes;
using A2UI.WinUI.Expressions;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;
using Json.Schema;
using Xunit;

// Invoked by IntegratedTests.PinnedSchemaCorpus. These checks have no behavioral receipts.
internal static class SchemaCorpusTests
{
    private const string Incoming = "agent_to_renderer.json";

    internal static void Verify(string root, NativeCatalog native)
    {
        var spec = Path.Combine(root, "specification/v1_0");
        var cases = Path.Combine(spec, "test/cases");
        var basic = Schemas(spec, Read(Path.Combine(root, "catalogs/basic/v1/catalog.json")));
        var testing = Schemas(spec, Read(Path.Combine(spec, "test/testing_catalog.json")));
        var options = new EvaluationOptions
        {
            RequireFormatValidation = true,
            OutputFormat = OutputFormat.Flag,
#pragma warning disable CS0618 // Scope the XID format to this evaluation without changing a global dialect.
            FormatRegistry = new FormatRegistry(new IdentifierFormat()),
#pragma warning restore CS0618
        };
        int validations = 0, production = 0, transitions = 0;
        void Check(string name, string schema, bool useTesting, JsonNode? data, bool expected, bool legacy = false)
        {
            var validator = (useTesting ? testing : basic)[schema];
            var valid = validator.Evaluate(JsonSerializer.SerializeToElement(data), options).IsValid;
            Assert.True(valid == expected, $"{name} ({schema}) expected valid={expected}, got {valid}");
            validations++;
            if (schema != Incoming || useTesting) return;

            // core/validator_v1_0.yaml requires dual-read during the transition. The sender
            // schema above must reject bare metadata and the live receiver must accept it.
            if (legacy)
            {
                Assert.False(expected);
                transitions++;
            }
            Assert.True(Accepts(native, data!.AsObject()) == (expected || legacy), $"WinUI mismatch in {name}");
            production++;
        }

        foreach (var file in Directory.GetFiles(cases, "*.json").Order(StringComparer.Ordinal))
        {
            var suite = Read(file);
            bool useTesting = suite["catalog"] != null;
            if (useTesting) Assert.Equal("testing_catalog.json", (string?)suite["catalog"]);
            foreach (var row in suite["tests"]!.AsArray())
            {
                var description = (string)row!["description"]!;
                var legacy = Path.GetFileName(file) == "initial_state_validation.json" &&
                    description == "Invalid: component with bare legacy metadata on envelope";
                Check($"{Path.GetFileName(file)} / {description}", (string)suite["schema"]!, useTesting,
                    row["data"], (bool)row["valid"]!, legacy);
            }
        }
        Assert.Equal(183, validations);
        int line = 0;
        foreach (var message in File.ReadLines(Path.Combine(cases, "contact_form_example.jsonl")))
            if (!string.IsNullOrWhiteSpace(message))
                Check($"contact_form_example.jsonl line {++line}", Incoming, false, JsonNode.Parse(message), true);
        Assert.Equal(187, validations);
        Assert.Equal(112, production);
        Assert.Equal(1, transitions);
    }

    private static bool Accepts(NativeCatalog native, JsonObject message)
    {
        try
        {
            var envelope = VersionedEnvelope.Read(message);
            if (envelope.Body["components"] is not JsonArray components) return true;
            var catalogs = native.Capture((string)envelope.Body["surfaceId"]!, PureFunctions.Basic);
            for (int i = 0; i < components.Count; i++)
            {
                var definition = catalogs.Normalize(components[i]!.AsObject(), i, strict: true);
                if (native.Resolve(definition, PureFunctions.Basic)?.Validate(definition) != true) return false;
            }
            return true;
        }
        catch (SurfaceFault) { return false; }
        catch (FormatException) { return false; }
    }

    private static JsonObject Read(string path) => JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();

    // Compose the pinned wire schemas with a single catalog as in test/run_tests.py.
    // Put component/function schemas under $defs so they remain addressable by a
    // Draft 2020-12 validator that treats custom catalog keys as annotations.
    private static Dictionary<string, JsonSchema> Schemas(string spec, JsonObject catalog)
    {
        var build = new BuildOptions
        {
            SchemaRegistry = new SchemaRegistry { Fetch = (uri, _) => throw new InvalidDataException($"External schema {uri}") }
        };
        JsonObject Load(string file) => Read(Path.Combine(spec, "json", file));
        JsonSchema Compile(JsonObject document) => JsonSchema.FromText(document.ToJsonString(), build);
        static JsonObject Ref(string path) => new() { ["$ref"] = path };
        var common = Load("common_types.json");
        var defs = common["$defs"]!.AsObject();
        // .NET regex does not implement Unicode XID_Start/XID_Continue.
        Assert.Equal(Identifier.XidPattern, (string?)defs["ComponentId"]!["pattern"]);
        defs["ComponentId"]!.AsObject().Remove("pattern");
        defs["ComponentId"]!["format"] = IdentifierFormat.Name;
        var extensions = defs["Extensions"]!.AsObject();
        Assert.True(extensions["patternProperties"]![Identifier.XidPattern] is JsonObject { Count: 0 });
        Assert.False((bool)extensions["additionalProperties"]!);
        extensions.Remove("patternProperties");
        extensions.Remove("additionalProperties");
        extensions["propertyNames"] = new JsonObject { ["format"] = IdentifierFormat.Name };

        foreach (var (name, schema) in catalog["$defs"]!.AsObject()) defs.Add(name, schema!.DeepClone());
        foreach (var group in new[] { "components", "functions" })
        {
            foreach (var (name, schema) in catalog[group]!.AsObject())
                defs.Add($"{group}_{name}", schema!.DeepClone());
            var union = group == "components" ? "anyComponent" : "anyFunction";
            foreach (var branch in defs[union]!["oneOf"]!.AsArray())
                branch!["$ref"] = ((string)branch["$ref"]!).Replace($"#/{group}/", $"#/$defs/{group}_", StringComparison.Ordinal);
        }
        defs["FunctionCall"]!["allOf"]!.AsArray().Add(new JsonObject
        {
            ["oneOf"] = new JsonArray(Ref("#/$defs/IndexSystemFunction"), Ref("#/$defs/anyFunction"))
        });
        Compile(common);
        var inbound = Load(Incoming);
        var component = inbound["$defs"]!["Component"]!;
        component["allOf"]!.AsArray().Add(Ref("common_types.json#/$defs/anyComponent"));
        component["unevaluatedProperties"] = false;
        return new()
        {
            [Incoming] = Compile(inbound),
            ["renderer_to_agent.json"] = Compile(Load("renderer_to_agent.json")),
            ["catalog_definition.json"] = Compile(Load("catalog_definition.json")),
            ["agent_capabilities.json"] = Compile(Load("agent_capabilities.json")),
        };
    }

    private sealed class IdentifierFormat() : Format("a2ui-xid")
    {
        internal const string Name = "a2ui-xid";
        public override bool Validate(JsonElement value, out string? errorMessage)
        {
            errorMessage = null;
            return value.ValueKind != JsonValueKind.String || Identifier.Valid(value.GetString()!);
        }
    }
}
#endif
