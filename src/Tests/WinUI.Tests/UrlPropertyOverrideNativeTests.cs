using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using A2UI.WinUI.Actions;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Xaml.Controls;

using UrlPropertyMap = System.Collections.Generic.IReadOnlyDictionary<string,
    System.Collections.Generic.IReadOnlyDictionary<string,
        System.Collections.Generic.IReadOnlyDictionary<string, A2UI.WinUI.Rendering.UrlContext?>>>;
using ComponentUrlProperties = System.Collections.Generic.IReadOnlyDictionary<string,
    A2UI.WinUI.Rendering.UrlContext?>;

internal static class UrlPropertyOverrideNativeTests
{
    internal static async Task Run(StackPanel panel)
    {
        PublicOverrideAndModelUpdates(panel);
        OpenContainerOverrides(panel);
        await PendingOverride(panel);
        CatalogSelection(panel);
        SharedCatalogIsolation(panel);
        ExplicitNonUrlOnUnmarkedProperty(panel);
        ValidationAndLateCatalog(panel);
        NativeBoundariesRemainIntact();
        panel.Children.Clear();
    }

    private static void PublicOverrideAndModelUpdates(StackPanel panel)
    {
        var observed = new List<JsonNode?>();
        var warnings = new List<SurfaceWarning>();
        var infos = new List<UrlCheckInfo?>();
        ComponentNode? mounted = null;
        var rewrites = 0;
        var catalog = MapCatalog("maps", node =>
        {
            mounted = node;
            node.Props.Observe("tileUrl", value => observed.Add(value?.DeepClone()));
        });
        var rewritesByContext = new Dictionary<UrlContext, UrlRewriteHook>
        {
            [UrlContext.Media] = (_, _, info) =>
            {
                rewrites++;
                infos.Add(info);
                return "https://proxy.example/tile";
            }
        };
        var policy = AllowlistUrlSecurityPolicy.WithUrlProperties(
            urlProperties: Overrides(catalog.Id, "MapTile", "tileUrl", UrlContext.Media),
            media: new[] { "allowed.example" }, rewrite: rewritesByContext);
        using var router = A2UIRouter.CreateWithPolicy(panel.DispatcherQueue, policy);
        router.EnableVersionOne(new() { Catalogs = [catalog, BasicCatalog.V1], Warning = warnings.Add });
        router.Push(Definition("public", catalog.Id, null, "https://allowed.example/initial"));

        Check(mounted is not null, "public host component did not mount");
        Check(observed.Count == 1 && observed[0]?.GetValue<string>() == "https://proxy.example/tile",
            "override did not filter the first resolved value");
        Check(rewrites == 1 && infos.Single()!.CatalogId == catalog.Id,
            "rewrite did not receive the effective catalog identity");
        Check(mounted.Props.TryGetValue("tileUrl", out var first) &&
            first?.GetValue<string>() == "https://proxy.example/tile", "TryGetValue returned an unfiltered value");

        router.Push(Update("public", "https://allowed.example/one"));
        Check(rewrites == 2 && observed.Count == 2, "model update did not rewrite exactly once");

        router.Push(Update("public", "https://allowed.example/two"));
        Check(rewrites == 3 && observed.Count == 3, "second model update did not rewrite exactly once");

        router.Push(Update("public", "https://blocked.example/private"));
        Check(observed.Count == 4 && observed[^1] is null, "blocked override value reached ComponentProps");
        Check(rewrites == 3, "blocked value reached the rewrite hook");
        Check(warnings.Single().Message == "https://blocked.example", "blocked warning was not redacted");
        Check(mounted.Props.TryGetValue("tileUrl", out var current) && current is null,
            "TryGetValue did not preserve the blocked result");
    }

