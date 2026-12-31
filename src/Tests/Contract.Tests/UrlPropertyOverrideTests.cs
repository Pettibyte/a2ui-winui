using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using Xunit;

using UrlPropertyMap = System.Collections.Generic.IReadOnlyDictionary<string,
    System.Collections.Generic.IReadOnlyDictionary<string,
        System.Collections.Generic.IReadOnlyDictionary<string, A2UI.WinUI.Rendering.UrlContext?>>>;
using ComponentUrlProperties = System.Collections.Generic.IReadOnlyDictionary<string,
    A2UI.WinUI.Rendering.UrlContext?>;

namespace A2UI.Tests;

public sealed class UrlPropertyOverrideTests
{
    [Fact]
    public void SnapshotIsImmutableAndNormalizesExplicitNonUrl()
    {
        var properties = new Dictionary<string, UrlContext?> { ["tileUrl"] = UrlContext.None };
        var policy = PermissiveUrlSecurityPolicy.WithUrlProperties(Wrap("catalog", "MapTile", properties));

        Assert.Null(policy.UrlProperties["catalog"]["MapTile"]["tileUrl"]);
        properties["tileUrl"] = UrlContext.Media;
        Assert.Null(policy.UrlProperties["catalog"]["MapTile"]["tileUrl"]);

        Assert.Throws<ArgumentException>(() => PermissiveUrlSecurityPolicy.WithUrlProperties(
            Map("catalog", "MapTile", "options.src", UrlContext.Media)));
        Assert.Throws<ArgumentException>(() => PermissiveUrlSecurityPolicy.WithUrlProperties(
            Map("catalog", "MapTile", "tileUrl", (UrlContext)99)));
    }

    [Fact]
    public void OverrideMarksUnmarkedScalarAndRewritesOnce()
    {
        var component = JsonNode.Parse("""{"type":"object","properties":{"tileUrl":{"type":"string"}}}""")!.AsObject();
        var overrides = new Dictionary<string, UrlContext?> { ["tileUrl"] = UrlContext.Media };
        var plan = UrlResolutionPlan.Create(component, new(), "tileUrl", overrides);

        Assert.NotNull(plan);
        Assert.Contains("tileUrl", UrlResolutionPlan.PropertyNames(component, new(), overrides));
        var contexts = new List<UrlContext>();
        var result = plan.Apply(JsonValue.Create("https://tiles.example/a"), (url, context) =>
        {
            contexts.Add(context);
            return "https://proxy.example/" + url;
        }, (_, _) => { });

        Assert.Equal(UrlContext.Media, Assert.Single(contexts));
        Assert.Equal("https://proxy.example/https://tiles.example/a", result?.GetValue<string>());
    }

    [Fact]
    public void OverridePreservesExplicitNestedCatalogContext()
    {
        var component = JsonNode.Parse("""
            {"type":"object","properties":{"options":{"type":"object","properties":{
              "plain":{"type":"string"},
              "marked":{"type":"string","x-a2ui-url-context":"media"}
            }}}}
            """)!.AsObject();
        var overrides = new Dictionary<string, UrlContext?> { ["options"] = UrlContext.Embed };
        var plan = UrlResolutionPlan.Create(component, new(), "options", overrides);
        var contexts = new Dictionary<string, UrlContext>();
        var value = JsonNode.Parse("""{"plain":"https://plain.example","marked":"https://marked.example"}""");

        var result = plan!.Apply(value, (url, context) =>
        {
            contexts[url] = context;
            return url;
        }, (_, _) => { });

        Assert.Equal(UrlContext.Embed, contexts["https://plain.example"]);
        Assert.Equal(UrlContext.Media, contexts["https://marked.example"]);
        Assert.Equal(value!.ToJsonString(), result?.ToJsonString());
    }

    [Fact]
    public void OverrideFiltersListItemsAndRedactsBlockedValues()
    {
        var component = JsonNode.Parse("""{"type":"object","properties":{"tiles":{"type":"array","items":{"type":"string"}}}}""")!.AsObject();
        var overrides = new Dictionary<string, UrlContext?> { ["tiles"] = UrlContext.Media };
        var plan = UrlResolutionPlan.Create(component, new(), "tiles", overrides);
        var blocked = new List<string>();
        var value = JsonNode.Parse("""["https://a.example/private","https://b.example/private"]""");

        var result = plan!.Apply(value, (url, _) => url.Contains("a.example") ? url : null,
            (_, redacted) => blocked.Add(redacted));

        var item = Assert.Single(result!.AsArray());
        Assert.Equal("https://a.example/private", item?.GetValue<string>());
        Assert.Equal("https://b.example", Assert.Single(blocked));
    }

