// Offline model checks. Run with dotnet test Tests/Contract.Tests --filter FullyQualifiedName~SurfaceDataTests.
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Hosting;
using Xunit;

public sealed class SurfaceDataTests(Xunit.Abstractions.ITestOutputHelper output)
{
    public static IEnumerable<object[]> ModelCases()
    {
        var smoke = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "smoke.json")))!;
        foreach (var suite in new[] { "core/data_model_pointers.yaml", "core/data_deletion.yaml" })
        {
            var cases = smoke[suite]!.AsArray();
            Assert.Equal(7, cases.Count);
            foreach (var entry in cases)
                yield return [suite, entry!["name"]!.GetValue<string>(), entry.ToJsonString()];
        }
    }

    [Theory]
    [MemberData(nameof(ModelCases))]
    public void PinnedModelSteps(string suite, string name, string json)
    {
        output.WriteLine(new Receipt.ContractCase(suite, name).Json());
        var fixture = JsonNode.Parse(json)!;
        Assert.Equal(name, fixture["name"]!.GetValue<string>());
        Assert.Equal("validate", fixture["action"]!.GetValue<string>());
        var steps = fixture["steps"]!.AsArray();
        var create = Parse(Assert.Single(steps[0]!["payload"]!.AsArray())!, EnvelopeOperation.CreateSurface);
        var id = create["surfaceId"]!.GetValue<string>();
        using var data = new SurfaceData(create["dataModel"]!.AsObject());
        foreach (var step in steps.Skip(1))
        {
            var before = data.Read("/");
            SurfaceData.WriteError? error = null;
            foreach (var message in step!["payload"]!.AsArray())
            {
                var update = Parse(message!, EnvelopeOperation.UpdateDataModel);
                Assert.Equal(id, update["surfaceId"]!.GetValue<string>());
                if (!data.Write(update["path"]!.GetValue<string>(), update["value"], out error)) break;
            }
            Assert.Equal(step["expectError"]?["category"]?.GetValue<string>(), error?.Category);
            Assert.Equal(step["expectError"]?["message"]?.GetValue<string>(), error?.Message);
            if (error != null) Assert.True(JsonNode.DeepEquals(before, data.Read("/")), suite);
        }
        if (fixture["expect"] is { } expected)
            Assert.True(JsonNode.DeepEquals(expected["surfaces"]![id]!["dataModel"], data.Read("/")), suite);

        static JsonObject Parse(JsonNode message, EnvelopeOperation operation)
        {
            var envelope = Assert.IsType<VersionedEnvelope>(A2UIMessageParser.ParseLine(message.ToJsonString()));
            Assert.Equal(operation, envelope.Operation);
            return envelope.Body;
        }
    }

    [Fact]
    public void ReplacementsNotifyOnlyChangedInstancesAndNeverRetainCallerObjects()
    {
        var seed = JsonNode.Parse("""{"items":[{"name":"A","old":1},{"name":"B"}]}""")!.AsObject();
        using var model = new SurfaceData(seed);
        var root = new BindingScope("/");
        var first = root.Item("items", 0);
        var second = root.Item("items", 1);
        Assert.Equal("/items/0/name", first.Resolve("name"));
        Assert.Equal("/title", second.Resolve("/title"));
        Assert.Equal(3, second.Item("children", 3).Index);
        var calls = new List<int>();
        using var a = model.Watch(first.Resolve("name"), () => calls.Add(0));
        using var b = model.Watch(second.Resolve("name"), () => calls.Add(1));
        var replacement = new JsonObject { ["name"] = "C" };
        Assert.True(model.Write(first.BasePath, replacement));
        replacement["name"] = "mutated";
        Assert.Equal("C", model.Read("/items/0/name")!.GetValue<string>());
        Assert.Null(model.Read("/items/0/old"));
        Assert.Equal(new[] { 0 }, calls);
        a.Dispose();
        Assert.True(model.Write("/", null));
        Assert.Equal(new[] { 0, 1 }, calls);
        Assert.False(model.Write("/items/99999999", 1));
        Assert.False(model.Write("/a~2b", 1));
        Assert.False(model.Write("/x/__proto__/y", 1));
        Assert.Empty(model.Read("/")!.AsObject());
    }

    [Fact]
    public void SurfaceIdsAreNotCapped()
    {
        var store = new DataModelStore();
        store.GetOrCreate("legacy");
        Assert.False(store.TryReserve("legacy"));
        for (int i = 0; i < 70; i++) Assert.True(store.TryReserve(i.ToString()));
        Assert.True(store.TryEnsureSurface("overflow"));
        store.Release("0");
        Assert.True(store.TryEnsureSurface("0"));
    }

    [Fact]
    public void ArrayGrowthUsesConfiguredInclusiveBoundary()
    {
        using var data = new SurfaceData(new JsonObject(), new RendererLimits { MaxArrayIndex = 2 });
        Assert.True(data.Write("/items/2", "two"));
        Assert.False(data.Write("/items/3", "three"));
        Assert.Equal("two", data.Read("/items/2")!.GetValue<string>());
    }
}