    private static void OpenContainerOverrides(StackPanel panel)
    {
        foreach (var shape in new[]
        {
            new JsonObject { ["type"] = "object" },
            new JsonObject { ["type"] = "array" },
            new JsonObject { ["$ref"] = "common_types.json#/$defs/DynamicValue" },
        })
        {
            JsonNode? observed = null;
            var schema = ComponentSchema.Object(optional: [new Property("options", shape)]);
            var catalog = new Catalog("maps", [new ComponentImplementation("MapTile", schema, node =>
            {
                node.Props.Observe("options", value => observed = value?.DeepClone());
                return new Border();
            })]);
            var policy = AllowlistUrlSecurityPolicy.WithUrlProperties(
                Overrides(catalog.Id, "MapTile", "options", UrlContext.Media), media: ["allowed.example"]);
            using var router = A2UIRouter.CreateWithPolicy(panel.DispatcherQueue, policy);
            var warnings = new List<SurfaceWarning>();
            router.EnableVersionOne(new() { Catalogs = [catalog], Warning = warnings.Add });

            var message = JsonNode.Parse(Definition("public", catalog.Id, null, null))!;
            var component = message["createSurface"]!["components"]![0]!.AsObject();
            component.Remove("tileUrl");
            var value = new JsonObject { ["url"] = "https://blocked.example/private" };
            var array = (string?)shape["type"] == "array";
            component["options"] = array ? new JsonArray(value) : value;
            router.Push(message.ToJsonString());

            var expected = JsonNode.Parse(array ? """[{"url":null}]""" : """{"url":null}""");
            Check(JsonNode.DeepEquals(observed, expected), $"unfiltered options for {shape}");
            Check(warnings.Single().Message == "https://blocked.example", $"missing redaction for {shape}");
        }
    }

    private static async Task PendingOverride(StackPanel panel)
    {
        var observed = new List<JsonNode?>();
        var rewrites = 0;
        var resolved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var peer = new RecordingPeer();
        ComponentNode? mounted = null;
        var catalog = MapCatalog("pending", node =>
        {
            mounted = node;
            node.Props.Observe("tileUrl", value =>
            {
                observed.Add(value?.DeepClone());
                if (value is not null) resolved.TrySetResult();
            });
        }, withLookup: true);
        var rewritesByContext = new Dictionary<UrlContext, UrlRewriteHook>
        {
            [UrlContext.Media] = (_, _, _) => { rewrites++; return "https://proxy.example/tile"; }
        };
        var policy = AllowlistUrlSecurityPolicy.WithUrlProperties(
            urlProperties: Overrides(catalog.Id, "MapTile", "tileUrl", UrlContext.Media),
            media: new[] { "allowed.example" }, rewrite: rewritesByContext);
        using var router = A2UIRouter.CreateWithPolicy(panel.DispatcherQueue, policy);
        router.EnableVersionOne(new()
        {
            Catalogs = [catalog, BasicCatalog.V1], Peer = peer,
            AllowDisclosure = (_, _) => true, AgentRouting = AgentRoutingMode.ExplicitOnly
        });
        router.DeclareAgentFunction(catalog.Id, "lookup", _ => true);
        var create = JsonNode.Parse(Definition("pending-surface", catalog.Id, null, null))!.AsObject();
        create["createSurface"]!["components"]![0]!["tileUrl"] = new JsonObject { ["@call"] = "lookup" };
        router.Push(create.ToJsonString());

        Check(mounted is not null, "pending host component did not mount");
        Check(!mounted.Props.TryGetValue("tileUrl", out _), "pending value became resolved");
        Check(rewrites == 0 && observed.Count == 0, "pending value was filtered");
        var call = peer.Messages.Single();
        Check(call.ContainsKey("callAgentFunction"), "pending property did not start an agent call");

        router.Push(new JsonObject
        {
            ["version"] = "1.0",
            ["agentFunctionResponse"] = new JsonObject
            {
                ["functionCallId"] = call["callAgentFunction"]!["functionCallId"]!.DeepClone(),
                ["value"] = "https://allowed.example/resolved"
            }
        }.ToJsonString());
        await resolved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(rewrites == 1 && observed.Count == 1, "resolved value was not filtered once");
        Check(mounted.Props.TryGetValue("tileUrl", out var value) &&
            value?.GetValue<string>() == "https://proxy.example/tile", "resolved value was not stored");
    }

    private static void CatalogSelection(StackPanel panel)
    {
        var values = new Dictionary<string, JsonNode?>();
        var infos = new List<UrlCheckInfo?>();
        void Observe(ComponentNode node) => node.Props.Observe("tileUrl",
            value => values[node.SurfaceId] = value?.DeepClone());
        var first = MapCatalog("catalog-a", Observe);
        var second = MapCatalog("catalog-b", Observe);
        var map = Merge(
            Overrides(first.Id, "MapTile", "tileUrl", UrlContext.Media),
            Overrides(second.Id, "MapTile", "tileUrl", UrlContext.Navigation));
        var rewrites = new Dictionary<UrlContext, UrlRewriteHook>
        {
            [UrlContext.Media] = (_, _, info) => { infos.Add(info); return "https://proxy.example/media"; },
            [UrlContext.Navigation] = (_, _, info) => { infos.Add(info); return "https://proxy.example/navigation"; }
        };
        var policy = AllowlistUrlSecurityPolicy.WithUrlProperties(
            urlProperties: map, media: new[] { "allowed.example" }, navigation: new[] { "allowed.example" }, rewrite: rewrites);
        using var router = A2UIRouter.CreateWithPolicy(panel.DispatcherQueue, policy);
        router.EnableVersionOne(new() { Catalogs = [first, second, BasicCatalog.V1] });
        router.Push(Definition("a", first.Id, null, "https://allowed.example/a"));
        router.Push(Definition("b", first.Id, second.Id, "https://allowed.example/b"));

        Check(values["a"]?.GetValue<string>() == "https://proxy.example/media",
            "surface default catalog did not use its override");
        Check(values["b"]?.GetValue<string>() == "https://proxy.example/navigation",
            "component catalog selection did not use its override");
        Check(infos.Any(info => info?.CatalogId == first.Id) && infos.Any(info => info?.CatalogId == second.Id),
            "rewrite hooks received the wrong catalog identity");
    }

