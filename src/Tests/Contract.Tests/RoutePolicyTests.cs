using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;
using Xunit;

public sealed class RoutePolicyTests : IVersionOnePeer
{
    private readonly List<JsonObject> _sent = [];
    public bool TrySend(JsonObject envelope, JsonObject? metadata) { _sent.Add(envelope); return true; }

    [Fact]
    public async Task ForwardOnlyApplicableItemDefaultsAndPreserveNull()
    {
        var declaration = JsonNode.Parse("""
            {"returnType":"string","properties":{"args":{"type":"object","required":["rows"],
              "properties":{"options":{"default":{},"properties":{"tax":{"default":true}}},
                "rows":{"type":"array","items":{"oneOf":[
                {"required":["other"],"properties":{"phantom":{"default":true}}},
                {"properties":{"quantity":{"type":["integer","null"],"default":1}}}
              ]}}}}}}
            """)!.AsObject();
        var host = new VersionOneHost { Peer = this, AllowDisclosure = (_, _) => true };
        var doc = new Catalog("custom", functions: [new("lookup", declaration)]).ToJson();
        var rows = doc["functions"]!["lookup"]!["properties"]!["args"]!["properties"]!["rows"]!;
        doc["$defs"]!["Row"] = rows["items"]!.DeepClone();
        rows["items"] = new JsonObject { ["$ref"] = "#/$defs/Row" };
        var registry = NativeCatalog.Create(host, [Catalog.FromJson(doc)], null);
        Assert.Throws<SurfaceFault>(() => registry.RemoteCall("custom", "lookup", new()));
        using var surface = new SurfaceContext("s", "custom", new(new JsonObject()), false);
        using var session = new VersionOneSession(host, _ => false, () => [surface]);
        var request = registry.RemoteCall("custom", "lookup", JsonNode.Parse("""{"rows":[{},{"quantity":null}]}""")!.AsObject());
        var pending = session.CallAgentAsync(surface, request, default, "order");
        session.Accept(new() { ["functionCallId"] = "order", ["value"] = "done" });
        Assert.Null((await pending).Error);
        Assert.True(JsonNode.DeepEquals(Assert.Single(_sent), JsonNode.Parse("""
            {"version":"1.0","callAgentFunction":{"surfaceId":"s","functionCallId":"order",
              "callFunction":{"@call":"lookup","catalogId":"custom","args":{"options":{"tax":true},"rows":[{"quantity":1},{"quantity":null}]}}}}
            """)));
    }

    [Theory]
    [InlineData("reset")]
    [InlineData("delete")]
    [InlineData("cancel")]
    [InlineData("refuse")]
    [InlineData("approve")]
    public async Task AuthorityMustSurviveDisclosure(string outcome)
    {
        using var surface = new SurfaceContext("s", "custom", new(new JsonObject()), false);
        var live = new List<SurfaceContext> { surface };
        using var cancellation = new CancellationTokenSource();
        VersionOneSession? current = null;
        var host = new VersionOneHost
        {
            Peer = this,
            AllowDisclosure = (_, _) =>
            {
                if (outcome == "reset") current!.Reset();
                if (outcome == "delete") live.Clear();
                if (outcome == "cancel") cancellation.Cancel();
                return outcome != "refuse";
            }
        };
        using var session = current = new VersionOneSession(host, _ => false, () => live);
        var registry = NativeCatalog.Create(host, [new Catalog("custom")], null);
        var request = registry.RemoteCall("custom", "lookup", new() { ["key"] = "sample" });
        var pending = session.CallAgentAsync(surface, request, cancellation.Token, "test-call");
        if (outcome == "approve")
        {
            Assert.True(JsonNode.DeepEquals(Assert.Single(_sent), JsonNode.Parse("""
                {"version":"1.0","callAgentFunction":{"surfaceId":"s","functionCallId":"test-call",
                  "callFunction":{"@call":"lookup","catalogId":"custom","args":{"key":"sample"}}}}
                """)));
            Assert.False(pending.IsCompleted);
            session.Accept(new() { ["functionCallId"] = "test-call", ["value"] = "done" });
            Assert.Equal("done", (string?)(await pending).Value);
        }
        else
        {
            Assert.Empty(_sent);
            Assert.NotNull((await pending).Error);
        }
    }