    [Fact]
    public void ExplicitNonUrlDoesNotClearCatalogMark()
    {
        var component = JsonNode.Parse("""{"type":"object","properties":{"url":{"type":"string","x-a2ui-url-context":"media"}}}""")!.AsObject();
        var overrides = new Dictionary<string, UrlContext?> { ["url"] = null };
        var plan = UrlResolutionPlan.Create(component, new(), "url", overrides);
        var contexts = new List<UrlContext>();

        var result = plan!.Apply(JsonValue.Create("https://images.example/private"), (url, context) =>
        {
            contexts.Add(context);
            return null;
        }, (_, _) => { });

        Assert.Null(result);
        Assert.Equal(UrlContext.Media, Assert.Single(contexts));
    }

    [Fact]
    public void ValidationRejectsUnknownEnvelopeAndUnsupportedTargets()
    {
        var component = JsonNode.Parse("""{"type":"object","properties":{"count":{"type":"integer"}}}""")!.AsObject();
        Assert.Throws<ArgumentException>(() => UrlResolutionPlan.ValidateOverrides(component, new(),
            new Dictionary<string, UrlContext?> { ["count"] = UrlContext.Media }));
        Assert.Throws<ArgumentException>(() => UrlResolutionPlan.ValidateOverrides(component, new(),
            new Dictionary<string, UrlContext?> { ["missing"] = UrlContext.Media }));
        Assert.Throws<ArgumentException>(() => UrlResolutionPlan.ValidateOverrides(component, new(),
            new Dictionary<string, UrlContext?> { ["id"] = null }));

        var unsupported = JsonNode.Parse("""
            {"type":"object","properties":{
              "children":{"$ref":"common_types.json#/$defs/ChildList"},
              "action":{"$ref":"common_types.json#/$defs/Action"}
            }}
            """)!.AsObject();
        Assert.Throws<ArgumentException>(() => UrlResolutionPlan.ValidateOverrides(unsupported, new(),
            new Dictionary<string, UrlContext?> { ["children"] = UrlContext.Media }));
        Assert.Throws<ArgumentException>(() => UrlResolutionPlan.ValidateOverrides(unsupported, new(),
            new Dictionary<string, UrlContext?> { ["action"] = UrlContext.Media }));

        var dynamic = JsonNode.Parse("""
            {"type":"object","properties":{
              "tileUrl":{"$ref":"common_types.json#/$defs/DynamicString"}
            }}
            """)!.AsObject();
        UrlResolutionPlan.ValidateOverrides(dynamic, new(),
            new Dictionary<string, UrlContext?> { ["tileUrl"] = UrlContext.Media });
        Assert.NotNull(UrlResolutionPlan.Create(dynamic, new(), "tileUrl",
            new Dictionary<string, UrlContext?> { ["tileUrl"] = UrlContext.Media }));

        foreach (var literal in new[] { "{\"const\":1}", "{\"const\":true}", "{\"const\":null}", "{\"enum\":[1,2]}" })
        {
            var schema = JsonNode.Parse("{\"type\":\"object\",\"properties\":{\"value\":" + literal + "}}")!.AsObject();
            Assert.Throws<ArgumentException>(() => UrlResolutionPlan.ValidateOverrides(schema, new(),
                new Dictionary<string, UrlContext?> { ["value"] = UrlContext.Media }));
            Assert.Null(UrlResolutionPlan.Create(schema, new(), "value",
                new Dictionary<string, UrlContext?> { ["value"] = UrlContext.Media }));
        }

        var stringLiteral = JsonNode.Parse("{\"type\":\"object\",\"properties\":{\"value\":{\"const\":\"https://a.example\"}}}")!.AsObject();
        UrlResolutionPlan.ValidateOverrides(stringLiteral, new(),
            new Dictionary<string, UrlContext?> { ["value"] = UrlContext.Media });
        Assert.NotNull(UrlResolutionPlan.Create(stringLiteral, new(), "value",
            new Dictionary<string, UrlContext?> { ["value"] = UrlContext.Media }));
    }

    [Fact]
    public void HostContextReplacesTopLevelCatalogContext()
    {
        var component = JsonNode.Parse("""{"type":"object","properties":{"url":{"type":"string","x-a2ui-url-context":"navigation"}}}""")!.AsObject();
        var overrides = new Dictionary<string, UrlContext?> { ["url"] = UrlContext.Media };
        var plan = UrlResolutionPlan.Create(component, new(), "url", overrides);
        var contexts = new List<UrlContext>();

        _ = plan!.Apply(JsonValue.Create("https://images.example/a"), (url, context) =>
        {
            contexts.Add(context);
            return url;
        }, (_, _) => { });

        Assert.Equal(UrlContext.Media, Assert.Single(contexts));
    }

