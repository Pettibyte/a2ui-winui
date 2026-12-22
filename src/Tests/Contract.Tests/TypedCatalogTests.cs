// Independent wire examples for generated authoring types and protocol boundaries.
// Run: dotnet test Tests/Contract.Tests --filter FullyQualifiedName~TypedCatalogTests
using System.Text.Json.Nodes;
using A2UI.WinUI.Expressions;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
using Xunit;

public sealed class TypedCatalogTests
{
    [Fact]
    public void TypedCallAndComponentRoundTripThroughImportedSchema()
    {
        var format = new BasicShapes.FormatNumberArgs { Value = CatalogValue<double>.Path("/price"), Grouping = false };
        var call = format.ToJson();
        var props = new BasicShapes.TextProps
        {
            Text = CatalogValue<string>.Call(call),
            Variant = BasicShapes.TextPropsVariantOption.Caption,
        };
        call.Clear();
        var text = props.ToJson();
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""
            {"component":"Text","text":{"@call":"formatNumber","args":{"value":{"@path":"/price"},"grouping":false}},
             "variant":"caption"}
            """), text));
        var imported = Catalog.FromJson(BasicCatalog.V1.ToJson()).Validate();
        var common = new BasicSchema(imported.Id);
        Assert.True(imported.Matches(imported.Components["Text"]!, text, common));
        Assert.True(imported.MatchHostCall(imported.Functions["formatNumber"]!, text["text"]!.AsObject(), common));
        text.Clear();
        Assert.Equal("formatNumber", (string?)props.ToJson()["text"]!["@call"]);
        var variant = BasicShapes.TextProps.Fields.Variant;
        Assert.False(variant.Required);
        Assert.True(BasicShapes.TextProps.Fields.Text.Required);
        Assert.Equal("body", (string?)variant.From(BasicComponents.Text.Schema).Schema["default"]);
        Assert.Throws<ArgumentOutOfRangeException>(() => variant.Set(text, (BasicShapes.TextPropsVariantOption)99));
    }

    [Fact]
    public void NestedItemsAndChildrenPreserveWireOrder()
    {
        var tabs = new BasicShapes.TabsProps
        {
            Tabs = [new() { Title = "First", Child = "a" }, new() { Title = CatalogValue<string>.Path("/title"), Child = "b" }],
        };
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""
            {"component":"Tabs","tabs":[{"title":"First","child":"a"},{"title":{"@path":"/title"},"child":"b"}]}
            """), tabs.ToJson()));
        var column = new BasicShapes.ColumnProps { Children = CatalogChildren.Items("b", "a") };
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""["b","a"]"""), column.ToJson()["children"]));
        var repeat = column with { Children = CatalogChildren.Template("item", "/rows") };
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"componentId":"item","path":"/rows"}"""), repeat.ToJson()["children"]));
    }

    [Fact]
    public void PointerSegmentsAreEncodedOnceAndDynamicFieldsKeepTheirRawName()
    {
        const string name = "foo/~1";
        var pointer = JsonPointer.Components.Append(3).Append(name);
        Assert.Equal("/components/3/foo~1~01", pointer.Value);
        Assert.Equal(name, JsonPointer.Unescape("foo~1~01"));
        Assert.False(JsonPointer.IsValid("/foo~2"));
        var fields = new List<(string Name, bool Boolean)>();
        var slots = new List<string>();
        var schema = CatalogSchema.Read(new JsonObject(), "test");
        Assert.True(schema.Matches(JsonNode.Parse("""
            {"properties":{"foo/~1":{"$ref":"common_types.json#/$defs/DynamicString"},"x/y":{"$ref":"common_types.json#/$defs/Child"}}}
            """)!, new JsonObject { [name] = "hello", ["x/y"] = "item" }, new BasicSchema("test"), slots, fields));
        Assert.Equal((name, false), Assert.Single(fields));
        Assert.Equal("/x~1y", Assert.Single(slots));
    }

    [Fact]
    public void RendererOwnedWireNamesAreExplicitAndCaseSensitive()
    {
        Assert.Equal(Callers.RendererOnly, CallerPolicy.Parse(null));
        Assert.Equal(Callers.RendererOnly, CallerPolicy.Parse("rendererOnly"));
        Assert.Equal(Callers.Both, CallerPolicy.Parse("rendererOrAgent"));
        Assert.Equal(Callers.AgentOnly, CallerPolicy.Parse("agentOnly"));
        Assert.Throws<FormatException>(() => CallerPolicy.Parse("AgentOnly"));
        Assert.Throws<FormatException>(() => VersionedEnvelope.Read(JsonNode.Parse("""
            {"version":"1.0","CreateSurface":{"surfaceId":"s"}}
            """)!.AsObject()));
        var codes = Enum.GetValues<FaultCode>().Select(code => code.Wire()).ToArray();
        Assert.Equal(codes.Length, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("MissingImplementation", FaultCode.MissingImplementation.Wire());
        Assert.Equal("UNKNOWN_COMPONENT_TYPE", FaultCode.UnknownComponentType.Wire());
        Assert.Equal("FALLBACK_FAILED", FaultCode.FallbackFailed.Wire());
    }
}
