// Offline registration oracle. Run dotnet test Tests/Contract.Tests --filter FullyQualifiedName~ProductionTests.
using System.Reflection;
using System.Text.Json.Nodes;
using A2UI.WinUI.Expressions;
using A2UI.WinUI.Rendering;
using A2UI.WinUI.Hosting;
using Xunit;

public sealed class ProductionTests
{
    // Run each case in a fresh test process to detect static initialization cycles.
    [Theory]
    [InlineData("document")]
    [InlineData("explicit")]
    [InlineData("basic")]
    [InlineData("default")]
    public void FirstAccess(string first)
    {
        switch (first)
        {
            case "document":
                Assert.Empty(Catalog.FromJson(new Catalog("empty").ToJson()).Components);
                break;
            case "explicit":
                var host = new VersionOneHost { Catalogs = [new Catalog("only")] };
                var registry = NativeCatalog.Create(host, host.Catalogs, null);
                Assert.True(registry.Contains("only"));
                Assert.False(registry.Contains(NativeCatalog.Basic));
                Assert.False(registry.Functions.Contains(NativeCatalog.Basic, "regex"));
                break;
            case "basic":
                Assert.Equal(18, BasicCatalog.V1.Components.Count);
                break;
            case "default":
                Assert.Single(new VersionOneHost().Catalogs);
                break;
        }
        Verify(NativeCatalog.Create(new(), [BasicCatalog.V1], null));
    }

    [Fact]
    public void DefaultCatalog()
    {
        Assert.Equal("A2UI.WinUI", typeof(NativeCatalog).Assembly.GetName().Name);
        Assert.NotSame(typeof(ProductionTests).Assembly, typeof(NativeCatalog).Assembly);
        Assert.NotEmpty(IntegrationEvidence.Source());
        Verify(NativeCatalog.Create(new(), new VersionOneHost().Catalogs, null));
        var basic = A2UI.WinUI.Hosting.BasicCatalog.V1;
        Assert.All(basic.Components.Values, entry => Assert.True(entry.IsImplemented));
        Assert.All(basic.Functions.Values, entry => Assert.True(entry.IsImplemented));
        var candidate = NativeCatalog.Create(new(), [basic], null);
        Verify(candidate);
        var derived = basic.Derive("alternate");
        var copy = NativeCatalog.Create(new(), [derived], null);
        foreach (var name in basic.Components.Keys)
            Assert.Same(candidate.Resolve(new() { ["component"] = name }, basic.Id),
                copy.Resolve(new() { ["component"] = name }, derived.Id));
        foreach (var name in basic.Functions.Keys)
            Assert.True(copy.Functions.Contains(derived.Id, name));
        Assert.Throws<ArgumentException>(() => NativeCatalog.Create(new(), [new A2UI.WinUI.Hosting.Catalog(basic.Id)], null));
    }

    [Fact]
    public void DirectBindingRequiresValidPointerInOriginalAndDerivedCatalogs()
    {
        foreach (var catalog in new[] { BasicCatalog.V1, BasicCatalog.V1.Derive("other") })
        {
            var surface = NativeCatalog.Create(new(), [catalog], null).Capture("s", catalog.Id);
            Assert.Throws<A2UI.WinUI.Protocol.SurfaceFault>(() => surface.Normalize(JsonNode.Parse("""
                {"component":"Icon","id":"root","name":{"@path":"/bad~2"}}
                """)!.AsObject(), 0, false));
        }
    }

    [Fact]
    public void RejectsMissingAndSubstitutedFactories()
    {
        const string id = "fixture";
        var basic = BasicCatalog.V1;
        var missing = basic.Derive(id, [Catalog.Keep("Text")]);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Verify(NativeCatalog.Create(new(), [missing], null), id: id));

        var text = basic.Derive(id);
        text.Factories["Text"] = text.Factories["Text"] with { Validate = _ => false };
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Verify(NativeCatalog.Create(new(), [text], null), id: id));

        var wrong = basic.Derive(id);
        wrong.Strategies["required"] = (functions, catalog) => functions.Register(catalog, "required", EmailFunction.Evaluate);
        var registry = NativeCatalog.Create(new(), [wrong], null);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Verify(registry, id: id));
    }

    internal static void Verify(NativeCatalog catalog, JsonNode? upstream = null, string id = NativeCatalog.Basic)
    {
        var expected = JsonNode.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "catalog.json")))!;
        var components = expected["components"]!.AsObject();
        var functions = expected["functions"]!.AsObject();
        Assert.Equal(18, components.Count);
        Assert.Equal(14, functions.Count);
        static void Names(JsonObject names, IEnumerable<string> actual) =>
            Assert.Equal(names.Select(p => p.Key).Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
        Names(components, catalog.ComponentNames(id));
        Names(functions, catalog.Functions.Names(id));
        if (upstream != null)
        {
            Names(components, upstream["components"]!.AsObject().Select(p => p.Key));
            Names(functions, upstream["functions"]!.AsObject().Select(p => p.Key));
        }

        var assembly = typeof(NativeCatalog).Assembly;
        foreach (var (name, type) in components)
        {
            var renderer = assembly.GetType($"A2UI.WinUI.Rendering.Renderers.{type}", throwOnError: true)!;
            var factory = renderer.GetField("Factory", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null);
            Assert.Same(Assert.IsType<ComponentFactory>(factory),
                catalog.Resolve(new() { ["component"] = name }, id));
        }

        Assert.False(catalog.Functions.Contains(id, "@index"));
        foreach (var (name, implementation) in functions)
        {
            Assert.True(catalog.Functions.Contains(id, name), name);
            Assert.Equal(implementation!.GetValue<string>(), Implementation(catalog.Functions, id, name));
        }

        using var media = new MediaResolver();
        var legacy = ComponentRendererRegistry.BuildDefault(media);
        Assert.Equal(expected["legacy"]!.AsArray().Select(n => n!.GetValue<string>()).Order(StringComparer.Ordinal),
            legacy.KnownNames.Order(StringComparer.Ordinal));
    }

    private static string Implementation(PureFunctions functions, string id, string name)
    {
        if (functions.IsBuiltin(id, name)) return "builtin";
        var handler = functions.Lookup(id, name)!.Handler;
        var type = handler.Method.DeclaringType!;
        Assert.Same(typeof(NativeCatalog).Assembly, type.Assembly);
        const string prefix = "A2UI.WinUI.Expressions.";
        Assert.StartsWith(prefix, type.FullName);
        return type.IsNested ? type.DeclaringType!.FullName![prefix.Length..]
            : type.FullName![prefix.Length..] + "." + handler.Method.Name;
    }
}
