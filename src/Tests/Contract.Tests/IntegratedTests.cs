// Run with -p:A2UICorpus=<import> --filter FullyQualifiedName~IntegratedTests.
using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Expressions;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using Xunit;

public sealed class IntegratedTests(Xunit.Abstractions.ITestOutputHelper output)
{
#if A2UI_CORPUS
    private static readonly string Root = typeof(IntegratedTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key == "A2UICorpus").Value!;
    private static readonly Dictionary<int, (string Digest, JsonObject Test)> Inputs = IntegrationEvidence.Cases(Root, "contract")
        .ToDictionary(row => row.Ordinal, row => (row.Digest, row.Test));

#endif
    private static NativeCatalog Catalog() => NativeCatalog.Create(
        new() { Locale = CultureInfo.GetCultureInfo("en-US"), TimeZone = TimeZoneInfo.Utc }, [BasicCatalog.V1], null);

    public static IEnumerable<object[]> Source()
    {
        var hash = IntegrationEvidence.Source();
        yield return [hash[..32], hash[32..]];
    }

    [Theory, MemberData(nameof(Source))]
    public void Production(string first, string last)
    {
        output.WriteLine(new Receipt.ContractSource(first + last).Json());
        Assert.Equal(first + last, IntegrationEvidence.Source());
#if A2UI_CORPUS
        var basic = JsonNode.Parse(File.ReadAllBytes(Path.Combine(Root, "catalogs/basic/v1/catalog.json")))!;
        ProductionTests.Verify(Catalog(), basic);
#else
        ProductionTests.Verify(Catalog());
#endif
    }

#if A2UI_CORPUS
    [Fact]
    public void PinnedSchemaCorpus() => SchemaCorpusTests.Verify(Root, Catalog());

    public static IEnumerable<object[]> Cases() => Inputs.Select(pair => new object[] { pair.Key, pair.Value.Digest });

    [Theory, MemberData(nameof(Cases))]
    public void Whole(int ordinal, string digest)
    {
        output.WriteLine(new Receipt.ContractWhole(ordinal, digest).Json());
        var (fingerprint, test) = Inputs[ordinal];
        Assert.Equal(fingerprint, digest);
        var surface = test["surface"] ?? test["steps"]?[0]!["payload"]![0]!["createSurface"];
        var catalog = surface == null ? PureFunctions.Basic : (string?)surface["catalogId"];
        using var data = new SurfaceData((test["dataModel"] ?? surface?["dataModel"])?.AsObject() ?? new());
        var functions = Catalog().Functions;
        JsonNode? Resolve(JsonNode expression, BindingScope scope)
        {
            // The validation fixtures use the short Basic catalog alias.
            var call = expression.DeepClone();
            if ((string?)call["catalogId"] == "basic") call["catalogId"] = PureFunctions.Basic;
            return new Evaluation(data, scope, catalog == "basic" ? PureFunctions.Basic : catalog, functions).Resolve(call);
        }

        if (test["function"] is { } function)
        {
            var call = new JsonObject { ["@call"] = function.DeepClone(), ["args"] = test["args"]!.DeepClone() };
            if (test["catalogId"] is { } id) call["catalogId"] = id.DeepClone();
            if (test["expectError"] is { } error)
            {
                Assert.Equal("ExpressionError", (string?)error["category"]);
                Assert.Throws<FormatException>(() => Resolve(call, new("/")));
                return;
            }
            var result = Resolve(call, new("/"));
            // Unversioned predicate fixtures assert the Boolean projection, not a 1.0 object.
            if (test["protocolVersion"] == null && (string?)function is "email" or "length" or "required" or "numeric")
                result = ValidationResult.Boolean(result);
            Assert.True(JsonNode.DeepEquals(test["expect"], result), $"{test["name"]}: expected {test["expect"]}, got {result}");
            return;
        }

        var expected = test["expect"]!["surfaces"]![(string)surface!["surfaceId"]!]!["components"]!.AsObject();
        var components = surface["components"]!.AsArray();
        var actual = new Dictionary<string, string>();
        if (components[0]!["children"] is JsonObject template)
        {
            var row = components.Single(c => (string?)c!["id"] == (string?)template["componentId"])!;
            var path = (string)template["path"]!;
            var items = surface["dataModel"]![path.TrimStart('/')]!.AsArray();
            for (int i = 0; i < items.Count; i++)
                actual.Add($"{row["id"]}_{i}", Evaluation.Display(Resolve(row["text"]!, new BindingScope("/").Item(path, i))));
        }
        else foreach (var component in components.Where(c => (string?)c!["component"] == "Text"))
            actual.Add((string)component!["id"]!, Evaluation.Display(Resolve(component["text"]!, new("/"))));
        Assert.NotEmpty(expected);
        Assert.Equal(expected.Count, actual.Count);
        foreach (var (id, value) in expected) Assert.Equal((string?)value!["text"], actual[id]);
    }
#endif
}
