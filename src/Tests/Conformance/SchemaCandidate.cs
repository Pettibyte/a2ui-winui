// Opt-in migration probes. See docs/a2ui/v1.0/winui-api-gaps.md for the pinned suite and command.
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using A2UI.WinUI.Protocol;
using Json.Schema;
using Xunit;
using Xunit.Abstractions;

public sealed class SchemaCandidate(ITestOutputHelper output)
{
    private static readonly EvaluationOptions Tree = new() { OutputFormat = OutputFormat.Hierarchical };
    private static JsonSchema Prepare(string schema) => JsonSchema.FromText(schema, new BuildOptions
    {
        SchemaRegistry = new SchemaRegistry { Fetch = (_, _) => throw new InvalidOperationException("External reference") },
    }, new Uri("https://example.invalid/test.json"));

    [Theory]
    [InlineData("minLength")]
    [InlineData("maxLength")]
    [InlineData("minProperties")]
    [InlineData("maxProperties")]
    [InlineData("multipleOf")]
    [InlineData("exclusiveMinimum")]
    [InlineData("exclusiveMaximum")]
    public void Suite(string keyword)
    {
        var root = typeof(SchemaCandidate).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "SchemaSuite").Value!;
        using var groups = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "tests", "draft2020-12", keyword + ".json")));
        int count = 0;
        foreach (var group in groups.RootElement.EnumerateArray())
        {
            var rule = group.GetProperty("schema").GetRawText();
            var prepared = Prepare(rule);
            var catalog = CatalogSchema.Read(new(), "test");
            var field = JsonNode.Parse(rule)!;
            foreach (var test in group.GetProperty("tests").EnumerateArray())
            {
                var result = prepared.Evaluate(test.GetProperty("data"), Tree);
                Assert.True(result.IsValid == test.GetProperty("valid").GetBoolean(), test.GetRawText());
                Assert.Equal(test.GetProperty("valid").GetBoolean(), catalog.Matches(field,
                    JsonNode.Parse(test.GetProperty("data").GetRawText()), new BasicSchema(null)));
                count++;
            }
        }
        Assert.True(count > 0);
        output.WriteLine($"{keyword}: {count} cases");
    }

    [Theory]
    [InlineData("https://example.invalid/other")]
    [InlineData("file:///not-a-schema")]
    public void NoExternalResolution(string uri)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Prepare(new JsonObject { ["$ref"] = uri }.ToJsonString()).Evaluate(JsonSerializer.SerializeToElement(0), Tree));
        Assert.Equal("External reference", error.Message);
    }

    [Fact]
    public void LocalReferenceLocations()
    {
        var direct = Prepare("""{"items":{"type":"integer"}}""").Evaluate(JsonSerializer.SerializeToElement(new[] { 4 }), Tree);
        var directItem = Assert.Single(direct.Details!);
        Assert.True(direct.IsValid);
        output.WriteLine($"Direct: {directItem.EvaluationPath} {directItem.SchemaLocation}");
        var schema = Prepare("""{"$defs":{"nested":{"items":{"type":"integer"}}},"$ref":"#/$defs/nested"}""");
        var result = schema.Evaluate(JsonSerializer.SerializeToElement(new[] { 4 }), Tree);
        Assert.True(result.IsValid);
        var item = Assert.Single(Assert.Single(result.Details!).Details!);
        Assert.Equal("/0", item.InstanceLocation.ToString());
        output.WriteLine($"{item.EvaluationPath} {item.SchemaLocation}");
        // These paths are diagnostic only. Detect a different regression or an upstream fix.
        Assert.Contains(item.SchemaLocation.Fragment, new[] { "#/$defs/nested/items", "#/$defs/nested/items/nested" });
        Assert.Contains(item.EvaluationPath.ToString(), new[] { "/$ref/items", "/$ref/items/items" });
        Assert.False(schema.Evaluate(JsonSerializer.SerializeToElement(new[] { 4.5 }), Tree).IsValid);
    }

    [Theory]
    [InlineData("anyOf", true)]
    [InlineData("oneOf", false)]
    public void Alternatives(string keyword, bool overlap)
    {
        var rule = new JsonObject { [keyword] = JsonNode.Parse("""
            [{"type":"integer"},{"enum":[4,"four"]}]
            """) };
        var prepared = Prepare(rule.ToJsonString());
        var catalog = CatalogSchema.Read(rule, "test");
        foreach (var (input, expected) in new[] { ("4", overlap), ("5", true), ("\"four\"", true), ("4.5", false) })
        {
            using var data = JsonDocument.Parse(input);
            Assert.Equal(expected, prepared.Evaluate(data.RootElement, Tree).IsValid);
            Assert.Equal(expected, catalog.Matches(rule, JsonNode.Parse(input), new BasicSchema(null)));
        }
        // Exactly one branch applies. Losing the integer branch reverses acceptance.
        using var exponent = JsonDocument.Parse("50e-1");
        Assert.True(catalog.Matches(rule, JsonNode.Parse("50e-1"), new BasicSchema(null)));
        output.WriteLine($"50e-1 {keyword}: bare library {prepared.Evaluate(exponent.RootElement, Tree).IsValid}");
    }

    [Fact]
    public void BranchingReferencesCannotPublishAPartialPlan()
    {
        // A small shared graph requires exponential work to collect all successful annotations.
        var defs = new JsonObject { ["d0"] = new JsonObject { ["type"] = "object" } };
        JsonObject Ref(int depth) => new() { ["$ref"] = $"#/$defs/d{depth}" };
        for (int i = 1; i <= 12; i++)
            defs[$"d{i}"] = new JsonObject { ["anyOf"] = new JsonArray(Ref(i - 1), Ref(i - 1)) };
        var rule = new JsonObject { ["$defs"] = defs, ["allOf"] = new JsonArray(Ref(12)) };
        var catalog = CatalogSchema.Read(rule, "test", hostOwned: true);
        var input = new JsonObject();
        var common = new BasicSchema(null);
        var bare = Prepare(rule.ToJsonString()).Evaluate(JsonSerializer.SerializeToElement(input), Tree);
        output.WriteLine($"Branching graph: bare library {bare.IsValid}");
        Assert.Throws<FormatException>(() => catalog.MatchComponent(rule, input, common, input));
        // Reuse the same normalized key: a partial plan would prevent registration.
        Assert.True(catalog.MatchComponent(Ref(1), input, common, input));
    }

    [Fact]
    public void IntegerExponent()
    {
        var schema = Prepare("""{"type":"integer"}""");
        using var data = JsonDocument.Parse("40e-1");
        output.WriteLine($"40e-1 integer: {schema.Evaluate(data.RootElement, Tree).IsValid}");
        Assert.True(schema.Evaluate(JsonSerializer.SerializeToElement(4), Tree).IsValid);
        Assert.False(schema.Evaluate(JsonSerializer.SerializeToElement(4.5), Tree).IsValid);
    }

    [Theory]
    [InlineData(64)]
    [InlineData(65)]
    public void DepthGate(int depth)
    {
        var defs = new JsonObject();
        for (int i = 1; i <= depth; i++)
            defs[$"d{i}"] = i == depth ? new JsonObject() : new JsonObject { ["$ref"] = $"#/$defs/d{i + 1}" };
        var root = new JsonObject { ["$defs"] = defs, ["$ref"] = "#/$defs/d1" };
        var catalog = CatalogSchema.Read(root, "test");
        bool accepted;
        try { accepted = catalog.Matches(root, null, new BasicSchema(null)); }
        catch (FormatException) { accepted = false; }
        Assert.Equal(depth <= 64, accepted);
        output.WriteLine($"Local admission: {accepted}; bare library: {Prepare(root.ToJsonString()).Evaluate(JsonSerializer.SerializeToElement<object?>(null), Tree).IsValid}");
        Assert.True(catalog.Matches(new JsonObject { ["type"] = "integer" }, 1, new BasicSchema(null)));
    }

    [Theory]
    [InlineData(8191)]
    [InlineData(8192)]
    public void WorkGate(int count)
    {
        const string rule = """{"items":{"type":"integer"}}""";
        var data = JsonSerializer.SerializeToElement(new int[count]);
        var catalog = CatalogSchema.Read(new(), "test");
        bool accepted;
        try { accepted = catalog.Matches(JsonNode.Parse(rule)!, JsonNode.Parse(data.GetRawText()), new BasicSchema(null)); }
        catch (FormatException) { accepted = false; }
        Assert.Equal(count <= 8191, accepted);
        output.WriteLine($"Local admission: {accepted}; bare library: {Prepare(rule).Evaluate(data, Tree).IsValid}");
        Assert.True(catalog.Matches(JsonNode.Parse(rule)!, new JsonArray(1), new BasicSchema(null)));
    }
}
