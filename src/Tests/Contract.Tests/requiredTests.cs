// Isolated Phase 2 card test for the Basic 'required' validator. Nothing here
// touches production registration; every case runs in a private PureFunctions
// instance with the injected culture, time zone and clock.
// dotnet test Tests/Contract.Tests -c Release --filter FullyQualifiedName~requiredTests.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Expressions;
using Xunit;

public sealed class requiredTests
{
    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }

    private static PureFunctions Registry(FunctionEnvironment? environment = null)
    {
        var functions = new PureFunctions(environment ?? new(CultureInfo.InvariantCulture, TimeZoneInfo.Utc, new Clock()));
        functions.Register(PureFunctions.Basic, "required", RequiredFunction.Evaluate);
        return functions;
    }

    private static JsonObject Fixture() => JsonNode.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "required", "pinned-cases.json")))!.AsObject();

    private static bool Valid(JsonNode? result)
    {
        var obj = Assert.IsType<JsonObject>(result);
        Assert.Equal(new[] { "valid" }, obj.Select(pair => pair.Key));
        return obj["valid"]!.GetValue<bool>();
    }

    public static IEnumerable<object?[]> PinnedDirectCases()
    {
        foreach (var row in Fixture()["direct"]!.AsArray())
            yield return [(string)row!["case"]!, row["value"]?.DeepClone(), row["expect"]!.GetValue<bool>()];
    }

    [Theory]
    [MemberData(nameof(PinnedDirectCases))]
    public void PinnedDirectCaseReturnsMatchingValidationResult(string caseId, JsonNode? value, bool expect)
    {
        using var model = new SurfaceData(new JsonObject());
        var evaluator = new Evaluation(model, new("/"), PureFunctions.Basic, Registry());
        var result = evaluator.Resolve(new JsonObject
        {
            ["@call"] = "required",
            ["args"] = new JsonObject { ["value"] = value },
        });
        var actual = Valid(result);
        Assert.True(actual == expect, $"{caseId}: required returned {actual}, the pinned suite expects {expect}");
        // The four pinned surface cases read this object through DynamicBoolean coercion.
        Assert.Equal(expect, ValidationResult.Boolean(result));
        Assert.Empty(evaluator.Dependencies);
    }

    [Theory]
    [InlineData("\"\"", false)]
    [InlineData("\" \"", true)]
    [InlineData("\"0\"", true)]
    [InlineData("\"false\"", true)]
    [InlineData("[]", false)]
    [InlineData("[null]", true)]
    [InlineData("[0]", true)]
    [InlineData("[[]]", true)]
    [InlineData("[\"\"]", true)]
    [InlineData("null", false)]
    [InlineData("0", true)]
    [InlineData("-1.5", true)]
    [InlineData("false", true)]
    [InlineData("true", true)]
    [InlineData("{}", true)]
    [InlineData("{\"a\":[]}", true)]
    public void BoundaryValuesStayPresentUnlessTheGuideSaysEmpty(string valueJson, bool expect)
    {
        using var model = new SurfaceData(new JsonObject());
        var evaluator = new Evaluation(model, new("/"), PureFunctions.Basic, Registry());
        var result = evaluator.Resolve(new JsonObject
        {
            ["@call"] = "required",
            ["args"] = new JsonObject { ["value"] = JsonNode.Parse(valueJson) },
        });
        Assert.Equal(expect, Valid(result));
    }

    [Fact]
    public void UnicodeStringsArePresentStrings()
    {
        using var model = new SurfaceData(new JsonObject());
        var functions = Registry();
        bool Present(string value) => Valid(new Evaluation(model, new("/"), PureFunctions.Basic, functions).Resolve(new JsonObject
        {
            ["@call"] = "required",
            ["args"] = new JsonObject { ["value"] = value },
        }));
        Assert.True(Present(char.ConvertFromUtf32(0x1F642))); // an astral emoji is one present string
        Assert.True(Present(char.ConvertFromUtf32(0x200B))); // a zero-width space is present
        Assert.True(Present(char.ConvertFromUtf32(0x0301))); // a lone combining mark is present
        Assert.False(Present(""));
    }

    [Fact]
    public void MissingValueArgumentFailsClosed()
    {
        using var model = new SurfaceData(new JsonObject());
        var functions = Registry();
        JsonNode? Resolve(string json) =>
            new Evaluation(model, new("/"), PureFunctions.Basic, functions).Resolve(JsonNode.Parse(json));
        Assert.Equal("Expected a 'value' argument.",
            Assert.Throws<FormatException>(() => Resolve("""{"@call":"required","args":{}}""")).Message);
        Assert.Throws<FormatException>(() => Resolve("""{"@call":"required"}"""));
    }

    [Fact]
    public void WatchedPathReEvaluatesWithEachChange()
    {
        using var model = new SurfaceData(JsonNode.Parse("""{"email":"a@b.c","phone":""}""")!.AsObject());
        var functions = Registry();
        var call = JsonNode.Parse("""{"@call":"required","args":{"value":{"@path":"/email"}}}""")!;
        bool Resolve() => Valid(new Evaluation(model, new("/"), PureFunctions.Basic, functions).Resolve(call));
        var first = new Evaluation(model, new("/"), PureFunctions.Basic, functions);
        Assert.True(Valid(first.Resolve(call)));
        Assert.Equal(new[] { "/email" }, first.Dependencies);
        var observed = new List<bool>();
        using (model.Watch("/email", () => observed.Add(Resolve())))
        {
            Assert.True(model.Write("/email", ""));
            Assert.True(model.Write("/email", "lin@example.org"));
        }
        Assert.Equal(new List<bool> { false, true }, observed);
        Assert.True(Resolve());
        Assert.True(model.Write("/email", ""));
        Assert.False(Resolve());
        Assert.Equal(0, model.SubscriptionCount);
    }

    [Fact]
    public void PinnedSurfaceCasesCoerceValidationResultsAtDynamicBooleanBoundaries()
    {
        // The named probes stand in for the deferred formatNumber, not and cards.
        // The subject under test is required's typed output at the coercion boundary.
        var received = new List<JsonNode?>();
        var functions = new PureFunctions(new(CultureInfo.InvariantCulture, TimeZoneInfo.Utc, new Clock()));
        functions.Register(PureFunctions.Basic, "required", RequiredFunction.Evaluate);
        functions.Register(PureFunctions.Basic, "groupingProbe", (_, args) =>
        {
            received.Add(args["grouping"]);
            return args["grouping"];
        }, dynamicBooleans: [("grouping", false)]);
        functions.Register(PureFunctions.Basic, "negationProbe", (_, args) =>
        {
            received.Add(args["value"]);
            return !args["value"]!.GetValue<bool>();
        }, dynamicBooleans: [("value", false)]);
        functions.Register(PureFunctions.Basic, "conjunctionProbe", (_, args) =>
        {
            var values = args["values"]!.AsArray();
            received.AddRange(values);
            return values.All(item => item!.GetValue<bool>());
        }, dynamicBooleans: [("values", true)]);
        JsonNode? Resolve(SurfaceData model, JsonNode call) =>
            new Evaluation(model, new("/"), PureFunctions.Basic, functions).Resolve(call);

        var rows = Fixture()["surface"]!.AsArray();
        Assert.Equal(4, rows.Count);

        var falseGrouping = rows[0]!;
        Assert.Equal("test_evaluate_function_v10_validation_result_coerced_in_format_number_grouping", (string)falseGrouping["case"]!);
        using (var model = new SurfaceData(new JsonObject()))
        {
            received.Clear();
            var result = Resolve(model, new JsonObject
            {
                ["@call"] = "groupingProbe",
                ["args"] = new JsonObject { ["grouping"] = falseGrouping["grouping"]!.DeepClone() },
            });
            var seen = Assert.Single(received);
            Assert.Equal(JsonValueKind.False, seen!.GetValueKind());
            Assert.Equal(falseGrouping["coerced"]!.GetValue<bool>(), seen.GetValue<bool>());
            Assert.Equal(JsonValueKind.False, result!.GetValueKind());
        }

        var trueGrouping = rows[1]!;
        Assert.Equal("test_evaluate_function_v10_validation_result_coerced_in_format_number_grouping_valid", (string)trueGrouping["case"]!);
        using (var model = new SurfaceData(new JsonObject()))
        {
            received.Clear();
            var result = Resolve(model, new JsonObject
            {
                ["@call"] = "groupingProbe",
                ["args"] = new JsonObject { ["grouping"] = trueGrouping["grouping"]!.DeepClone() },
            });
            var seen = Assert.Single(received);
            Assert.Equal(JsonValueKind.True, seen!.GetValueKind());
            Assert.Equal(trueGrouping["coerced"]!.GetValue<bool>(), seen.GetValue<bool>());
            Assert.Equal(JsonValueKind.True, result!.GetValueKind());
        }

        var notOperand = rows[2]!;
        Assert.Equal("test_evaluate_function_v10_validation_result_coerced_in_not_operand_on_surface", (string)notOperand["case"]!);
        using (var model = new SurfaceData(new JsonObject()))
        {
            received.Clear();
            var result = Resolve(model, new JsonObject
            {
                ["@call"] = "negationProbe",
                ["args"] = new JsonObject { ["value"] = notOperand["value"]!.DeepClone() },
            });
            var seen = Assert.Single(received);
            Assert.Equal(JsonValueKind.False, seen!.GetValueKind());
            Assert.Equal(notOperand["expect"]!.GetValue<bool>(), result!.GetValue<bool>());
        }

        var andOperands = rows[3]!;
        Assert.Equal("test_evaluate_function_v10_validation_result_coerced_in_and_operands_on_surface", (string)andOperands["case"]!);
        using (var model = new SurfaceData(andOperands["dataModel"]!.AsObject()))
        {
            received.Clear();
            var result = Resolve(model, new JsonObject
            {
                ["@call"] = "conjunctionProbe",
                ["args"] = new JsonObject { ["values"] = andOperands["values"]!.DeepClone() },
            });
            Assert.Equal(new[] { true, false }, received.Select(item => item!.GetValue<bool>()));
            Assert.Equal(andOperands["expect"]!.GetValue<bool>(), result!.GetValue<bool>());
        }
    }

    [Fact]
    public void ResultDoesNotDependOnInjectedEnvironment()
    {
        FunctionEnvironment? captured = null;
        var french = new FunctionEnvironment(CultureInfo.GetCultureInfo("fr-FR"),
            TimeZoneInfo.CreateCustomTimeZone("card-zone", TimeSpan.FromHours(5.5), "Card Zone", "Card Zone"), new Clock());
        var functions = new PureFunctions(french);
        functions.Register(PureFunctions.Basic, "required", (env, args) =>
        {
            captured = env;
            return RequiredFunction.Evaluate(env, args);
        });
        using var model = new SurfaceData(new JsonObject());
        JsonNode? Resolve(JsonNode call) => new Evaluation(model, new("/"), PureFunctions.Basic, functions).Resolve(call);
        var empty = Resolve(JsonNode.Parse("""{"@call":"required","args":{"value":""}}""")!);
        var hello = Resolve(JsonNode.Parse("""{"@call":"required","args":{"value":"hello"}}""")!);
        Assert.Same(french, captured);
        Assert.Equal("fr-FR", captured!.Locale.Name);
        Assert.Equal(TimeSpan.FromHours(5.5), captured.TimeZone.BaseUtcOffset);
        Assert.Equal(DateTimeOffset.UnixEpoch, captured.Clock.GetUtcNow());
        Assert.False(Valid(empty));
        Assert.True(Valid(hello));
        // The same pinned inputs resolve identically under a different injected environment.
        var other = Registry();
        using var plain = new SurfaceData(new JsonObject());
        Assert.True(JsonNode.DeepEquals(empty,
            new Evaluation(plain, new("/"), PureFunctions.Basic, other).Resolve(JsonNode.Parse("""{"@call":"required","args":{"value":""}}"""))));
        Assert.True(JsonNode.DeepEquals(hello,
            new Evaluation(plain, new("/"), PureFunctions.Basic, other).Resolve(JsonNode.Parse("""{"@call":"required","args":{"value":"hello"}}"""))));
    }
}
