using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
using Xunit;

public class GraphTests
{
    private static readonly Dictionary<string, string[]> Tree = new() { ["r"] = ["a"], ["a"] = [] };

    private static void Check(GraphDiagnostic? result, GraphIssue issue, string id, string message)
    {
        Assert.NotNull(result);
        Assert.Equal(issue, result.Issue);
        Assert.Equal(id, result.ComponentId);
        Assert.Equal(message, result.Message);
        var integrity = Assert.Throws<SurfaceFault>(() => VersionedSurface.GraphFallback(result, false, false, true));
        Assert.Equal(issue, integrity.GraphIssue);
        Assert.Equal(("INTEGRITY_ERROR", message, false), (integrity.Code, integrity.Message, integrity.RejectedReplacement));
        if (issue is GraphIssue.Cycle or GraphIssue.SelfReference)
        {
            var fallback = VersionedSurface.GraphFallback(result, false, true, false);
            Assert.Equal(("CYCLIC_REFERENCE", "Circular component reference."), (fallback.Code, fallback.Message));
            foreach (var replacing in new[] { false, true })
            {
                var strict = Assert.Throws<SurfaceFault>(() => VersionedSurface.GraphFallback(result, true, false, replacing));
                Assert.Equal(("RECURSION_LIMIT_EXCEEDED", "Circular reference detected at root", replacing),
                    (strict.Code, strict.Message, strict.RejectedReplacement));
                Assert.Equal(replacing ? "IntegrityError" : "RecursionError", strict.Category);
            }
        }
        else
        {
            var strict = Assert.Throws<SurfaceFault>(() => VersionedSurface.GraphFallback(result, true, true, false));
            Assert.Equal(("INTEGRITY_ERROR", message), (strict.Code, strict.Message));
        }
    }

    [Fact]
    public void ClosedAndStreamingPolicies()
    {
        Check(ComponentGraph.Check(Tree, "x", 1, true), GraphIssue.MissingRoot, "x", "Missing root component");
        Assert.Null(ComponentGraph.Check(Tree, "x", 1, false));
        var missing = new Dictionary<string, string[]> { ["r"] = ["late"] };
        Check(ComponentGraph.Check(missing, "r", 1, true), GraphIssue.Dangling, "late", "Dangling reference: component references non-existent component 'late'");
        Assert.Null(ComponentGraph.Check(missing, "r", 1, false));
        var orphan = new Dictionary<string, string[]>(Tree) { ["x"] = [] };
        Check(ComponentGraph.Check(orphan, "r", 1, true), GraphIssue.Unreachable, "x", "Component 'x' is not reachable from 'r'");
        Assert.Null(ComponentGraph.Check(orphan, "r", 1, true, true));
        orphan["x"] = ["x"];
        Check(ComponentGraph.Check(orphan, "r", 1, false), GraphIssue.SelfReference, "x", "Self-reference detected");
        Check(ComponentGraph.Check(orphan, "r", 1, true, true), GraphIssue.SelfReference, "x", "Self-reference detected");
        var cycle = new Dictionary<string, string[]>(Tree) { ["a"] = ["r"] };
        Check(ComponentGraph.Check(cycle, "r", 2, true), GraphIssue.Cycle, "r", "Circular component reference");
    }

    [Theory]
    [InlineData(true, "late", " in field 'slots[0]'")]
    [InlineData(false, "late", "")]
    [InlineData(true, "late'id", "")]
    public void DocumentFieldAnnotation(bool strict, string child, string suffix)
    {
        var catalog = JsonNode.Parse("""
            {"catalogId":"custom","components":{"Stack":{"type":"object","properties":{
              "id":{"type":"string"},"component":{"const":"Stack"},
              "slots":{"type":"array","items":{"$ref":"common_types.json#/$defs/ComponentId"}}
            },"required":["component","slots"]}}}
            """)!.AsObject();
        var validator = new DocumentValidator([CatalogSchema.Read(catalog)]);
        var messages = JsonNode.Parse("""
            [{"version":"1.0","createSurface":{"surfaceId":"s","catalogId":"custom",
              "components":[{"id":"root","component":"Stack","slots":[]}]}}]
            """)!.AsArray();
        var slots = messages[0]!["createSurface"]!["components"]![0]!["slots"]!.AsArray();
        slots.Add(child);
        var fault = validator.AcceptBatch(messages, strict);
        Assert.NotNull(fault);
        Assert.Equal("VALIDATION_FAILED", fault.Code);
        if (child == "late'id")
            Assert.Equal("Invalid slots", fault.Message);
        else
            Assert.Equal($"Dangling reference: component references non-existent component '{child}'{suffix}", fault.Message);
        slots.Clear();
        Assert.Null(validator.AcceptBatch(messages, strict));
    }

