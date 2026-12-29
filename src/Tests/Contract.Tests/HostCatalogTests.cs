// Host catalog registration and load-time document validation. These tests exercise the
// public contract through the internal seams; no dispatcher is required.
using System.Text.Json.Nodes;
using A2UI.WinUI.Expressions;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;
using Xunit;

public sealed class HostCatalogTests
{
    [Theory]
    [InlineData("℘item", true)]
    [InlineData("_a·3", true)]
    [InlineData("𐐀x", true)]
    [InlineData("a℘", true)]
    [InlineData("·a", false)]
    [InlineData("a😀", false)]
    [InlineData("ͺx", false)] // U+037A is a letter but not XID_Start.
    public void WireAndExpressionsUseTheSameIdentifierProfile(string name, bool valid)
    {
        var basic = new BasicSchema(null, validateChildIds: true);
        var common = new BasicSchema("common", (_, _) => true);
        Assert.Equal(valid, basic.Common("ComponentId", name));
        foreach (var (id, expected) in new[]
        {
            ("root", true), ("user_card", true), ("userCard", true), ("_private", true), ("ünïcode", true),
            ("user-card", false), ("1st_item", false), ("has space", false), ("root\n", false), ("", false),
        })
            Assert.Equal(expected, common.Common("ComponentId", id));
        Assert.Equal(Identifier.XidPattern, WireSchemas.CommonTypes()["$defs"]!["ComponentId"]!["pattern"]!.GetValue<string>());
        Assert.Equal(Identifier.XidPattern, BasicSchema.Builtin["types"]!["ComponentId"]!["pattern"]!.GetValue<string>());
        Assert.Equal(valid, basic.Common("Extensions", new JsonObject { [name] = true }));
        var expression = "${" + name + "(" + name + ": 1)}";
        if (valid) Assert.NotEmpty(ExpressionTemplate.Parse(expression));
        else Assert.Throws<FormatException>(() => ExpressionTemplate.Parse(expression));
    }

    [Theory]
    [InlineData("4", true)]
    [InlineData("4.0", true)]
    [InlineData("4e0", true)]
    [InlineData("40e-1", true)]
    [InlineData("4.5", false)]
    [InlineData("4.00000000000000000000001", false)]
    [InlineData("1e-100", false)]
    public void IntegerUsesDecimalValue(string number, bool accepted)
    {
        var schema = CatalogSchema.Read(new(), "app");
        Assert.Equal(accepted, schema.Matches(Parse("""{"type":"integer"}"""), JsonNode.Parse(number), new BasicSchema(null)));
    }

    private static NativeCatalog Registry(VersionOneCatalog[] inputs)
    {
        var catalogs = inputs.Select(input =>
        {
            var catalog = A2UI.WinUI.Hosting.Catalog.FromJson(input.Schema);
            foreach (var pair in input.Components) catalog.Builders.Add(pair.Key, pair.Value);
            return catalog;
        });
        return NativeCatalog.Create(new(), [BasicCatalog.V1, .. catalogs], null);
    }

    private const string BasicId = PureFunctions.Basic;
    private const string ExampleId = "https://example.invalid/catalogs/example.json";

    private static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();

    private static string ExampleDocument(string catalogId = ExampleId) => $$"""
        {
          "catalogId": "{{catalogId}}",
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
        """;

    private static VersionOneCatalog Catalog(string id = ExampleId) => new(
        Parse(ExampleDocument(id)),
        new Dictionary<string, VersionOneComponent>(StringComparer.Ordinal)
        {
            ["Frame"] = new((_, _) => null!, null, null),
            ["Caption"] = new((_, _) => null!, null, null),
        });

