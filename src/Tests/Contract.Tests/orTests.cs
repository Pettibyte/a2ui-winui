// Isolated Phase 2 card tests for the pure function "or".
// Run with: dotnet test Tests/Contract.Tests -c Release --filter "FullyQualifiedName~orTests."
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Expressions;
using Xunit;

public sealed class orTests
{
    private const string Catalog = "test";

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }

    // The subject is registered only in this private registry, exactly as production would:
    // the array DynamicBoolean declaration coerces every element before the real handler runs.
    private static PureFunctions Registry(string locale = "en-US")
    {
        var functions = new PureFunctions(new(CultureInfo.GetCultureInfo(locale), TimeZoneInfo.Utc, new Clock()));
        functions.Register(Catalog, "or", (environment, args) =>
        {
            Assert.Equal(locale, environment.Locale.Name);
            Assert.Equal(TimeZoneInfo.Utc, environment.TimeZone);
            Assert.Equal(DateTimeOffset.UnixEpoch, environment.Clock.GetUtcNow());
            return OrFunction.Evaluate(environment, args);
        }, dynamicBooleans: [("values", true)]);
        return functions;
    }

    private static JsonNode? Resolve(JsonObject args, PureFunctions? functions = null)
    {
        using var data = new SurfaceData(new());
        var call = new JsonObject { ["@call"] = "or", ["args"] = args.DeepClone() };
        return new Evaluation(data, new("/"), Catalog, functions ?? Registry()).Resolve(call);
    }

    private static void AssertTrue(JsonNode? result)
    {
        Assert.Equal(JsonValueKind.True, result!.GetValueKind());
        Assert.True(result.GetValue<bool>());
    }

    private static void AssertFalse(JsonNode? result)
    {
        Assert.Equal(JsonValueKind.False, result!.GetValueKind());
        Assert.False(result.GetValue<bool>());
    }

    // Pinned evaluate_function cases and the or portion of the mixed logical case,
    // read from the private fixture copied to AppContext.BaseDirectory. Expected values
    // come from the pinned YAML, never from the handler under test.
    public static IEnumerable<object?[]> PinnedCases()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "or", "cases.json");
        foreach (var row in JsonNode.Parse(File.ReadAllText(path))!.AsArray())
            yield return new object?[] { (string)row!["name"]!, row["args"]!.ToJsonString(),
                row["expect"]?.ToJsonString(), (string?)row["expectError"]?.GetValue<string>() };
    }

    [Theory, MemberData(nameof(PinnedCases))]
    public void PinnedPureCases(string name, string args, string? expect, string? error)
    {
        var call = new JsonObject { ["@call"] = "or", ["args"] = JsonNode.Parse(args) };
        var evaluator = new Evaluation(new SurfaceData(new()), new("/"), Catalog, Registry());
        if (error != null)
        {
            var failure = Record.Exception(() => evaluator.Resolve(call));
            Assert.IsType<FormatException>(failure);
            Assert.True(error == "ExpressionError", name); // The category the catalog harness maps FormatException to.
            return;
        }
        var result = evaluator.Resolve(call);
        var expected = expect == "true";
        Assert.True(result!.GetValueKind() == (expected ? JsonValueKind.True : JsonValueKind.False), name);
        Assert.True(result.GetValue<bool>() == expected, name);
    }

    [Fact]
    public void AllFalseIsFalseAndOneTrueIsTrue()
    {
        AssertFalse(Resolve(new JsonObject { ["values"] = new JsonArray(false, false) }));
        AssertTrue(Resolve(new JsonObject { ["values"] = new JsonArray(false, true) }));
        AssertTrue(Resolve(new JsonObject { ["values"] = new JsonArray(true, true) }));
    }

    [Fact]
    public void BoundariesTwoAndManyValues()
    {
        AssertTrue(Resolve(new JsonObject { ["values"] = new JsonArray(true, false) }));
        AssertFalse(Resolve(new JsonObject { ["values"] = new JsonArray(false, false, false, false, false, false, false, false, false, false) }));
        AssertTrue(Resolve(new JsonObject { ["values"] = new JsonArray(false, false, false, false, true, false, false, false, false, false) }));
    }

    [Fact]
    public void TruthinessCoercionFollowsDynamicBooleanRules()
    {
        // Pinned: 0 and non-"true" strings coerce to false.
        AssertFalse(Resolve(new JsonObject { ["values"] = new JsonArray(0, "yes") }));
        // Exact "true" strings coerce to true, case-insensitively.
        AssertTrue(Resolve(new JsonObject { ["values"] = new JsonArray("true", false) }));
        AssertTrue(Resolve(new JsonObject { ["values"] = new JsonArray("TRUE", false) }));
        // Nonzero numbers coerce to true; the empty string does not.
        AssertTrue(Resolve(new JsonObject { ["values"] = new JsonArray(2, false) }));
        AssertTrue(Resolve(new JsonObject { ["values"] = new JsonArray(-1, false) }));
        AssertFalse(Resolve(new JsonObject { ["values"] = new JsonArray("", false) }));
    }

    [Fact]
    public void CoercionIsCultureInvariant()
    {
        // A Turkish locale must not change boolean string coercion.
        var functions = Registry("tr-TR");
        AssertTrue(Resolve(new JsonObject { ["values"] = new JsonArray("TRUE", "truE", false) }, functions: functions));
        AssertFalse(Resolve(new JsonObject { ["values"] = new JsonArray("no", "x") }, functions: functions));
    }

    [Fact]
    public void NullAndObjectCoercionFollowsDynamicBooleanRules()
    {
        // Pinned: null and non-ValidationResult objects coerce to false.
        AssertFalse(Resolve(new JsonObject { ["values"] = new JsonArray(null, new JsonObject()) }));
        // A ValidationResult-like object coerces through its boolean .valid member only.
        AssertTrue(Resolve(new JsonObject { ["values"] = new JsonArray(new JsonObject { ["valid"] = true }, new JsonObject { ["valid"] = false }) }));
        // Pinned: a non-boolean .valid member reads as false.
        AssertFalse(Resolve(new JsonObject { ["values"] = new JsonArray(new JsonObject { ["valid"] = "yes" }, false) }));
        AssertFalse(Resolve(new JsonObject { ["values"] = new JsonArray(new JsonObject { ["valid"] = 1 }, false) }));
        // Arrays and validation metadata without a boolean .valid are not operands.
        AssertFalse(Resolve(new JsonObject { ["values"] = new JsonArray(new JsonArray(false), new JsonObject { ["code"] = "X" }) }));
    }

    [Fact]
    public void FewerThanTwoValuesIsAnExpressionError()
    {
        // Pinned: values with a single element fail even though each element coerces to false.
        var failure = Record.Exception(() => Resolve(new JsonObject { ["values"] = new JsonArray(false) }));
        Assert.IsType<FormatException>(failure);
        // A non-array values argument fails at the DynamicBoolean declaration.
        Assert.IsType<FormatException>(Record.Exception(() => Resolve(new JsonObject { ["values"] = true })));
        // A missing required values argument fails in the handler.
        Assert.IsType<FormatException>(Record.Exception(() => Resolve(new JsonObject())));
    }

    [Fact]
    public void NestedCallsAndBindingsCoerceOperands()
    {
        // The or portion of the mixed validation-result coercion case: a sibling email
        // substitute returns failing and passing ValidationResult objects, and a bound
        // model value participates. The subject stays or.
        var functions = Registry();
        functions.Register(Catalog, "email", (_, args) =>
            new JsonObject { ["valid"] = args["value"]!.GetValue<string>().Contains('@') });
        using var model = new SurfaceData(new JsonObject
        {
            ["email"] = "invalid-email",
            ["allowOverride"] = true,
        });
        var call = JsonNode.Parse("""
            {"@call":"or","args":{"values":[{"@call":"email","args":{"value":{"@path":"/email"}}},{"@path":"/allowOverride"}]}}
            """);
        var evaluator = new Evaluation(model, new("/"), Catalog, functions);
        AssertTrue(evaluator.Resolve(call)); // Failing email result or a true binding.

        using (model.Watch("/allowOverride", () => { }))
        {
            Assert.True(model.Write("/allowOverride", false));
            AssertFalse(new Evaluation(model, new("/"), Catalog, functions).Resolve(call));
            Assert.True(model.Write("/email", "ada@example.com"));
            AssertTrue(new Evaluation(model, new("/"), Catalog, functions).Resolve(call));
        }
    }

    [Fact]
    public void ReactiveReevaluationTracksOperandChanges()
    {
        using var model = new SurfaceData(new JsonObject { ["a"] = false, ["b"] = false });
        var functions = Registry();
        var call = JsonNode.Parse("""{"@call":"or","args":{"values":[{"@path":"/a"},{"@path":"/b"}]}}""");
        var evaluator = new Evaluation(model, new("/"), Catalog, functions);
        AssertFalse(evaluator.Resolve(call));
        Assert.Equivalent(new[] { "/a", "/b" }, evaluator.Dependencies);

        using (model.Watch("/b", () => { }))
        {
            Assert.True(model.Write("/b", true));
            AssertTrue(new Evaluation(model, new("/"), Catalog, functions).Resolve(call));
            Assert.True(model.Write("/b", false));
            AssertFalse(new Evaluation(model, new("/"), Catalog, functions).Resolve(call));
        }
        // The lease ends with the watch; later writes are accepted but no longer notify.
        Assert.Equal(0, model.SubscriptionCount);
        Assert.True(model.Write("/a", true));
    }
}