    [Fact]
    public void EnvelopeIdIsNotAChildReference()
    {
        var catalog = JsonNode.Parse("""
            {"catalogId":"custom","components":{"Panel":{
              "type":"object","properties":{
                "id":{"$ref":"common_types.json#/$defs/ComponentId"},
                "component":{"const":"Panel"},
                "child":{"$ref":"common_types.json#/$defs/Child"},
                "items":{"type":"array","items":{"type":"object","properties":{
                  "id":{"$ref":"common_types.json#/$defs/ComponentId"}
                },"required":["id"]}}
              },"required":["id","component"]}
            }}
            """)!.AsObject();
        var validator = new DocumentValidator([CatalogSchema.Read(catalog)]);
        var create = JsonNode.Parse("""
            [{"version":"1.0","createSurface":{"surfaceId":"s","catalogId":"custom","components":[
              {"id":"root","component":"Panel","child":"leaf","items":[{"id":"leaf"}]},
              {"id":"leaf","component":"Panel"}
            ]}}]
            """)!.AsArray();
        Assert.Null(validator.AcceptBatch(create, true));

        var missing = JsonNode.Parse("""
            [{"version":"1.0","updateComponents":{"surfaceId":"s","components":[
              {"id":"root","component":"Panel","child":"leaf","items":[{"id":"missing"}]}
            ]}}]
            """)!.AsArray();
        var fault = validator.AcceptBatch(missing, true);
        Assert.NotNull(fault);
        Assert.Contains("missing", fault.Message);
        Assert.Contains("items[0].id", fault.Message);

        var cycle = JsonNode.Parse("""
            [{"version":"1.0","updateComponents":{"surfaceId":"s","components":[
              {"id":"root","component":"Panel","child":"root","items":[]}
            ]}}]
            """)!.AsArray();
        fault = validator.AcceptBatch(cycle, true);
        Assert.NotNull(fault);
        Assert.Contains("Self-reference", fault.Message);

        var schema = CatalogSchema.Read(catalog);
        var lookup = new SurfaceCatalogs("plan", "custom", new Dictionary<string, CatalogSchema?> { ["custom"] = schema });
        var normalized = lookup.Normalize(JsonNode.Parse("""
            {"id":"root","component":"Panel","child":"leaf","items":[{"id":"leaf"}]}
            """)!.AsObject(), 0, false);
        Assert.Equal(["/child", "/items/0/id"], schema.OrderedChildren(normalized));
    }

    [Fact]
    public void DocumentDistinguishesInitialCycleFromRejectedUpdate()
    {
        var validator = new DocumentValidator([CatalogSchema.Read(BasicSchema.Builtin)]);
        var create = JsonNode.Parse("""
            [{"version":"1.0","createSurface":{"surfaceId":"s","catalogId":"https://a2ui.org/catalogs/basic/v1/catalog.json",
              "components":[{"id":"root","component":"Card","child":"a"},{"id":"a","component":"Card","child":"root"}]}}]
            """)!.AsArray();
        Assert.Equal("Circular reference detected", validator.AcceptBatch(create, true)?.Message);
        create[0]!["createSurface"]!["components"]![1] = JsonNode.Parse("""{"id":"a","component":"Text","text":"ok"}""");
        Assert.Null(validator.AcceptBatch(create, true));
        var update = JsonNode.Parse("""
            [{"version":"1.0","updateComponents":{"surfaceId":"s",
              "components":[{"id":"a","component":"Card","child":"root"}]}}]
            """)!.AsArray();
        Assert.Equal("Circular reference detected in update", validator.AcceptBatch(update, true)?.Message);
        var components = update[0]!["updateComponents"]!["components"]!;
        components[0]!["child"] = "a";
        Assert.Equal("Self-reference detected", validator.AcceptBatch(update, true)?.Message);
        // Updating only the parent still sees the last accepted Text child.
        components[0] = JsonNode.Parse("""{"id":"root","component":"Card","child":"a"}""");
        Assert.Null(validator.AcceptBatch(update, true));
    }