    private static void SharedCatalogIsolation(StackPanel panel)
    {
        var values = new Dictionary<string, JsonNode?>();
        var shared = MapCatalog("shared", node => node.Props.Observe("tileUrl",
            value => values[node.SurfaceId] = value?.DeepClone()));
        var map = Overrides(shared.Id, "MapTile", "tileUrl", UrlContext.Media);
        using var first = A2UIRouter.CreateWithPolicy(panel.DispatcherQueue,
            AllowlistUrlSecurityPolicy.WithUrlProperties(urlProperties: map));
        using var second = A2UIRouter.CreateWithPolicy(panel.DispatcherQueue, new PermissiveUrlSecurityPolicy());
        first.EnableVersionOne(new() { Catalogs = [shared, BasicCatalog.V1] });
        second.EnableVersionOne(new() { Catalogs = [shared, BasicCatalog.V1] });
        first.Push(Definition("one", shared.Id, null, "https://blocked.example/private"));
        second.Push(Definition("two", shared.Id, null, "https://blocked.example/private"));

        Check(values["one"] is null, "first router did not apply its override");
        Check(values["two"]?.GetValue<string>() == "https://blocked.example/private",
            "second router inherited the first router plan");
    }

    private static void ExplicitNonUrlOnUnmarkedProperty(StackPanel panel)
    {
        var observed = new List<JsonNode?>();
        var catalog = MapCatalog("non-url", node => node.Props.Observe("tileUrl", value => observed.Add(value?.DeepClone())));
        var policy = PermissiveUrlSecurityPolicy.WithUrlProperties(
            Overrides(catalog.Id, "MapTile", "tileUrl", null));
        using var router = A2UIRouter.CreateWithPolicy(panel.DispatcherQueue, policy);
        router.EnableVersionOne(new() { Catalogs = [catalog, BasicCatalog.V1] });
        router.Push(Definition("non-url-surface", catalog.Id, null, "https://blocked.example/private"));

        Check(observed.Single()?.GetValue<string>() == "https://blocked.example/private",
            "explicit non-URL changed an unmarked value");
    }

    private static void ValidationAndLateCatalog(StackPanel panel)
    {
        var observed = new List<JsonNode?>();
        var warnings = new List<SurfaceWarning>();
        var late = MapCatalog("late", node => node.Props.Observe("tileUrl", value => observed.Add(value?.DeepClone())));
        var policy = AllowlistUrlSecurityPolicy.WithUrlProperties(
            urlProperties: Overrides(late.Id, "MapTile", "tileUrl", UrlContext.Media));
        using var router = A2UIRouter.CreateWithPolicy(panel.DispatcherQueue, policy);
        router.EnableVersionOne(new() { Catalogs = [BasicCatalog.V1], Warning = warnings.Add });
        router.AddCatalog(late);
        router.Push(Definition("late-surface", late.Id, null, "https://blocked.example/private"));
        Check(observed.Single() is null && warnings.Single().Message == "https://blocked.example",
            "late catalog did not use its override");

        var invalid = MapCatalog("invalid", _ => { });
        using var invalidRouter = A2UIRouter.CreateWithPolicy(panel.DispatcherQueue,
            AllowlistUrlSecurityPolicy.WithUrlProperties(urlProperties: Overrides(invalid.Id, "Missing", "tileUrl", UrlContext.Media)));
        invalidRouter.EnableVersionOne(new() { Catalogs = [BasicCatalog.V1] });
        var before = invalidRouter.Catalogs;
        Throws<ArgumentException>(() => invalidRouter.AddCatalog(invalid));
        Check(invalidRouter.Catalogs.SequenceEqual(before), "failed registration changed the router inventory");
    }