    [Fact]
    public void OverrideFlowsThroughLocalReferencesAndAdditionalProperties()
    {
        var component = JsonNode.Parse("""
            {"type":"object","properties":{"options":{"$ref":"#/$defs/stringMap"}},
             "$defs":{"stringMap":{"type":"object","properties":{"plain":{"type":"string"}},
             "additionalProperties":{"type":"string","x-a2ui-url-context":"navigation"}}}}
            """)!.AsObject();
        var overrides = new Dictionary<string, UrlContext?> { ["options"] = UrlContext.Media };
        var plan = UrlResolutionPlan.Create(component, component, "options", overrides);
        var contexts = new Dictionary<string, UrlContext>();
        var value = JsonNode.Parse("""{"plain":"https://plain.example","extra":"https://extra.example"}""");

        _ = plan!.Apply(value, (url, context) =>
        {
            contexts[url] = context;
            return url;
        }, (_, _) => { });

        Assert.Equal(UrlContext.Media, contexts["https://plain.example"]);
        Assert.Equal(UrlContext.Navigation, contexts["https://extra.example"]);
    }

    [Fact]
    public void OverrideFlowsThroughSchemaBranchesAndNestedContainers()
    {
        var component = JsonNode.Parse("""
            {"type":"object","properties":{
              "all":{"allOf":[{"type":"object","properties":{"value":{"type":"string"}}}]},
              "any":{"anyOf":[{"type":"object","properties":{"value":{"type":"string"}}}]},
              "one":{"oneOf":[{"type":"object","properties":{"value":{"type":"string"}}}]},
              "nested":{"type":"object","properties":{"items":{"type":"array","items":{
                "type":"object","properties":{"url":{"type":"string"}}
              }}}}
            }}
            """)!.AsObject();
        var overrides = new Dictionary<string, UrlContext?>
        {
            ["all"] = UrlContext.Media, ["any"] = UrlContext.Media,
            ["one"] = UrlContext.Media, ["nested"] = UrlContext.Media
        };

        foreach (var name in new[] { "all", "any", "one" })
        {
            var plan = UrlResolutionPlan.Create(component, new(), name, overrides);
            var contexts = new List<UrlContext>();
            var value = JsonNode.Parse("{\"value\":\"https://" + name + ".example\"}");
            _ = plan!.Apply(value, (url, context) => { contexts.Add(context); return url; }, (_, _) => { });
            Assert.Equal(UrlContext.Media, Assert.Single(contexts));
        }

        var nestedPlan = UrlResolutionPlan.Create(component, new(), "nested", overrides);
        var nestedContexts = new List<UrlContext>();
        var nestedValue = JsonNode.Parse("{\"items\":[{\"url\":\"https://nested.example\"}]}");
        _ = nestedPlan!.Apply(nestedValue, (url, context) => { nestedContexts.Add(context); return url; }, (_, _) => { });
        Assert.Equal(UrlContext.Media, Assert.Single(nestedContexts));

        var open = JsonNode.Parse("""
            {"type":"object","properties":{"options":{"type":"object","properties":{
              "tiles":{"type":"array"},
              "links":{"type":"object","x-a2ui-url-context":"navigation"},
              "dynamic":{"$ref":"common_types.json#/$defs/DynamicValue"}
            }}}}
            """)!.AsObject();
        var planForOpen = UrlResolutionPlan.Create(open, new(), "options",
            new Dictionary<string, UrlContext?> { ["options"] = UrlContext.Media });
        var input = JsonNode.Parse("""
            {"tiles":[{"url":"https://blocked.example/a"},null,1,true],
             "links":{"extra":["https://allowed.example/page"]},
             "dynamic":{"nested":[["https://blocked.example/b","https://allowed.example/image"]]},
             "other":{"url":"https://blocked.example/c"}}
            """);
        var rejected = new List<string>();
        var checkedUrls = new Dictionary<string, UrlContext>();
        var filtered = planForOpen!.Apply(input, (url, context) =>
        {
            checkedUrls.Add(url, context);
            return url.StartsWith("https://allowed.example/", StringComparison.Ordinal) ? url + "/proxy" : null;
        }, (_, redacted) => rejected.Add(redacted));
        Assert.Equal(5, checkedUrls.Count);
        foreach (var (url, context) in checkedUrls)
            Assert.Equal(url == "https://allowed.example/page" ? UrlContext.Navigation : UrlContext.Media, context);
        Assert.Equal(3, rejected.Count);
        Assert.All(rejected, redacted => Assert.Equal("https://blocked.example", redacted));
        Assert.True(JsonNode.DeepEquals(filtered, JsonNode.Parse("""
            {"tiles":[{"url":null},null,1,true],
             "links":{"extra":["https://allowed.example/page/proxy"]},
             "dynamic":{"nested":[["https://allowed.example/image/proxy"]]},
             "other":{"url":null}}
            """)));
    }