    [Fact]
    public void DepthIncludesCachedSuffixAndLateSlot()
    {
        Assert.Null(ComponentGraph.Check(Tree, "r", 1, true));
        Check(ComponentGraph.Check(Tree, "r", 0, true), GraphIssue.DepthLimit, "a", "Global recursion limit exceeded");
        var dag = new Dictionary<string, string[]>(Tree) { ["r"] = ["a", "b"], ["a"] = ["late"], ["b"] = ["a"] };
        Check(ComponentGraph.Check(dag, "r", 2, false), GraphIssue.DepthLimit, "a", "Global recursion limit exceeded");
        Assert.Null(ComponentGraph.Check(dag, "r", 3, false));
    }

    [Fact]
    public void ExpandedNodeLimitCountsSharedDagOccurrences()
    {
        var dag = new Dictionary<string, string[]>
        {
            ["r"] = ["a", "b"],
            ["a"] = ["shared"],
            ["b"] = ["shared"],
            ["shared"] = [],
        };
        Assert.Null(ComponentGraph.Check(dag, "r", 2, true, maxExpandedNodes: 5));
        var problem = ComponentGraph.Check(dag, "r", 2, true, maxExpandedNodes: 4);
        Assert.NotNull(problem);
        Assert.Equal(GraphIssue.ExpandedNodeLimit, problem.Issue);
        Assert.Equal("Expanded component tree limit exceeded", problem.Message);
    }

    [Fact]
    public void ExpandedNodeLimitCountsMissingReferencesAsPlaceholders()
    {
        var graph = new Dictionary<string, string[]> { ["r"] = ["missing", "missing"] };
        Assert.Null(ComponentGraph.Check(graph, "r", 1, false, maxExpandedNodes: 3));
        var problem = ComponentGraph.Check(graph, "r", 1, false, maxExpandedNodes: 2);
        Assert.NotNull(problem);
        Assert.Equal(GraphIssue.ExpandedNodeLimit, problem.Issue);
    }

    [Fact]
    public void ExpandedNodeLimitAcceptsTenThousandAndRejectsTenThousandOne()
    {
        const int limit = 10_000;
        var graph = new Dictionary<string, string[]>
        {
            ["root"] = new string[limit - 1],
            ["leaf"] = [],
        };
        Array.Fill(graph["root"], "leaf");
        Assert.Null(ComponentGraph.Check(graph, "root", 1, true, maxExpandedNodes: limit));

        graph["root"] = new string[limit];
        Array.Fill(graph["root"], "leaf");
        var problem = ComponentGraph.Check(graph, "root", 1, true, maxExpandedNodes: limit);
        Assert.NotNull(problem);
        Assert.Equal(GraphIssue.ExpandedNodeLimit, problem.Issue);
        Assert.Equal("Expanded component tree limit exceeded", problem.Message);
    }

    [Fact]
    public void ExpandedNodeLimitRejectsDagBomb()
    {
        var dag = new Dictionary<string, string[]> { ["root"] = Enumerable.Repeat("L11", 4).ToArray() };
        for (var i = 11; i >= 2; i--)
            dag[$"L{i:00}"] = Enumerable.Repeat($"L{i - 1:00}", 4).ToArray();
        dag["L01"] = Enumerable.Repeat("leaf", 4).ToArray();
        dag["leaf"] = [];
        var problem = ComponentGraph.Check(dag, "root", 12, true, maxExpandedNodes: 10_000);
        Assert.NotNull(problem);
        Assert.Equal(GraphIssue.ExpandedNodeLimit, problem.Issue);
        Assert.Equal("Expanded component tree limit exceeded", problem.Message);
    }

