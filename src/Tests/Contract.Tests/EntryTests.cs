using A2UI.WinUI.Hosting;
using System.Text.Json.Nodes;
using Xunit;

public sealed class EntryTests
{
    [Fact]
    public void ComposeAndSelectKeepOnlyReferencedDefinitions()
    {
        var library = Catalog.Compose("library", [BasicComponents.Text, BasicComponents.Tabs],
            [BasicFunctions.FormatNumber], "Guidance");
        Assert.True(library.ToJson()["$defs"]!["Weight"] != null);
        Assert.Equal(2, library.Components.Count);
        Assert.True(library.Components["Tabs"].IsImplemented);
        var compact = library.Select("compact", [ComponentSelection.Keep("Text"),
            ComponentSelection.Add(ComponentEntry.From(new("Badge", new(), _ => throw new Exception())))], []);
        Assert.Empty(compact.Functions);
        Assert.Null(compact.ToJson()["instructions"]);
        Assert.Equal(2, compact.ToJson()["$defs"]!["anyComponent"]!["oneOf"]!.AsArray().Count);
        Assert.Throws<ArgumentException>(() => library.Select("library"));
        Assert.Throws<ArgumentException>(() => library.Select("x", [ComponentSelection.Keep("text")]));
        Assert.Throws<ArgumentException>(() => Catalog.Compose("x", [BasicComponents.Text, BasicComponents.Text]));
        Assert.Null(library.Select("empty", [], []).ToJson()["$defs"]!["Weight"]);
        Assert.Single(library.Select("all").Functions);
        var doc = library.ToJson();
        doc["$defs"]!["Weight"] = JsonNode.Parse("""{"type":"string"}""");
        var other = Catalog.FromJson(doc);
        Assert.Throws<ArgumentException>(() => Catalog.Compose("mixed", [BasicComponents.Text, other.Components["Tabs"]]));
    }

    [Fact]
    public void InspectDeclarationsWithoutConstructingViews()
    {
        var component = new ComponentImplementation("Caption", new(), _ => throw new Exception());
        var local = new FunctionImplementation("lookup", new() { ["returnType"] = "string" }, _ => "ok");
        var catalog = new Catalog("demo", [component], [local]);
        var imported = Catalog.FromJson(catalog.ToJson());
        Assert.False(imported.Components["Caption"].IsImplemented);
        Assert.False(imported.Functions["lookup"].IsImplemented);
        Assert.False(imported.Components.ContainsKey("caption"));
        Assert.True(ComponentEntry.From(component).IsImplemented);
        Assert.True(FunctionEntry.From(local).IsImplemented);
        Assert.True(catalog.Components["Caption"].IsImplemented);
        Assert.True(catalog.Functions["lookup"].IsImplemented);
        catalog.Components["Caption"].Schema.Clear();
        Assert.True(catalog.Components["Caption"].Schema.ContainsKey("properties"));
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, FunctionEntry>)catalog.Functions).Clear());
        var empty = catalog.Derive("empty", [], []);
        Assert.Empty(empty.Components);
        Assert.Empty(empty.Functions);
        Assert.True(BasicCatalog.V1.Components["Text"].IsImplemented);
        Assert.True(BasicCatalog.V1.Functions["formatString"].IsImplemented);
    }
}
