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
    public void ArrayIndexesRequireCanonicalAsciiDigits()
    {
        var seed = JsonNode.Parse("""{"items":["a","b"],"keys":{"1\u0000":42}}""")!.AsObject();
        using var data = new SurfaceData(seed);
        foreach (var key in new[] { "1\0", "1\0\0", "01", "+1", " 1", "١", "1 ", "" })
        {
            var path = "/items/" + key;
            Assert.Null(data.Read(path, out var found));
            Assert.False(found);
            Assert.False(data.Write(path, 42, out var error));
            Assert.Equal("non-numeric segment", error?.Message);
            Assert.False(data.Write(path, null));
        }
        Assert.Equal(0, data.Revision);
        Assert.True(JsonNode.DeepEquals(seed, data.Read("/")));
        Assert.Equal(42, data.Read("/keys/1\0")!.GetValue<int>());
        Assert.True(data.Write("/items/1", "ok"));
        Assert.Equal("ok", data.Read("/items/1")!.GetValue<string>());
    }

    [Fact]
    public void ArrayGrowthUsesConfiguredInclusiveBoundary()
    {
        using var data = new SurfaceData(new JsonObject(), new RendererLimits { MaxArrayIndex = 2 });
        Assert.True(data.Write("/items/2", "two"));
        Assert.False(data.Write("/items/3", "three"));
        Assert.Equal("two", data.Read("/items/2")!.GetValue<string>());
    }

    [Fact]
    public void ConstructedDepthIncludesPointerAndInsertedValue()
    {
        // The escaped slash and the index each contribute one level.
        var prefix = "/a~1b/0" + string.Concat(Enumerable.Repeat("/x", 47));
        using var data = new SurfaceData(null);
        int notifications = 0;
        using var watch = data.Watch("/", () => notifications++);
        Assert.True(data.Write(prefix, new JsonObject { ["y"] = 1 }));
        Assert.Equal(1, data.Read(prefix + "/y")!.GetValue<int>());
        var before = data.Read("/")!.ToJsonString();
        Assert.False(data.Write(prefix, new JsonObject { ["y"] = new JsonArray(1) }, out var error));
        Assert.Equal("DataError", error?.Category);
        Assert.False(data.Write(prefix + "/other/child", 2));
        Assert.Equal(1, data.Revision);
        Assert.Equal(1, notifications);
        Assert.Equal(before, data.Read("/")!.ToJsonString());
        Assert.Null(data.Read(prefix + "/other/child"));
        Assert.True(data.Write(prefix + "/other/child", null));
        Assert.Equal(1, notifications);
        var over = new JsonObject { ["extra"] = data.Read("/") };
        Assert.False(data.Write("/", over));
        Assert.Throws<FormatException>(() => new SurfaceData(over));
        Assert.True(data.Write(prefix + "/y", 2));
        Assert.Equal(2, notifications);
    }

    [Theory]
    [InlineData("/new/1/child", 1)]
    [InlineData("/empty/1/child", 2)]
    [InlineData("/empty", null)]
    [InlineData("/rows/3/child", 3)]
    [InlineData("/rows/0", null)]
    [InlineData("/rows/1/child", 4)]
    [InlineData("/rows/0/child", 5)]
    [InlineData("/", 6)]
    public void FailedPreparationRestoresFirstChangedBranch(string path, int? replacement)
    {
        const string original = """{"empty":null,"rows":[{"child":0},null]}""";
        using var data = new SurfaceData(JsonNode.Parse(original)!.AsObject());
        int notifications = 0;
        bool? committed = null;
        using var watch = data.Watch("/", () => notifications++);
        using var expand = data.WatchExpansion("/rows", () => success => committed = success);
        data.PrepareWrite = () =>
        {
            Assert.NotEqual(original, data.Read("/")!.ToJsonString());
            Assert.False(data.Write("/nested", true));
            throw new FormatException("Rejected row");
        };
        Assert.False(data.Write(path, replacement));
        Assert.False(committed);
        Assert.Equal(original, data.Read("/")!.ToJsonString());
        Assert.Equal(0, data.Revision);
        Assert.Equal(0, notifications);
        data.PrepareWrite = null;
        Assert.True(data.Write(path, replacement));
        Assert.True(committed);
        Assert.Equal(1, notifications);
    }

    [Fact]
    public void LeafEditsNotifyAncestorsAndSparseSiblingsAndRetryEqualWrites()
    {
        using var data = new SurfaceData(new JsonObject { ["rows"] = new JsonArray() });
        int parent = 0, leaf = 0, gap = 0, retry = 0;
        using var a = data.Watch("/rows", () => parent++);
        using var b = data.Watch("/rows/2/name", () => leaf++);
        using var c = data.Watch("/rows/1", () => gap++);
        using var d = data.Watch("/rows/2/name", () => retry++, () => true);
        Assert.True(data.Write("/rows/2/name", "Ada"));
        Assert.Null(data.Read("/rows/1", out var found));
        Assert.True(found);
        Assert.Equal((1, 1, 1, 1), (parent, leaf, gap, retry));
        Assert.True(data.Write("/rows/2/name", "Ada"));
        Assert.Equal((1, 1, 1, 2), (parent, leaf, gap, retry));
        Assert.True(data.Write("/rows/2", new JsonObject { ["name"] = "Ada", ["extra"] = 1 }));
        Assert.Equal((2, 1, 1, 3), (parent, leaf, gap, retry));
        Assert.True(data.Write("/rows/2/name", "Lin"));
        Assert.Equal((3, 2, 1, 4), (parent, leaf, gap, retry));
    }

    [Fact]
    public void ReentrantWriteNotifiesOnlyItsOwnObserversAndSkipsRetiredWatches()
    {
        using var data = new SurfaceData(null);
        var calls = new List<string>();
        using var a = data.Watch("/a", () =>
        {
            calls.Add("a");
            Assert.True(data.Write("/b", 2));
        });
        using var b = data.Watch("/b", () => calls.Add("b"));
        Assert.True(data.Write("/a", 1));
        Assert.Equal(new[] { "a", "b" }, calls);

        IDisposable? retired = null;
        using var first = data.Watch("/c", () => retired!.Dispose());
        using var last = retired = data.Watch("/c", () => calls.Add("retired"));
        Assert.True(data.Write("/c", 3));
        Assert.Equal(new[] { "a", "b" }, calls);
    }

    [Fact]
    public void LeafWriteAllocationsDoNotScaleWithUnrelatedRows()
    {
        static long Measure(int rows)
        {
            var list = new JsonArray();
            for (int i = 0; i < rows; i++) list.Add(new JsonObject { ["flag"] = false });
            using var data = new SurfaceData(new JsonObject { ["rows"] = list });
            using var watch = data.Watch("/rows/0/flag", () => { });
            Assert.True(data.Write("/rows/0/flag", true));
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10; i++) Assert.True(data.Write("/rows/0/flag", i % 2 == 1));
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        var small = Measure(2_000);
        var large = Measure(10_000);
        Assert.True(large < 2 * small, $"Ten writes at 2,000 rows allocated {small} bytes and at 10,000 rows allocated {large} bytes.");
    }
}