    [Fact]
    public void ExpandedNodeLimitChecksAllowedOrphanSubtrees()
    {
        var graph = new Dictionary<string, string[]>
        {
            ["root"] = ["leaf"], ["leaf"] = [],
            ["orphan"] = ["shared", "shared"], ["shared"] = ["missing", "missing"],
        };
        Assert.Null(ComponentGraph.Check(graph, "root", 2, false, true, 7));
        var problem = ComponentGraph.Check(graph, "root", 2, false, true, 6);
        Assert.NotNull(problem);
        Assert.Equal(GraphIssue.ExpandedNodeLimit, problem.Issue);

        // With a present root and only orphans allowed, upstream counts the
        // root subtree, not every allowed orphan subtree.
        var closedOrphans = new Dictionary<string, string[]>
        {
            ["root"] = ["leaf"], ["leaf"] = [],
            ["orphan"] = ["shared"], ["shared"] = ["leaf"],
        };
        Assert.Null(ComponentGraph.Check(closedOrphans, "root", 2, true, true, 2));
    }

    private static void ConfiguredExpandedLimitIsSharedByStrictAndRelaxedValidation()
    {
        const string catalog = "https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json";
        var json = """
            [{"version":"1.0","createSurface":{"surfaceId":"s","catalogId":"__CATALOG__",
              "components":[
                {"id":"root","component":"Column","children":["a","b","c"]},
                {"id":"a","component":"Text","text":"a"},
                {"id":"b","component":"Text","text":"b"},
                {"id":"c","component":"Text","text":"c"}
              ]}}]
            """.Replace("__CATALOG__", catalog);
        var messages = JsonNode.Parse(json)!.AsArray();
        var validatorTail = new DocumentValidator([CatalogSchema.Read(BasicSchema.Builtin)],
            new RendererLimits { MaxDynamicChildListSize = 2 });
        var tail = messages.DeepClone().AsArray();
        var definitions = tail[0]!["createSurface"]!["components"]!.AsArray();
        definitions.RemoveAt(3);
        Assert.StartsWith("Dangling reference", validatorTail.AcceptBatch(tail, true)!.Message);
        definitions.Add(JsonNode.Parse("""{"id":"c","component":"Card","child":"root"}"""));
        Assert.Equal("Circular reference detected", validatorTail.AcceptBatch(tail, true)?.Message);
        foreach (var strict in new[] { true, false })
        {
            var validator = new DocumentValidator([CatalogSchema.Read(BasicSchema.Builtin)],
                new RendererLimits { MaxExpandedNodes = 3, MaxDynamicChildListSize = 2 });
            Assert.Equal("RECURSION_LIMIT_EXCEEDED", validator.AcceptBatch(messages, strict)?.Code);
            validator = new DocumentValidator([CatalogSchema.Read(BasicSchema.Builtin)],
                new RendererLimits { MaxExpandedNodes = 4, MaxDynamicChildListSize = 2 });
            Assert.Null(validator.AcceptBatch(messages, strict));
        }
    }

    [Fact]
    public void ExpandedNodeLimitMapsToRecursionFault()
    {
        var graph = new Dictionary<string, string[]> { ["r"] = ["leaf"], ["leaf"] = [] };
        var problem = ComponentGraph.Check(graph, "r", 1, true, maxExpandedNodes: 1)!;
        var fault = Assert.Throws<SurfaceFault>(() =>
            VersionedSurface.GraphFallback(problem, false, false, true));
        Assert.Equal(GraphIssue.ExpandedNodeLimit, fault.GraphIssue);
        Assert.Equal(("RECURSION_LIMIT_EXCEEDED", "Expanded component tree limit exceeded", false),
            (fault.Code, fault.Message, fault.RejectedReplacement));
        Assert.Equal("RecursionError", fault.Category);
        ConfiguredExpandedLimitIsSharedByStrictAndRelaxedValidation();
    }
}