    private static void NativeBoundariesRemainIntact()
    {
        var policy = AllowlistUrlSecurityPolicy.WithUrlProperties(
            urlProperties: Overrides(NativeCatalog.Basic, "Image", "url", UrlContext.Media),
            media: new[] { "allowed.example" }, navigation: new[] { "allowed.example" });
        using var media = MediaResolver.Create(policy);
        Check(media.IsAllowed("https://allowed.example/image"), "allowed native image was blocked");
        Check(!media.IsAllowed("https://blocked.example/image"), "blocked native image was allowed");
        Check(media.TryResolveMediaUri("https://allowed.example/audio") is not null, "allowed playback was blocked");
        Check(media.TryResolveMediaUri("http://allowed.example/audio") is null, "insecure playback was allowed");
        Check(media.TryResolveResolvedMediaUri("https://allowed.example/audio") is not null,
            "resolved playback lost its native check");

        var opened = new List<string>();
        var info = new UrlCheckInfo { FunctionName = "openUrl" };
        var result = OpenUrlFunction.Invoke("https://allowed.example/path", policy, info, null,
            uri => { opened.Add(uri.OriginalString); return true; }, CancellationToken.None);
        Check(result.Succeeded && opened.Single() == "https://allowed.example/path", "allowed openUrl failed");
        Throws<OpenUrlBlockedException>(() => OpenUrlFunction.Invoke("https://blocked.example/path", policy, info, null,
            uri => { opened.Add(uri.OriginalString); return true; }, CancellationToken.None));
        Check(opened.Count == 1, "blocked openUrl reached the host callback");
    }

    private static Catalog MapCatalog(string id, Action<ComponentNode> observe, bool withLookup = false)
    {
        var schema = ComponentSchema.Object(optional: [Property.DynamicString("tileUrl")]);
        IEnumerable<FunctionImplementation>? functions = withLookup
            ? [new FunctionImplementation("lookup", new JsonObject
            {
                ["type"] = "object", ["properties"] = new JsonObject(), ["returnType"] = "string"
            })]
            : null;
        return new Catalog(id, [new ComponentImplementation("MapTile", schema, node =>
        {
            observe(node);
            return new Border();
        })], functions);
    }

    private static string Definition(string surface, string catalog, string? componentCatalog, string? url)
    {
        var model = new JsonObject();
        if (url is not null) model["tile"] = url;
        var component = new JsonObject
        {
            ["id"] = "root", ["component"] = "MapTile",
            ["tileUrl"] = new JsonObject { ["@path"] = "/tile" }
        };
        if (componentCatalog is not null) component["@catalogId"] = componentCatalog;
        var create = new JsonObject
        {
            ["surfaceId"] = surface, ["catalogId"] = catalog, ["dataModel"] = model,
            ["components"] = new JsonArray(component)
        };
        return new JsonObject { ["version"] = "1.0", ["createSurface"] = create }.ToJsonString();
    }

    private static string Update(string surface, string url)
    {
        var update = new JsonObject
        {
            ["surfaceId"] = surface, ["path"] = "/tile", ["value"] = url
        };
        return new JsonObject { ["version"] = "1.0", ["updateDataModel"] = update }.ToJsonString();
    }

    private static UrlPropertyMap Overrides(string catalog, string component, string property, UrlContext? context) =>
        Wrap(catalog, component, new Dictionary<string, UrlContext?> { [property] = context });

    private static UrlPropertyMap Wrap(string catalog, string component,
        IReadOnlyDictionary<string, UrlContext?> properties)
    {
        var components = new Dictionary<string, ComponentUrlProperties> { [component] = properties };
        return new Dictionary<string, IReadOnlyDictionary<string, ComponentUrlProperties>> { [catalog] = components };
    }

    private static UrlPropertyMap Merge(params UrlPropertyMap[] maps)
    {
        var catalogs = new Dictionary<string, IReadOnlyDictionary<string, ComponentUrlProperties>>();
        foreach (var map in maps)
            foreach (var pair in map) catalogs[pair.Key] = pair.Value;
        return catalogs;
    }

    private sealed class RecordingPeer : IVersionOnePeer
    {
        internal List<JsonObject> Messages { get; } = [];
        public bool TrySend(JsonObject envelope, JsonObject? metadata)
        {
            Messages.Add(envelope.DeepClone().AsObject());
            return true;
        }
    }

    private static void Check([DoesNotReturnIf(false)] bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