    [Fact]
    public void OverrideSupportsTypelessObjectsAndArrays()
    {
        var component = JsonNode.Parse("""
            {"type":"object","properties":{
              "dynamicObject":{"properties":{"url":{"type":"string"}}},
              "dynamicArray":{"items":{"type":"string"}}
            }}
            """)!.AsObject();
        var overrides = new Dictionary<string, UrlContext?>
        {
            ["dynamicObject"] = UrlContext.Media, ["dynamicArray"] = UrlContext.Media
        };
        var contexts = new List<UrlContext>();
        var objectPlan = UrlResolutionPlan.Create(component, new(), "dynamicObject", overrides);
        _ = objectPlan!.Apply(JsonNode.Parse("{\"url\":\"https://object.example\"}"),
            (url, context) => { contexts.Add(context); return url; }, (_, _) => { });
        Assert.Equal(UrlContext.Media, Assert.Single(contexts));

        contexts.Clear();
        var arrayPlan = UrlResolutionPlan.Create(component, new(), "dynamicArray", overrides);
        _ = arrayPlan!.Apply(JsonNode.Parse("[\"https://array.example\"]"),
            (url, context) => { contexts.Add(context); return url; }, (_, _) => { });
        Assert.Equal(UrlContext.Media, Assert.Single(contexts));
    }

    [Fact]
    public void CatalogSnapshotRejectsPolicyChange()
    {
        var catalog = new Catalog("shared");
        using var firstMedia = MediaResolver.Create(new PermissiveUrlSecurityPolicy());
        using var secondMedia = MediaResolver.Create(new PermissiveUrlSecurityPolicy());
        var first = NativeCatalog.Create(new(), [catalog], firstMedia);

        Assert.Throws<ArgumentException>(() => NativeCatalog.Create(new(), [], secondMedia, first));
    }

    [Fact]
    public void SnapshotCopiesEveryMapLevelAndUsesOrdinalKeys()
    {
        var properties = new Dictionary<string, UrlContext?> { ["tileUrl"] = UrlContext.Media };
        var components = new Dictionary<string, ComponentUrlProperties> { ["MapTile"] = properties };
        var catalogs = new Dictionary<string, IReadOnlyDictionary<string, ComponentUrlProperties>> { ["catalog"] = components };
        var policy = PermissiveUrlSecurityPolicy.WithUrlProperties(catalogs);

        properties.Clear();
        components.Clear();
        catalogs.Clear();

        Assert.Equal(UrlContext.Media, policy.UrlProperties["catalog"]["MapTile"]["tileUrl"]);
        Assert.False(policy.UrlProperties.ContainsKey("Catalog"));
    }

    [Fact]
    public void ExplicitNonUrlOnUnmarkedPropertyCreatesNoPlan()
    {
        var component = JsonNode.Parse("""{"type":"object","properties":{"url":{"type":"string"}}}""")!.AsObject();
        foreach (var context in new UrlContext?[] { null, UrlContext.None })
        {
            var overrides = new Dictionary<string, UrlContext?> { ["url"] = context };
            Assert.Null(UrlResolutionPlan.Create(component, new(), "url", overrides));
            Assert.DoesNotContain("url", UrlResolutionPlan.PropertyNames(component, new(), overrides));
        }
    }

    [Fact]
    public void ExistingNullConstructorCallsRemainValid()
    {
        _ = new PermissiveUrlSecurityPolicy(null);
        _ = new AllowlistUrlSecurityPolicy(null);
    }

    private static UrlPropertyMap Map(string catalog, string component, string property, UrlContext? context) =>
        Wrap(catalog, component, new Dictionary<string, UrlContext?> { [property] = context });

    private static UrlPropertyMap Wrap(string catalog, string component,
        IReadOnlyDictionary<string, UrlContext?> properties)
    {
        var components = new Dictionary<string, ComponentUrlProperties> { [component] = properties };
        return new Dictionary<string, IReadOnlyDictionary<string, ComponentUrlProperties>> { [catalog] = components };
    }
}