    [Fact]
    public void RestrictiveHostsNeedAnExplicitGrant()
    {
        var host = new VersionOneHost
        {
            Peer = this, AllowDisclosure = (_, _) => true, AgentRouting = AgentRoutingMode.ExplicitOnly
        };
        var catalog = new Catalog("only", functions: [new("lookup", new() { ["returnType"] = "string" })]);
        var registry = NativeCatalog.Create(host, [catalog], null);
        using var session = new VersionOneSession(host, _ => false, () => []);
        Assert.Empty(registry.Capabilities(session, false)["1.0"]!["supportedCatalogIds"]!.AsArray());
        Assert.Throws<SurfaceFault>(() => registry.RemoteCall("only", "lookup", new()));
        Assert.Throws<SurfaceFault>(() => registry.RemoteCall("only", "unknown", new()));
        registry.ConfigureRouting("only", null, true);
        Assert.Single(registry.Capabilities(session, false)["1.0"]!["supportedCatalogIds"]!.AsArray());
        Assert.Equal("only", (string?)registry.RemoteCall("only", "unknown", new())["catalogId"]);
        registry.DeclareAgentFunction("only", "blocked", _ => false);
        Assert.Throws<SurfaceFault>(() => registry.RemoteCall("only", "blocked", new()));
        Assert.Throws<SurfaceFault>(() => registry.RemoteCall("only", "@index", new()));
        Assert.Throws<SurfaceFault>(() => registry.RemoteCall("only", "", new()));
        var first = CatalogSchema.Read(new JsonObject { ["catalogId"] = "z" }, "z");
        var second = CatalogSchema.Read(new JsonObject { ["catalogId"] = "a" }, "a");
        var capabilities = CatalogSchema.Capabilities([first, second], "1.0", false);
        Assert.Equal(new[] { "z", "a" }, capabilities["1.0"]!["supportedCatalogIds"]!.AsArray().Select(node => node!.GetValue<string>()).ToArray());
        Assert.Equal(new[] { "supportedCatalogIds" }, capabilities["1.0"]!.AsObject().Select(pair => pair.Key).ToArray());
        Assert.Empty(_sent);
    }

    [Fact]
    public void RouteDefaultsCannotBypassTheHostSchema()
    {
        var definition = JsonNode.Parse("""
            {"returnType":"string","properties":{"args":{"type":"object","additionalProperties":false}}}
            """)!.AsObject();
        var registry = NativeCatalog.Create(new(), [new Catalog("custom", functions: [new("lookup", definition)])], null);
        registry.ConfigureRouting("custom", JsonNode.Parse("""
            {"lookup":{"args":{"type":"object","properties":{"extra":{"default":42}}}}}
            """)!.AsObject(), false);
        Assert.Throws<SurfaceFault>(() => registry.RemoteCall("custom", "lookup", new()));
    }

    [Fact]
    public void InboundActivationCannotBeAdvertised()
    {
        var definition = JsonNode.Parse("""
            {"returnType":"string","allowedCallers":"agentOnly","requiresUserActivation":true}
            """)!.AsObject();
        var failure = Assert.Throws<ArgumentException>(() =>
            new Catalog("custom", functions: [new("lookup", definition, _ => "ok")]));
        Assert.Contains("requiresUserActivation requires rendererOnly", failure.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RouteSelectionDoesNotAuthorizeOrProbeThePeer(bool strict)
    {
        var declaration = JsonNode.Parse("""
            {"returnType":"string","properties":{"args":{"type":"object",
            "properties":{"count":{"type":"number","default":2}}}}}
            """)!.AsObject();
        var catalog = new Catalog("custom", functions: [new("lookup", declaration)]);
        var host = new VersionOneHost { Peer = this, AllowDisclosure = (_, _) => throw new Exception("probe") };
        var registry = NativeCatalog.Create(host, [catalog], null);
        var input = JsonNode.Parse("""{"id":"root","component":"Text","text":{"@call":"absent"}}""")!.AsObject();
        var basic = NativeCatalog.Create(host, [BasicCatalog.V1], null);
        var surface = basic.Capture("s", BasicCatalog.V1.Id);
        if (strict) Assert.Throws<SurfaceFault>(() => surface.Normalize(input, 0, true));
        else surface.Normalize(input, 0, false);
        var request = registry.RemoteCall("custom", "lookup", new());
        Assert.Equal(2, (int)request["args"]!["count"]!);
        Assert.Throws<SurfaceFault>(() => registry.RemoteCall("custom", "lookup", new() { ["count"] = false }));
        Assert.Throws<SurfaceFault>(() => registry.RemoteCall("custom", "@index", new()));
        registry.ConfigureRouting("custom", null, false);
        Assert.Throws<SurfaceFault>(() => registry.RemoteCall("custom", "lookup", new()));
        Assert.Throws<ArgumentException>(() => registry.ConfigureRouting("custom", null, true));
        registry.DeclareAgentFunction("custom", "lookup", _ => false);
        Assert.Throws<SurfaceFault>(() => registry.RemoteCall("custom", "lookup", new()));
    }
}
