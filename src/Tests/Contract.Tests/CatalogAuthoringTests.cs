// Public catalog construction and effective native lookup, without a dispatcher.
using System.Text.Json.Nodes;
using A2UI.WinUI.Expressions;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;
using static A2UI.WinUI.Hosting.Catalog;
using Xunit;

public sealed class CatalogAuthoringTests
{
    private static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();
    private static ComponentImplementation Caption() =>
        new("Caption", ComponentSchema.Object([Property.DynamicString("text")]), _ => throw new Exception("No construction during setup."));

    [Fact]
    public void ReuseImportAndDerivePreserveTheDocumentWithoutSharingMutableState()
    {
        var caption = Caption();
        var first = new Catalog("one", [caption], instructions: "For one");
        var second = new Catalog("two", [caption]);
        caption.Schema.Clear();
        var document = first.ToJson();
        document["$defs"]!["Label"] = Parse("""{"$ref":"common_types.json#/$defs/DynamicString"}""");
        document["components"]!["Caption"]!["properties"]!["text"]!["$ref"] = "#/$defs/Label";
        var imported = Catalog.FromJson(document);
        Assert.Throws<ArgumentException>(() => NativeCatalog.Create(new(), [imported], null));
        var complete = imported.WithComponent("Caption", caption.Builder);
        Assert.True(JsonNode.DeepEquals(document, complete.ToJson()));
        document.Clear();
        var derived = complete.Derive("three");
        Assert.Null(derived.ToJson()["instructions"]);
        Assert.Equal("For one", (string?)complete.ToJson()["instructions"]);
        var native = NativeCatalog.Create(new(), [first, second, derived], null);
        foreach (var id in new[] { "one", "two", "three" })
        {
            var surface = native.Capture("test", id);
            var valid = surface.Normalize(Parse("""{"id":"root","component":"Caption","text":"ok"}"""), 0, false);
            Assert.NotNull(native.Resolve(valid, id));
            Assert.Throws<SurfaceFault>(() => surface.Normalize(Parse("""{"id":"root","component":"Caption","text":5}"""), 0, false));
        }
        Assert.Throws<ArgumentException>(() => complete.Derive("bad", [Keep("missing")]));
        Assert.Throws<ArgumentException>(() => complete.Derive("bad", [Keep("Caption"), Add(Caption())]));
        Assert.Throws<ArgumentException>(() => Catalog.FromJson(first.ToJson()).WithComponent("Extra", caption.Builder));
    }

    [Fact]
    public void DerivedEntriesAreImplementationsNotAliases()
    {
        var basic = BasicCatalog.V1;
        Assert.True(JsonNode.DeepEquals(CatalogDocuments.Builtin("1.0").Export(), basic.ToJson()));
        var combined = basic.Derive("combined", [Keep("Text"), Keep("Column"), Add(Caption())], [Keep("formatNumber")]);
        var native = NativeCatalog.Create(new(), [combined], null);
        Assert.False(native.Contains(basic.Id));
        Assert.False(native.Functions.Contains(basic.Id, "formatString"));
        Assert.False(native.Functions.Contains("combined", "regex"));
        Assert.True(native.Functions.Contains("combined", "formatNumber"));
        var surface = native.Capture("s", "combined");
        var text = surface.Normalize(Parse("""{"id":"root","component":"Text","text":{"@call":"formatNumber","args":{"value":25}}}"""), 0, false);
        Assert.NotNull(native.Resolve(text, "combined"));
        Assert.Throws<SurfaceFault>(() => surface.Normalize(Parse("""{"id":"root","component":"Row","children":[]}"""), 0, false));
        Assert.Throws<SurfaceFault>(() => surface.Normalize(Parse("""{"id":"root","component":"Text","text":{"@call":"formatCurrency"}}"""), 0, false));
        Assert.Equal(3, combined.ToJson()["$defs"]!["anyComponent"]!["oneOf"]!.AsArray().Count);
        var combinedValidation = CatalogDocuments.Validation(CatalogSchema.Read(combined.ToJson()));
        Assert.Equal("#/functions/formatNumber", combinedValidation["$defs"]!["anyFunction"]!["oneOf"]![0]!["$ref"]!.GetValue<string>());
        var empty = combined.Derive("empty", [], []);
        var emptyDocument = empty.ToJson();
        Assert.Empty(emptyDocument["components"]!.AsObject());
        Assert.NotNull(emptyDocument["$defs"]!["anyComponent"]);
        Assert.NotNull(emptyDocument["$defs"]!["anyFunction"]);
        var emptyValidation = CatalogDocuments.Validation(CatalogSchema.Read(emptyDocument));
        Assert.NotNull(emptyValidation["$defs"]!["anyComponent"]);
        Assert.False(emptyValidation["$defs"]!.AsObject().ContainsKey("anyFunction"));
        var all = basic.Derive("all");
        var copy = NativeCatalog.Create(new(), [all], null);
        Assert.True(copy.Functions.IsBuiltin("all", "openUrl"));
        Assert.True(copy.Functions.IsTemplate("all", "formatString"));
        Assert.Equal(18, basic.ToJson()["components"]!.AsObject().Count);
    }

