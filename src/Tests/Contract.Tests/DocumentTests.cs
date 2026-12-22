using System.Reflection;
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
using Xunit;

public sealed class DocumentTests
{
    [Fact]
    public void TabsRoundTrip() => RoundTrip(BasicCatalog.V1.Derive("tabs-only", [Catalog.Keep("Tabs")], []).ToJson());

#if A2UI_CORPUS
    [Theory]
    [InlineData("basic")]
    [InlineData("foundation")]
    [InlineData("mcp")]
    [InlineData("vegachart")]
    public void Published(string name)
    {
        var root = typeof(DocumentTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "A2UICorpus").Value!;
        RoundTrip(JsonNode.Parse(File.ReadAllBytes(Path.Combine(root, "catalogs", name, "v1", "catalog.json")))!.AsObject());
    }
#endif

    [Fact]
    public void Standard()
    {
        var catalog = RoundTrip(JsonNode.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,
            "CopilotKit", "standard-catalog.json")))!.AsObject());
        Assert.False(catalog.Components["Chart"].IsImplemented);
        Assert.False(catalog.Components.ContainsKey("Unknown"));
        Assert.False(catalog.Functions["calc"].IsImplemented);
        Assert.Equal("common_types.json#/$defs/Action",
            (string?)catalog.Components["Column"].Schema["properties"]!["onVisible"]!["$ref"]);
        Assert.Contains(catalog.ToJson()["$defs"]!["anyComponent"]!["oneOf"]!.AsArray(),
            item => (string?)item!["$ref"] == "#/components/Chart");
        Assert.Equal("common_types.json#/$defs/ChildList",
            (string?)catalog.Components["Column"].Schema["properties"]!["children"]!["$ref"]);
    }

    private static Catalog RoundTrip(JsonObject doc)
    {
        var catalog = Catalog.FromJson(doc);
        var result = catalog.ToJson();
        Assert.True(JsonNode.DeepEquals(doc, result));
        result.Clear();
        Assert.True(JsonNode.DeepEquals(doc, catalog.ToJson()));
        return catalog;
    }

    [Fact]
    public void EmptyArrayAndCyclicDefinitions()
    {
        var catalog = Example("""{"minItems":0}""");
        var schema = catalog.Validate();
        Assert.True(schema.Matches(schema.Components["Test"]!, JsonNode.Parse("""{"component":"Test","value":[]}"""), new("test")));
        var doc = catalog.ToJson();
        doc["components"]!["Test"]!["additionalProperties"] = JsonNode.Parse("""{"type":"number"}""");
        var imported = Catalog.FromJson(doc).Validate();
        Assert.True(imported.Matches(imported.Components["Test"]!, JsonNode.Parse("""{"component":"Test","value":[],"count":1}"""), new("test")));
        Assert.False(imported.Matches(imported.Components["Test"]!, JsonNode.Parse("""{"component":"Test","value":[],"count":true}"""), new("test")));
        doc["$defs"]!["cycle"] = JsonNode.Parse("""{"additionalProperties":{"$ref":"#/$defs/cycle"}}""");
        Assert.Throws<ArgumentException>(() => Catalog.FromJson(doc));
    }

    [Theory]
    [InlineData("DateTimeInput", "min", "\"2024-01-01\"", true)]
    [InlineData("DateTimeInput", "max", "\"2024-02-30\"", false)]
    [InlineData("DateTimeInput", "min", """{"@path":"/date"}""", true)]
    [InlineData("Tabs", "tabs", "[]", false)]
    [InlineData("and", "values", "[true]", false)]
    [InlineData("or", "values", "[true,false]", true)]
    public void PublishedConstraintsAgree(string name, string field, string json, bool expected)
    {
        var schema = Catalog.FromJson(BasicCatalog.V1.ToJson()).Validate();
        var declaration = schema.Components[name] ?? schema.Functions[name]!["properties"]!["args"]!;
        var property = CatalogSchema.Fields(declaration).Single(p => p.Key == field).Value!;
        var value = JsonNode.Parse(json);
        var basic = new BasicSchema(schema.Id);
        Assert.Equal(expected, basic.ValidateProperty(property, value));
        Assert.Equal(expected, schema.Matches(property, value, basic));
    }

    private static Catalog Example(string field) => new("test", [new ComponentImplementation("Test",
        ComponentSchema.Object([new Property("value", JsonNode.Parse(field)!.AsObject())]), _ => throw new Exception())]);

    [Theory]
    [InlineData("""{"minItems":2}""", "[1,2]", "[1]")]
    [InlineData("""{"maxItems":1}""", "[1]", "[1,2]")]
    [InlineData("""{"maximum":2}""", "2", "3")]
    [InlineData("""{"type":["number","string"]}""", "1", "true")]
    [InlineData("""{"additionalProperties":{"type":"boolean"}}""", """{"a":true}""", """{"a":true,"b":1}""")]
    [InlineData("""{"format":"date"}""", "\"2024-02-29\"", "\"2023-02-29\"")]
    [InlineData("""{"format":"time"}""", "\"12:34\"", "\"25:30\"")]
    [InlineData("""{"format":"date-time"}""", "\"2024-01-01T12:00:00Z\"", "\"12:00\"")]
    [InlineData("""{"format":"uri"}""", "\"https://example.org\"", "\"relative/path\"")]
    [InlineData("""{"if":{"type":"string"},"then":{"oneOf":[{"format":"date"},{"format":"time"}]}}""",
        """{"@path":"/day"}""", "\"wrong\"")]
    public void Enforced(string field, string good, string bad)
    {
        var authored = Example(field);
        foreach (var catalog in new[] { authored, Catalog.FromJson(authored.ToJson()) })
        {
            var schema = catalog.Validate();
            bool Accept(string json) => schema.Matches(schema.Components["Test"]!, new JsonObject
                { ["component"] = "Test", ["value"] = JsonNode.Parse(json) }, new BasicSchema("test"));
            Assert.True(Accept(good));
            Assert.False(Accept(bad));
        }
    }

    [Fact]
    public void MinimumLengthIsNotSilentlyIgnored()
    {
        Enforced("""{"type":"string","minLength":2}""", "\"😀a\"", "\"😀\"");
        Enforced("""{"maxLength":1}""", "\"😀\"", "\"😀a\"");
        Enforced("""{"exclusiveMinimum":2}""", "2.01", "2");
        Enforced("""{"exclusiveMaximum":2}""", "1.99", "2");
        Enforced("""{"multipleOf":0.1}""", "0.3", "0.30000000000000000000000000000001");
        Enforced("""{"minProperties":1}""", """{"a":null}""", "{}");
        Enforced("""{"maxProperties":0}""", "{}", """{"a":1}""");
        foreach (var invalid in new[] { """{"multipleOf":0}""", """{"maxLength":1.5}""",
            """{"exclusiveMaximum":"2"}""", """{"minProperties":-1}""" })
            Assert.Throws<ArgumentException>(() => Example(invalid));
    }

    [Fact]
    public void StandaloneIfDoesNotOverrideSiblingAssertions()
    {
        const string field = """{"if":{"type":"string"},"const":"allowed"}""";
        var schema = CatalogSchema.Read(new JsonObject(), "test");
        var rule = JsonNode.Parse(field)!;
        var common = new BasicSchema(schema.Id);
        Assert.True(schema.Matches(rule, "allowed", common));
        Assert.False(schema.Matches(rule, "other", common));
    }

    [Theory]
    [InlineData("""{"if":{"type":"string"}}""")]
    [InlineData("""{"minItems":-1}""")]
    [InlineData("""{"minItems":1.5}""")]
    [InlineData("""{"maxItems":"1"}""")]
    [InlineData("""{"type":["number","number"]}""")]
    [InlineData("""{"type":[]}""")]
    [InlineData("""{"additionalProperties":42}""")]
    public void Malformed(string field) => Assert.Throws<ArgumentException>(() => Example(field));
}