    [Fact]
    public void ValidCatalogRegistersWithOrdinarySnapshots()
    {
        var catalogs = HostCatalogRegistration.Build([Catalog(), Catalog("second-catalog")]);
        Assert.Equal(2, catalogs.Count);
        Assert.Equal(ExampleId, catalogs[0].Schema.Id);
        Assert.Equal("1.0", catalogs[0].Schema.Version);
        Assert.Equal(["Caption", "Frame"], catalogs[0].Components.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.NotNull(catalogs[0].Schema.Components["Frame"]);
        // Basic keeps its own ID and its own registration stays separate.
        Assert.DoesNotContain(BasicId, catalogs.Select(entry => entry.Schema.Id));
    }

    [Fact]
    public void NullEntriesAndMissingDelegatesAreRejected()
    {
        var nullCatalog = Assert.Throws<ArgumentException>(() => HostCatalogRegistration.Build([null!]));
        Assert.Contains("Catalogs[0] must not be null", nullCatalog.Message);
        var nullSchema = Assert.Throws<ArgumentException>(() => HostCatalogRegistration.Build(
            [new VersionOneCatalog(null!, new Dictionary<string, VersionOneComponent>())]));
        Assert.Contains("Schema must not be null", nullSchema.Message);
        var nullComponents = Assert.Throws<ArgumentException>(() => HostCatalogRegistration.Build(
            [new VersionOneCatalog(Parse(ExampleDocument()), null!)]));
        Assert.Contains("Components must not be null", nullComponents.Message);
        var nullEntry = Assert.Throws<ArgumentException>(() => HostCatalogRegistration.Build(
            [new VersionOneCatalog(Parse(ExampleDocument()),
                new Dictionary<string, VersionOneComponent> { ["Caption"] = null! })]));
        Assert.Contains("null entry", nullEntry.Message);
        var noCreate = Assert.Throws<ArgumentException>(() => HostCatalogRegistration.Build(
            [new VersionOneCatalog(Parse(ExampleDocument()),
                new Dictionary<string, VersionOneComponent>
                {
                    ["Frame"] = new((_, _) => null!, null, null),
                    ["Caption"] = new(null!, null, null),
                })]));
        Assert.Contains("has no Create factory", noCreate.Message);
    }

    [Fact]
    public void BlankDuplicateAndBasicCollisionIdsAreRejected()
    {
        var blank = Assert.Throws<ArgumentException>(() => HostCatalogRegistration.Build([Catalog("   ")]));
        Assert.Contains("non-blank string", blank.Message);
        var duplicate = Assert.Throws<ArgumentException>(() => HostCatalogRegistration.Build([Catalog(), Catalog()]));
        Assert.Contains("duplicates the catalogId", duplicate.Message);
        var basic = Assert.Throws<ArgumentException>(() => HostCatalogRegistration.Build([Catalog(BasicId)]));
        Assert.Contains("replaces the Basic catalog", basic.Message);
    }

    [Fact]
    public void FactorySetMustMatchTheDeclaredComponents()
    {
        var missing = Assert.Throws<ArgumentException>(() => HostCatalogRegistration.Build(
            [new VersionOneCatalog(Parse(ExampleDocument()),
                new Dictionary<string, VersionOneComponent> { ["Caption"] = new((_, _) => null!, null, null) })]));
        Assert.Contains("has no factory for component 'Frame'", missing.Message);
        var extra = Assert.Throws<ArgumentException>(() => HostCatalogRegistration.Build(
            [new VersionOneCatalog(Parse(ExampleDocument()),
                new Dictionary<string, VersionOneComponent>
                {
                    ["Frame"] = new((_, _) => null!, null, null),
                    ["Caption"] = new((_, _) => null!, null, null),
                    ["Unknown"] = new((_, _) => null!, null, null),
                })]));
        Assert.Contains("has no declared component for factory 'Unknown'", extra.Message);
    }

    [Fact]
    public void EqualNamesInDifferentCatalogsAreIndependent()
    {
        var catalog = Registry([Catalog(), Catalog("other")]);
        var example = Parse($$"""{"component":"Caption","id":"c","@catalogId":"{{ExampleId}}","text":"x"}""");
        var second = Parse("""{"component":"Caption","id":"c","@catalogId":"other","text":"x"}""");
        var first = catalog.Resolve(example, ExampleId);
        Assert.NotNull(first);
        Assert.NotNull(catalog.Resolve(second, "other"));
        Assert.NotSame(first, catalog.Resolve(second, "other"));
        Assert.Null(catalog.Resolve(Parse("""{"component":"Caption","id":"c","@catalogId":"missing","text":"x"}"""), "unknown"));
        Assert.Equal("1.0", catalog.ProtocolOf(ExampleId));
    }

    [Fact]
    public void RegistrationCopiesDocumentsAndSnapshotsEntries()
    {
        var document = Parse(ExampleDocument());
        var components = new Dictionary<string, VersionOneComponent>(StringComparer.Ordinal)
        {
            ["Frame"] = new((_, _) => null!, null, null),
            ["Caption"] = new((_, _) => null!, null, null),
        };
        var catalogs = HostCatalogRegistration.Build([new VersionOneCatalog(document, components)]);
        // Mutate the host's original inputs after registration.
        document["components"]!["Caption"]!["properties"]!["text"] = JsonValue.Create("tampered");
        document["components"]!.AsObject().Remove("Frame");
        components.Remove("Caption");
        components["Extra"] = new VersionOneComponent((_, _) => null!, null, null);
        var entry = Assert.Single(catalogs);
        Assert.NotNull(entry.Schema.Components["Frame"]);
        Assert.NotNull(entry.Schema.Components["Caption"]);
        Assert.Equal(2, entry.Components.Count);
        Assert.True(entry.Components.ContainsKey("Frame"));
        Assert.True(entry.Components.ContainsKey("Caption"));
        Assert.False(entry.Components.ContainsKey("Extra"));
    }

    [Theory]
    [InlineData("""{"catalogId":"x","components":{}}""", "protocolVersion")]
    [InlineData("""{"catalogId":"x","protocolVersion":"0.9","components":{}}""", "protocolVersion")]
    [InlineData("""{"catalogId":"x","protocolVersion":10,"components":{}}""", "protocolVersion")]
    [InlineData("""{"catalogId":"x","protocolVersion":"1.0","components":{},"extra":1}""", "Unsupported root key")]
    [InlineData("""{"catalogId":"x","protocolVersion":"1.0","components":[]}""", "components must be an object")]
    [InlineData("""{"catalogId":5,"protocolVersion":"1.0"}""", "catalogId")]
    [InlineData("""{"protocolVersion":"1.0"}""", "catalogId")]
    [InlineData("""{"catalogId":"x","protocolVersion":"1.0","title":5}""", "title must be a string")]
    [InlineData("""{"catalogId":"x","protocolVersion":"1.0","metadata":{"other":1}}""", "metadata")]
    [InlineData("""{"catalogId":"x","protocolVersion":"1.0","$defs":[]}""", "$defs must be an object")]
    public void DocumentShapeRejections(string document, string fragment)
    {
        var error = Assert.Throws<ArgumentException>(() => HostCatalogDocument.Read(Parse(document)));
        Assert.Contains(fragment, error.Message);
    }

    [Theory]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Other"},"a":{"$ref":"common_types.json#/$defs/DynamicString"}},"required":["component"]}""", "matching the catalog entry name")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame","description":"extra"},"a":{"$ref":"common_types.json#/$defs/DynamicString"}},"required":["component"]}""", "matching the catalog entry name")]
    [InlineData("""{"type":"string","properties":{"component":{"const":"Frame"}},"required":["component"]}""", "type must be \"object\"")]
    [InlineData("""{"type":"object","anyOf":[],"properties":{"component":{"const":"Frame"}},"required":["component"]}""", "unsupported key 'anyOf'")]
    [InlineData("""{"type":"object","oneOf":[],"properties":{"component":{"const":"Frame"}},"required":["component"]}""", "unsupported key 'oneOf'")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"type":"string","id":"x"}},"required":["component"]}""", "unsupported keyword 'id'")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"@catalogId":{"type":"string"}},"required":["component"]}""", "envelope property '@catalogId'")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"id":{"type":"string"}},"required":["component"]}""", "envelope property 'id'")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"type":"number","maximum":"3"}},"required":["component"]}""", "maximum must be a number")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"type":"string","minLength":-1}},"required":["component"]}""", "minLength must be a nonnegative integer")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"type":"string","format":"unsupported"}},"required":["component"]}""", "format is unsupported")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"if":{"type":"string"}}},"required":["component"]}""", "requires both if and then")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"not":{"type":"string"}}},"required":["component"]}""", "unsupported keyword 'not'")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"type":"array","minItems":-1}},"required":["component"]}""", "minItems must be a nonnegative integer")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"$ref":"https://example.com/other.json#/$defs/X"}},"required":["component"]}""", "allowed common_types.json")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"$ref":"common_types.json#/$defs/ComponentCommon"}},"required":["component"]}""", "allowed common_types.json")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"$ref":"#/components/Caption"}},"required":["component"]}""", "allowed common_types.json")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"$ref":"#/$defs/Missing"}},"required":["component"]}""", "local leaf definition")]
    [InlineData("""{"type":"object","allOf":[{"$ref":"common_types.json#/$defs/ComponentCommon"}],"properties":{"component":{"const":"Frame"}},"required":["component"]}""", "not an allowed common trait")]
    [InlineData("""{"type":"object","allowedParents":["Surface","Surface"],"properties":{"component":{"const":"Frame"}},"required":["component"]}""", "must not repeat")]
    public void ComponentRejections(string component, string fragment)
    {
        var document = Parse("""{"catalogId":"x","protocolVersion":"1.0","components":{"Frame":FRAME}}""".Replace("FRAME", component));
        var error = Assert.Throws<ArgumentException>(() => HostCatalogDocument.Read(document));
        Assert.Contains(fragment, error.Message);
    }

    [Fact]
    public void ValidComponentWithTraitMetadataAndCompositionConstraintsRegisters()
    {
        var document = Parse("""
            {"catalogId":"x","protocolVersion":"1.0","components":{"Frame":{
              "type":"object",
              "allOf":[{"$ref":"common_types.json#/$defs/Checkable"}],
              "allowedParents":["Surface"],"allowedChildren":["Caption"],
              "metadata":{"extensions":{"org_example":{"theme":"dark"}}},
              "properties":{"component":{"const":"Frame"},"a":{"$ref":"common_types.json#/$defs/DynamicString"}},
              "required":["component"]}}}
            """);
        var schema = HostCatalogDocument.Read(document);
        var frame = schema.Components["Frame"]!.AsObject();
        Assert.Equal("object", frame["type"]!.GetValue<string>());
        var declaration = document["components"]!["Frame"]!.AsObject();
        declaration.Remove("required");
        Assert.Throws<ArgumentException>(() => HostCatalogDocument.Read(document));
        declaration["required"] = new JsonArray("component");
        declaration["properties"]!["a"] = Parse("""{"type":"string","pattern":"["}""");
        Assert.Throws<ArgumentException>(() => HostCatalogDocument.Read(document));
        // CatalogSchema keeps the authored composition constraints for the graph checks.
        Assert.NotNull(frame["allowedParents"]);
    }

    [Fact]
    public void SurfaceComponentNameIsReserved()
    {
        var document = Parse("""
            {"catalogId":"x","protocolVersion":"1.0","components":{
              "Surface":{"type":"object","properties":{"component":{"const":"Surface"}},"required":["component"]}}}
            """);
        var error = Assert.Throws<ArgumentException>(() => HostCatalogDocument.Read(document));
        Assert.Contains("reserved", error.Message);
    }

    [Theory]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"},"args":{"type":"object","properties":{"v":{"type":"string"}},"required":["v"]}},"required":["@call","args"],"returnType":"string"}""", null)]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"}},"required":["@call"],"returnType":"string","deprecated":true,"x-deprecated-reason":"Use other"}""", null)]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"}},"required":["@call"],"returnType":"string","deprecated":"yes"}""", "deprecated")]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"}},"required":["@call"],"returnType":"string","x-deprecated-reason":true}""", "x-deprecated-reason")]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"Other"}},"required":["@call"],"returnType":"string"}""", "matching the catalog entry name")]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"}},"returnType":"string"}""", "required")]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"}},"required":["value"],"returnType":"string"}""", "must contain")]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"},"extra":{"type":"string"}},"required":["@call"],"returnType":"string"}""", "may only describe")]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"}},"required":["@call"]}""", "returnType")]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"}},"required":["@call"],"returnType":"integer"}""", "returnType")]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"}},"required":["@call"],"returnType":"string","allowedCallers":"admin"}""", "allowedCallers")]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"}},"required":["@call"],"returnType":"string","requiresUserActivation":"yes"}""", "requiresUserActivation")]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"}},"required":["@call"],"returnType":"string","maximum":3}""", "unsupported key")]
    public void FunctionRejections(string definition, string? fragment)
    {
        var document = Parse("""{"catalogId":"x","protocolVersion":"1.0","functions":{"ping":DEFINITION}}""".Replace("DEFINITION", definition));
        if (fragment is null)
        {
            var schema = HostCatalogDocument.Read(document);
            var function = schema.Export()["functions"]!["ping"]!;
            if (function["deprecated"] != null) Assert.True(function["deprecated"]!.GetValue<bool>());
            if (function["x-deprecated-reason"] != null) Assert.Equal("Use other", (string?)function["x-deprecated-reason"]);
            return;
        }
        var error = Assert.Throws<ArgumentException>(() => HostCatalogDocument.Read(document));
        Assert.Contains(fragment, error.Message);
    }

    [Fact]
    public void UserActivationRequiresRendererOnly()
    {
        var document = Parse("""
            {"catalogId":"x","protocolVersion":"1.0","functions":{"ping":{
              "type":"object","properties":{"@call":{"const":"ping"}},"required":["@call"],
              "returnType":"string","allowedCallers":"agentOnly","requiresUserActivation":true}}}
            """);
        var error = Assert.Throws<ArgumentException>(() => HostCatalogDocument.Read(document));
        Assert.Contains("requiresUserActivation requires rendererOnly", error.Message);
    }

    [Theory]
    [InlineData("""{"catalogId":"x","protocolVersion":"1.0","$defs":{"anyFunction":{"oneOf":[]}}}""", "anyComponent")]
    [InlineData("""{"catalogId":"x","protocolVersion":"1.0","components":{"Caption":{"type":"object","properties":{"component":{"const":"Caption"}},"required":["component"]}},"$defs":{"anyComponent":{"oneOf":[{"$ref":"#/components/Missing"}],"discriminator":{"propertyName":"component"}},"anyFunction":{"oneOf":[]}}}""", "missing components entry")]
    [InlineData("""{"catalogId":"x","protocolVersion":"1.0","components":{"Caption":{"type":"object","properties":{"component":{"const":"Caption"}},"required":["component"]}},"$defs":{"anyComponent":{"oneOf":[]},"anyFunction":{"oneOf":[]}}}""", "must declare discriminator")]
    [InlineData("""{"catalogId":"x","protocolVersion":"1.0","$defs":{"anyComponent":{"oneOf":[],"discriminator":{"propertyName":"component"}},"anyFunction":{"oneOf":[{"$ref":"https://example.com/x.json#/$defs/F"}]}}}""", "top-level functions entry")]
    [InlineData("""{"catalogId":"x","protocolVersion":"1.0","$defs":{"anyComponent":{"oneOf":[],"discriminator":{"propertyName":"component"}},"anyFunction":{"oneOf":[]},"Token":{"type":"object","properties":{"component":{"const":"Frame"}}}}}""", "must not define a component schema")]
    public void DefsRejections(string document, string fragment)
    {
        var error = Assert.Throws<ArgumentException>(() => HostCatalogDocument.Read(Parse(document)));
        Assert.Contains(fragment, error.Message);
    }

    [Fact]
    public void ValidFunctionCatalogRegistersAndGrantsNoExecutionRights()
    {
        var document = Parse("""
            {"catalogId":"hosted","protocolVersion":"1.0",
             "functions":{"ping":{"type":"object","properties":{"@call":{"const":"ping"}},"required":["@call"],"returnType":"string"}},
             "components":{}}
            """);
        var schema = HostCatalogDocument.Read(document);
        Assert.Contains("ping", schema.Functions.Select(pair => pair.Key));
        var catalog = NativeCatalog.Create(new(), [A2UI.WinUI.Hosting.Catalog.FromJson(document)], null);
        // The declaration validates, but registration grants no execution rights.
        var functions = catalog.Functions;
        Assert.Throws<SurfaceFault>(() => catalog.RemoteCall("hosted", "ping", new()));
        catalog.DeclareAgentFunction("hosted", "ping", _ => true);
        Assert.Equal("ping", (string?)catalog.RemoteCall("hosted", "ping", new())["@call"]);
        document["functions"]!["ping"]!["requiresUserActivation"] = true;
        var guarded = Registry(
            [new VersionOneCatalog(document, new Dictionary<string, VersionOneComponent>())]);
        guarded.DeclareAgentFunction("hosted", "ping", _ => true);
        Assert.Throws<SurfaceFault>(() => guarded.RemoteCall("hosted", "ping", new()));
        Assert.Equal("ping", (string?)guarded.RemoteCall("hosted", "ping", new(), () => true)["@call"]);
        Assert.False(functions.Contains("hosted", "ping"));
        Assert.Throws<FormatException>(() => functions.Require("hosted", "ping", false));
    }

    [Fact]
    public void SelectionUsesExplicitThenSurfaceCatalogAndRejectsUnknown()
    {
        var schema = HostCatalogDocument.Read(Parse(ExampleDocument()));
        var catalogs = new SurfaceCatalogs("s", ExampleId, new Dictionary<string, CatalogSchema?>(StringComparer.Ordinal)
        {
            [ExampleId] = schema,
            [BasicId] = CatalogDocuments.Builtin("1.0"),
        });
        var caption = Parse("""{"component":"Caption","id":"c","text":{"@path":"name"}}""");
        var missingCall = Parse("""{"component":"Caption","id":"c","text":{"@call":"formatString","args":{"value":"x"}}}""");
        Assert.Throws<SurfaceFault>(() => catalogs.Normalize(missingCall, 0, false));
        var normalized = catalogs.Normalize(caption, 0, false);
        Assert.Equal("Caption", normalized["component"]!.GetValue<string>());
        var explicitBasic = Parse($$"""{"component":"Text","id":"t","@catalogId":"{{BasicId}}","text":"hi"}""");
        Assert.Equal("Text", catalogs.Normalize(explicitBasic, 1, false)["component"]!.GetValue<string>());
        var unknown = Parse("""{"component":"Caption","id":"c","@catalogId":"missing","text":"x"}""");
        var fault = Assert.Throws<SurfaceFault>(() => catalogs.Normalize(unknown, 2, false));
        Assert.Equal("CATALOG_NOT_FOUND", fault.Code);
        var legacy = CatalogDocuments.Builtin("v0.8");
        var wrongVersion = new SurfaceCatalogs("s", legacy.Id, new Dictionary<string, CatalogSchema?>(StringComparer.Ordinal)
        {
            [legacy.Id] = legacy,
        });
        var old = Parse("""{"component":"Caption","id":"c","text":"x"}""");
        Assert.Equal("CATALOG_NOT_FOUND", Assert.Throws<SurfaceFault>(() => wrongVersion.Normalize(old, 0, false)).Code);
    }

    [Fact]
    public void SchemaKeysStayOrdinalWithCaseInsensitiveInput()
    {
        var document = JsonNode.Parse(ExampleDocument(), new JsonNodeOptions { PropertyNameCaseInsensitive = true })!.AsObject();
        var caption = document["components"]!["Caption"]!;
        caption["required"] = new JsonArray("component");
        caption["additionalProperties"] = false;
        var surface = Registry(
            [new VersionOneCatalog(document, Catalog().Components)]).Capture("s", ExampleId);
        surface.Normalize(Parse("""{"id":"c","component":"Caption","text":"ok"}"""), 0, false);
        Assert.Throws<SurfaceFault>(() => surface.Normalize(Parse("""{"id":"c","component":"Caption","TEXT":"wrong"}"""), 0, false));
    }

    [Fact]
    public void StreamingRejectsImpossibleChildIdentifiers()
    {
        var surface = Registry([Catalog()]).Capture("s", ExampleId);
        var frame = Parse("""{"id":"root","component":"Frame","heading":"pending","body":["later"]}""");
        surface.Normalize(frame, 0, false);
        frame["heading"] = "bad-id";
        Assert.Throws<SurfaceFault>(() => surface.Normalize(frame, 0, false));
        frame["heading"] = "pending";
        frame["body"] = new JsonArray("ünïcode");
        surface.Normalize(frame, 0, false);
        frame["body"] = new JsonArray("");
        Assert.Throws<SurfaceFault>(() => surface.Normalize(frame, 0, false));
        frame["body"] = new JsonArray("bad-id");
        Assert.Throws<SurfaceFault>(() => surface.Normalize(frame, 0, false));
        frame["body"] = Parse("""{"componentId":"ünïcode","path":"/rows"}""");
        surface.Normalize(frame, 0, false);
        frame["body"] = Parse("""{"componentId":"1bad","path":"/rows"}""");
        Assert.Throws<SurfaceFault>(() => surface.Normalize(frame, 0, false));
    }

    [Fact]
    public void WireCallsRespectSelectionSystemShapeAndRequiredKeys()
    {
        var input = Catalog();
        input.Schema["functions"] = Parse("""
            {"read":{"type":"object","properties":{"@call":{"const":"read"}},
                     "required":["@call","catalogId"],"returnType":"string"}}
            """);
        var native = Registry([input]);
        var caption = Parse("""{"id":"c","component":"Caption"}""");
        var call = Parse("""{"@call":"missing"}""");
        caption["text"] = call;
        call["catalogId"] = BasicId;
        var surface = native.Capture("s", ExampleId);
        Assert.Throws<SurfaceFault>(() => surface.Normalize(caption, 0, false));
        native.DeclareAgentFunction(BasicId, "missing", _ => true);
        native.Capture("s", ExampleId).Normalize(caption, 0, false);

        input.Schema["components"]!["Caption"]!["properties"]!["text"]!["$ref"] = "common_types.json#/$defs/FunctionCall";
        surface = Registry([input]).Capture("s", ExampleId);
        call["@call"] = "@index";
        Assert.Throws<SurfaceFault>(() => surface.Normalize(caption, 0, false));
        call.Remove("catalogId");
        surface.Normalize(caption, 0, false);
        call["@call"] = "read";
        Assert.Throws<SurfaceFault>(() => surface.Normalize(caption, 0, false));
        call["catalogId"] = ExampleId;
        surface.Normalize(caption, 0, false);
    }

    [Fact]
    public void HostPredicateAndFactoryGuardingBehave()
    {
        var components = new Dictionary<string, VersionOneComponent>(StringComparer.Ordinal)
        {
            ["Frame"] = new((_, _) => null!, null, null),
            ["Caption"] = new((_, _) => null!, null, null),
        };
        var entry = Assert.Single(HostCatalogRegistration.Build(
            [new VersionOneCatalog(Parse(ExampleDocument()), components)]));
        var factory = entry.Components["Caption"];
        var definition = Parse("""{"component":"Caption","id":"c","text":"x"}""");
        Assert.True(factory.Validate(definition));
        var rejecting = new Dictionary<string, VersionOneComponent>(StringComparer.Ordinal)
        {
            ["Frame"] = new((_, _) => null!, null, null),
            ["Caption"] = new((_, _) => null!, null, _ => false),
        };
        var second = Assert.Single(HostCatalogRegistration.Build(
            [new VersionOneCatalog(Parse(ExampleDocument()), rejecting)]));
        Assert.False(second.Components["Caption"].Validate(definition));
        // A throwing predicate is contained as a bounded rejection, not arbitrary host text.
        var throwing = new Dictionary<string, VersionOneComponent>(StringComparer.Ordinal)
        {
            ["Frame"] = new((_, _) => null!, null, null),
            ["Caption"] = new((_, _) => null!, null, _ => throw new InvalidOperationException("secret host detail")),
        };
        var third = Assert.Single(HostCatalogRegistration.Build(
            [new VersionOneCatalog(Parse(ExampleDocument()), throwing)]));
        var fault = Assert.Throws<SurfaceFault>(() => third.Components["Caption"].Validate(definition));
        Assert.Equal("Host component factory failed.", fault.Message);
    }

    [Fact]
    public void SelectorsCannotHideComponentOrFunctionDeclarations()
    {
        var document = Parse(ExampleDocument());
        var defs = Parse("""
            {"anyComponent":{"oneOf":[{"$ref":"#/components/Frame"}],"discriminator":{"propertyName":"component"}},
             "anyFunction":{"not":{}}}
            """);
        document["$defs"] = defs;
        Assert.Contains("anyComponent", Assert.Throws<ArgumentException>(() => HostCatalogDocument.Read(document)).Message);
        defs["anyComponent"]!["oneOf"]!.AsArray().Add(Parse("""{"$ref":"#/components/Caption"}"""));
        Assert.Equal(2, HostCatalogDocument.Read(document).Components.Count);
        document["functions"] = Parse("""
            {"ping":{"type":"object","properties":{"@call":{"const":"ping"}},"required":["@call"],"returnType":"string"}}
            """);
        Assert.Contains("anyFunction", Assert.Throws<ArgumentException>(() => HostCatalogDocument.Read(document)).Message);
    }

    [Fact]
    public void ChecksRequireTheTraitAndValidRulesWithoutStealingCustomChecks()
    {
        var document = Parse(ExampleDocument());
        var caption = document["components"]!["Caption"]!;
        caption["properties"]!["checks"] = Parse("""{"type":"string"}""");
        SurfaceCatalogs Capture() => new("s", ExampleId, new Dictionary<string, CatalogSchema?>
            { [ExampleId] = HostCatalogDocument.Read(document) });
        var input = Parse("""
            {"id":"root","component":"Caption","text":"ok","checks":"custom","@checks":[{"condition":{"@path":"/valid"}}]}
            """);
        Assert.Throws<SurfaceFault>(() => Capture().Normalize(input, 0, false));
        caption["allOf"] = JsonNode.Parse("""[{"$ref":"common_types.json#/$defs/Checkable"}]""");
        caption["unevaluatedProperties"] = false;
        var catalogs = Capture();
        Assert.Equal("custom", (string?)catalogs.Normalize(input, 0, false)["checks"]);
        input["@checks"]![0] = Parse("""{"message":"missing condition"}""");
        Assert.Throws<SurfaceFault>(() => catalogs.Normalize(input, 0, false));
    }

    [Fact]
    public void MountPlanKeepsEverySuccessButNeverAProbeOrFailedBinding()
    {
        var schema = CatalogSchema.Read(new(), "app", hostOwned: true);
        var rule = Parse("""
            {"if":{"properties":{"probe":{"$ref":"common_types.json#/$defs/Child"}, "watch":{"$ref":"common_types.json#/$defs/DynamicString"}}},
             "then":{"properties":{"label":{"$ref":"common_types.json#/$defs/DynamicString"}}},
             "anyOf":[
              {"properties":{"right":{"$ref":"common_types.json#/$defs/Child"}}},
              {"properties":{"ignored":{"$ref":"common_types.json#/$defs/DynamicString"},"kind":{"const":"other"}}},
              {"properties":{"left":{"$ref":"common_types.json#/$defs/Child"}}}]}
            """);
        var data = Parse("""{"left":"a","right":"b","probe":"p","watch":{"@path":"/probe"},"ignored":{"@path":"/ignored"},"label":"ok","kind":"text"}""");
        Assert.True(schema.MatchComponent(rule, data, new("app"), data));
        var plan = schema.ForMount(data);
        Assert.Equal(["/right", "/left"], plan.Children);
        Assert.Equal([("label", false)], plan.Properties);
    }

    [Theory]
    [InlineData("oneOf")]
    [InlineData("anyOf")]
    public void OnlyMatchingVariantsContributeChildSlots(string union)
    {
        foreach (bool childFirst in new[] { true, false })
        foreach (bool kindFirst in new[] { true, false })
        foreach (bool schemaKindFirst in new[] { true, false })
            CheckVariant(union, childFirst, kindFirst, schemaKindFirst);
    }

    private static void CheckVariant(string union, bool childFirst, bool kindFirst, bool schemaKindFirst)
    {
        var document = Parse(ExampleDocument());
        var caption = document["components"]!["Caption"]!;
        var variants = JsonNode.Parse("""
            [{"type":"object","properties":{"value":{"$ref":"common_types.json#/$defs/Child"},"kind":{"const":"child"}}},
             {"type":"object","properties":{"value":{"type":"string"},"kind":{"const":"literal"}}}]
            """)!.AsArray();
        if (schemaKindFirst)
            foreach (var variant in variants)
            {
                var fields = variant!["properties"]!.AsObject();
                fields.Remove("kind", out var discriminator);
                fields.Insert(0, "kind", discriminator);
            }
        if (!childFirst)
        {
            var child = variants[0];
            variants.RemoveAt(0);
            variants.Add(child);
        }
        caption["properties"]!["text"] = new JsonObject { ["unevaluatedProperties"] = false, [union] = variants };
        var catalog = Registry(
            [new VersionOneCatalog(document, new Dictionary<string, VersionOneComponent>
            {
                ["Frame"] = new((_, _) => null!),
                ["Caption"] = new((_, _) => null!, d => (string?)d["text"]!["kind"] == "child" ? ["/text/value"] : []),
            })]);
        var surface = catalog.Capture("s", ExampleId);
        var input = Parse("""{"id":"root","component":"Caption"}""");
        input["text"] = kindFirst
            ? Parse("""{"kind":"literal","value":"root"}""")
            : Parse("""{"value":"root","kind":"literal"}""");
        var literal = surface.Normalize(input, 0, false);
        var factory = catalog.Resolve(literal, ExampleId)!;
        Assert.Empty(factory.References(literal));
        Assert.Throws<SurfaceFault>(() => ChildPlanResolver.Resolve(literal, Fields(HostCatalogDocument.Read(document), input),
            _ => ["/text/value"]));
        input["text"]!["extra"] = true;
        Assert.Throws<SurfaceFault>(() => surface.Normalize(input, 0, false));
        input["text"]!.AsObject().Remove("extra");
        input["text"]!["kind"] = "child";
        Assert.Equal(["root"], factory.References(surface.Normalize(input, 0, false)));
    }

    private static IReadOnlySet<string> Fields(CatalogSchema schema, JsonObject input)
    {
        var surface = new SurfaceCatalogs("s", schema.Id, new Dictionary<string, CatalogSchema?> { [schema.Id] = schema });
        return schema.ChildFields(surface.Normalize(input, 0, false));
    }

    [Fact]
    public void PlanPointersResolveInOrderAndRejectBadShapes()
    {
        var schema = HostCatalogDocument.Read(Parse(ExampleDocument()));
        var caption = Fields(schema, Parse("""{"id":"c","component":"Caption","text":"title"}"""));
        var definition = Parse("""
            {"component":"Frame","id":"root","heading":"title","body":["one","two"],"count":5}
            """);
        var structural = Fields(schema, definition);
        var slots = ChildPlanResolver.Resolve(definition, structural, _ => ["/heading", "/body"]);
        Assert.Equal(
            [new ChildPlanEntry("/heading", "title"), new ChildPlanEntry("/body", "one"), new ChildPlanEntry("/body", "two")],
            slots);
        Assert.Throws<SurfaceFault>(() => ChildPlanResolver.Resolve(definition, structural, null));
        Assert.Throws<SurfaceFault>(() => ChildPlanResolver.Resolve(definition, structural, _ => ["/heading"]));
        foreach (var (target, pointers, fragment) in new[]
        {
            (structural, new[] { "/absent" }, "does not target a declared child field"),
            (structural, new[] { "heading" }, "Invalid child slot pointer"),
            (structural, new[] { "/count" }, "does not target a declared child field"),
            (structural, new[] { "/heading", "/heading" }, "Duplicate child slot pointer"),
            (caption, new[] { "/text" }, "does not target a declared child field"),
        })
        {
            var error = Assert.Throws<SurfaceFault>(() => ChildPlanResolver.Resolve(definition, target, _ => pointers));
            Assert.Contains(fragment, error.Message);
        }
        // A declared child field holding a non-ID value is a mistyped slot.
        var wrongShape = Parse("""{"component":"Frame","id":"root","heading":"title","body":5}""");
        Assert.Contains("does not identify",
            Assert.Throws<SurfaceFault>(() => ChildPlanResolver.Resolve(wrongShape, structural, _ => ["/body"])).Message);
    }

    [Fact]
    public void TemplateSlotsResolveAtTheirPointerAndPreserveOrder()
    {
        var schema = HostCatalogDocument.Read(Parse(ExampleDocument()));
        var definition = Parse("""
            {"component":"Frame","id":"root","heading":"title","body":{"componentId":"item","path":"/rows"}}
            """);
        var structural = Fields(schema, definition);
        Assert.Equal([new ChildPlanEntry("/heading", "title"), new ChildPlanEntry("/body", "item", "/rows")],
            ChildPlanResolver.Resolve(definition, structural, _ => ["/heading", "/body"]));
        // Repeated IDs at distinct positions are preserved; list order is not reordered.
        var repeated = Parse("""{"body":["one","two","one"]}""");
        IReadOnlySet<string> body = new HashSet<string> { "/body" };
        Assert.Equal([new ChildPlanEntry("/body", "one"), new ChildPlanEntry("/body", "two"), new ChildPlanEntry("/body", "one")],
            ChildPlanResolver.Resolve(repeated, body, _ => ["/body"]));
        var invalid = Parse("""{"body":{"componentId":"item","path":"/rows/~"}}""");
        Assert.Contains("Invalid template model path",
            Assert.Throws<SurfaceFault>(() => ChildPlanResolver.Resolve(invalid, body, _ => ["/body"])).Message);
    }

    [Fact]
    public void NestedSlotsResolveThroughArrayItems()
    {
        var document = Parse("""
            {"catalogId":"x","protocolVersion":"1.0","components":{"Panel":{
              "type":"object",
              "properties":{"component":{"const":"Panel"},
                "tabs":{"type":"array","items":{"type":"object",
                  "properties":{"content":{"$ref":"common_types.json#/$defs/ChildList"}}}}},
              "required":["component"]}}}
            """);
        var schema = HostCatalogDocument.Read(document);
        var definition = Parse("""{"id":"root","component":"Panel","tabs":[{"content":["a"]},{"content":["b"]}]}""");
        var structural = Fields(schema, definition);
        Assert.Throws<SurfaceFault>(() =>
            ChildPlanResolver.Resolve(definition, structural, _ => ["/tabs/1/content"]));
        Assert.Equal([new ChildPlanEntry("/tabs/0/content", "a"), new ChildPlanEntry("/tabs/1/content", "b")],
            ChildPlanResolver.Resolve(definition, structural, _ => ["/tabs/0/content", "/tabs/1/content"]));
        // A pointer into a non-child field is invented, never scanned for IDs.
        Assert.Contains("does not target",
            Assert.Throws<SurfaceFault>(() => ChildPlanResolver.Resolve(definition, structural, _ => ["/tabs/0"])).Message);
    }

    [Fact]
    public void TemplateSlotEdgesExistEvenWithZeroRows()
    {
        var catalog = Registry(
            [new VersionOneCatalog(Parse(ExampleDocument()),
                new Dictionary<string, VersionOneComponent>(StringComparer.Ordinal)
                {
                    ["Frame"] = new((_, _) => null!, _ => ["/heading", "/body"], null),
                    ["Caption"] = new((_, _) => null!, null, null),
                })]);
        var definition = Parse("""
            {"component":"Frame","id":"root","heading":"title","body":{"componentId":"item","path":"/rows"}}
            """);
        definition = catalog.Capture("s", ExampleId).Normalize(definition, 0, false);
        var factory = catalog.Resolve(definition, ExampleId);
        Assert.NotNull(factory);
        // The graph sees the template edge even before any row exists.
        Assert.Equal(["title", "item"], factory!.References(definition));
        Assert.Null(factory.Template);
    }

    [Fact]
    public void CompositionConstraintsReachTheHostFactory()
    {
        var document = Parse("""
            {"catalogId":"example","protocolVersion":"1.0","components":{
              "Frame":{
                "type":"object",
                "allowedParents":["Surface"],"allowedChildren":["Caption"],
                "properties":{"component":{"const":"Frame"},
                  "heading":{"$ref":"common_types.json#/$defs/Child"},
                  "body":{"$ref":"common_types.json#/$defs/ChildList"}},
                "required":["component","heading","body"]},
              "Caption":{
                "type":"object",
                "properties":{"component":{"const":"Caption"},
                  "text":{"$ref":"common_types.json#/$defs/DynamicString"}},
                "required":["component","text"]}}}
            """);
        var catalog = Registry(
            [new VersionOneCatalog(document,
                new Dictionary<string, VersionOneComponent>(StringComparer.Ordinal)
                {
                    ["Frame"] = new((_, _) => null!, null, null),
                    ["Caption"] = new((_, _) => null!, null, null),
                })]);
        // The initial graph check enforces these sets over every plan edge, template rows included.
        var frame = catalog.Resolve(Parse("""{"component":"Frame"}"""), "example")!;
        var caption = catalog.Resolve(Parse("""{"component":"Caption"}"""), "example")!;
        Assert.Equal(["Surface"], frame.AllowedParents!.Order());
        Assert.Equal(["Caption"], frame.AllowedChildren!.Order());
        Assert.Null(caption.AllowedParents);
        Assert.Null(caption.AllowedChildren);
    }
}