    [Fact]
    public void AutomaticPlanFollowsSelectedSchemaAndArrayOrder()
    {
        var schema = Parse("""
            {"properties":{"tabs":{"type":"array","items":{"type":"object","properties":{
                "content":{"$ref":"common_types.json#/$defs/Child"}}}},
                "optional":{"$ref":"common_types.json#/$defs/Child"},
                "footer":{"anyOf":[{"$ref":"common_types.json#/$defs/ChildList"},{"type":"number"}]}}}
            """);
        var catalog = new Catalog("test", [new("Panel", schema, _ => null!)]);
        var native = NativeCatalog.Create(new(), [catalog], null);
        var surface = native.Capture("s", "test");
        var def = surface.Normalize(Parse("""
            {"id":"root","component":"Panel","footer":["a","a"],"tabs":[{"content":"c"},{"content":"d"}]}
            """), 0, false);
        var factory = native.Resolve(def, "test")!;
        Assert.Equal(["c", "d", "a", "a"], factory.References(def));
        var number = surface.Normalize(Parse("""{"id":"root","component":"Panel","footer":1}"""), 0, false);
        Assert.Empty(native.Resolve(number, "test")!.References(number));

        var xid = new JsonObject { ["type"] = "string", ["pattern"] = Identifier.XidPattern };
        var authored = catalog.ToJson();
        authored["$defs"] ??= new JsonObject();
        authored["$defs"]!["ComponentId"] = xid;
        var hostSchema = HostCatalogDocument.Read(authored);
        Assert.True(hostSchema.Matches(xid, "ünïcode", new BasicSchema(null)));
        Assert.False(hostSchema.Matches(xid, "bad-id", new BasicSchema(null)));
    }

    [Fact]
    public void FunctionImplementationsKeepCallerAndRouteRestrictions()
    {
        var schema = Parse("""{"returnType":"string"}""");
        var catalog = new Catalog("sample", functions: [
            new("local", schema, _ => "ok"),
            new("remote", schema, AgentRoute: args => args.Count == 0),
            new("missing", schema),
            new("agent", Parse("""{"returnType":"string","allowedCallers":"agentOnly"}"""), _ => "agent")]);
        var native = NativeCatalog.Create(new(), [catalog], null);
        Assert.Equal("ok", (string?)native.Functions.Invoke("sample", "local", new()));
        Assert.Throws<CallBoundary>(() => native.Functions.Require("sample", "agent", false));
        Assert.NotNull(native.Handler("sample", "agent"));
        Assert.Null(native.Handler("sample", "local"));
        Assert.NotNull(native.RemoteCall("sample", "remote", new()));
        Assert.Throws<SurfaceFault>(() => native.RemoteCall("sample", "remote", new() { ["unexpected"] = true }));
        Assert.Throws<SurfaceFault>(() => native.RemoteCall("sample", "missing", new()));
        var imported = Catalog.FromJson(catalog.ToJson()).WithFunction("missing", _ => "now implemented");
        var restored = NativeCatalog.Create(new(), [imported], null);
        Assert.False(restored.Functions.Contains("sample", "local"));
        Assert.True(restored.Functions.Contains("sample", "missing"));
    }
}
