// Phase 2 card test for the numeric pure function. Run only this card:
// dotnet test Tests/Contract.Tests -c Release --filter "FullyQualifiedName~numericTests."
// The pinned case table is the private fixture Fixtures/numeric/cases.json,
// copied next to AppContext.BaseDirectory. Expected verdicts come from the
// packet cases, never from the handler. Registration stays inside this test's
// own PureFunctions instance; there is no production registration.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Expressions;
using A2UI.WinUI.Expressions.Functions;
using Xunit;

public sealed class numericTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static PureFunctions Registry(CultureInfo? locale = null)
    {
        var functions = new PureFunctions(new(locale ?? CultureInfo.InvariantCulture, TimeZoneInfo.Utc, TimeProvider.System));
        functions.Register(PureFunctions.Basic, "numeric", Numeric.Execute);
        return functions;
    }

    private static JsonNode? Evaluate(JsonObject args, JsonObject? dataModel = null, CultureInfo? locale = null)
    {
        using var model = new SurfaceData(dataModel ?? new JsonObject());
        // Clone so the helper never re-parents a caller-owned node across calls.
        var call = new JsonObject { ["@call"] = "numeric", ["args"] = args.DeepClone() };
        return new Evaluation(model, new("/"), PureFunctions.Basic, Registry(locale)).Resolve(call);
    }

    private static JsonObject Pinned(bool valid) => new() { ["valid"] = valid };

    public static IEnumerable<object[]> PinnedCases()
    {
        var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "numeric", "cases.json")))!.AsArray();
        foreach (var row in fixture)
            yield return [row!["id"]!.GetValue<string>(), row.DeepClone(), row["expect"]!.DeepClone()];
    }

    [Theory]
    [MemberData(nameof(PinnedCases))]
    public void PinnedCasesResolveToThePinnedVerdict(string id, JsonNode row, JsonNode expect)
    {
        using var model = new SurfaceData(row["dataModel"]?.AsObject() ?? new JsonObject());
        var call = new JsonObject { ["@call"] = "numeric", ["args"] = row["args"]!.DeepClone() };
        var result = new Evaluation(model, new("/"), PureFunctions.Basic, Registry()).Resolve(call);
        Assert.NotNull(result);
        if (expect is JsonObject expected)
            Assert.True(JsonNode.DeepEquals(expected, result), $"{id}: {result}");
        else
        {
            // The pre-1.0 cases pin a primitive boolean. The shared validation
            // coercion must carry the same verdict from the typed result, and
            // the typed result keeps the pinned validationResult shape.
            var valid = expect.GetValue<bool>();
            Assert.Equal(valid, ValidationResult.Boolean(result));
            Assert.True(JsonNode.DeepEquals(Pinned(valid), result), $"{id}: {result}");
        }
        Assert.Equal(id, (string?)row["id"]);
        Assert.True(JsonNode.DeepEquals(row["expect"], expect));
        CardInput.Record(output, "numeric", "cases.json", row);
    }

    [Theory]
    [InlineData("""{"value":0,"min":0,"max":100}""", true)]     // exactly at min
    [InlineData("""{"value":100,"min":0,"max":100}""", true)]   // exactly at max
    [InlineData("""{"value":42.5,"min":0,"max":100}""", true)]
    [InlineData("""{"value":-0.0001,"min":0}""", false)]        // just below min
    [InlineData("""{"value":100.0001,"max":100}""", false)]     // just above max
    [InlineData("""{"value":5,"min":10,"max":0}""", false)]     // inverted bounds exclude everything
    [InlineData("""{"value":-5,"min":-10,"max":-1}""", true)]   // negative range
    [InlineData("""{"value":-0.5,"max":-1}""", false)]          // above a negative max
    [InlineData("""{"value":1,"min":0,"max":1e9}""", true)]
    public void BoundsAreInclusiveAndFailClosedJustOutside(string json, bool valid)
    {
        var result = Evaluate(JsonNode.Parse(json)!.AsObject());
        Assert.True(JsonNode.DeepEquals(Pinned(valid), result));
    }

    [Theory]
    [InlineData("""{"value":"42.5","min":0,"max":100}""", true)]
    [InlineData("""{"value":"-5","min":-10,"max":0}""", true)]
    [InlineData("""{"value":"+5","min":0,"max":10}""", true)]
    [InlineData("""{"value":".5","min":0,"max":1}""", true)]
    [InlineData("""{"value":"5.","min":0,"max":10}""", true)]
    [InlineData("""{"value":"1e2","min":0,"max":200}""", true)]
    [InlineData("""{"value":"1E-2","min":0,"max":0.1}""", true)]
    [InlineData("""{"value":" 42.5 ","min":0,"max":100}""", true)] // surrounding whitespace, like the reference parsers
    public void NumericStringsFollowTheInvariantDecimalGrammar(string json, bool valid)
    {
        var result = Evaluate(JsonNode.Parse(json)!.AsObject());
        Assert.True(JsonNode.DeepEquals(Pinned(valid), result));
    }

    [Theory]
    [InlineData("""{"value":"","min":0,"max":10}""")]       // empty is not coerced to 0
    [InlineData("""{"value":"   ","min":0,"max":10}""")]    // whitespace only
    [InlineData("""{"value":"not_a_number"}""")]            // D23: no raise
    [InlineData("""{"value":"abc","min":1,"max":10}""")]
    [InlineData("""{"value":"Infinity","min":0}""")]
    [InlineData("""{"value":"-Infinity","max":0}""")]
    [InlineData("""{"value":"NaN","min":0}""")]
    [InlineData("""{"value":"0x10","min":0,"max":100}""")]
    [InlineData("""{"value":"1_000","min":0,"max":2000}""")]
    [InlineData("""{"value":"1,000","min":0,"max":2000}""")]
    [InlineData("""{"value":"42.5.5","min":0}""")]
    [InlineData("""{"value":"--5","min":0}""")]
    [InlineData("""{"value":"\u0661\u0662\u0663","min":0}""")] // Arabic-Indic digits are not invariant syntax
    [InlineData("""{"value":"\uFF14\uFF12","min":0}""")]       // fullwidth digits
    [InlineData("""{"value":"4\u0662","min":0}""")]
    public void UnparseableStringsFailClosedWithoutRaising(string json)
    {
        var result = Evaluate(JsonNode.Parse(json)!.AsObject());
        Assert.True(JsonNode.DeepEquals(Pinned(false), result));
    }

    [Theory]
    [InlineData(JsonValueKind.True)]
    [InlineData(JsonValueKind.False)]
    [InlineData(JsonValueKind.Null)]
    [InlineData(JsonValueKind.Object)]
    [InlineData(JsonValueKind.Array)]
    public void WrongTypedValuesFailClosed(JsonValueKind kind)
    {
        JsonNode? value = kind switch
        {
            JsonValueKind.True => JsonValue.Create(true),
            JsonValueKind.False => JsonValue.Create(false),
            JsonValueKind.Null => null,
            JsonValueKind.Object => new JsonObject { ["valid"] = true },
            _ => new JsonArray(JsonValue.Create(1)),
        };
        var result = Evaluate(new JsonObject { ["value"] = value, ["min"] = 0, ["max"] = 10 });
        Assert.True(JsonNode.DeepEquals(Pinned(false), result));
    }

    [Fact]
    public void NonFiniteNumbersFailClosed()
    {
        Assert.True(JsonNode.DeepEquals(Pinned(false),
            Evaluate(new JsonObject { ["value"] = JsonValue.Create(double.PositiveInfinity), ["min"] = 0 })));
        Assert.True(JsonNode.DeepEquals(Pinned(false),
            Evaluate(new JsonObject { ["value"] = JsonValue.Create(double.NaN), ["min"] = 0 })));
        Assert.True(JsonNode.DeepEquals(Pinned(true),
            Evaluate(new JsonObject { ["value"] = JsonValue.Create(42.5), ["min"] = 0, ["max"] = 100 })));
    }

    [Fact]
    public void AMissingValueFailsClosed()
    {
        Assert.True(JsonNode.DeepEquals(Pinned(false), Evaluate(new JsonObject { ["min"] = 0, ["max"] = 10 })));
    }

    [Theory]
    [InlineData("""{"value":5,"min":"0","max":10}""")]
    [InlineData("""{"value":5,"min":10,"max":[]}""")]
    [InlineData("""{"value":5,"min":true}""")]
    [InlineData("""{"value":5,"min":0,"max":{"valid":true}}""")]
    public void WrongTypedBoundsFailClosed(string json)
    {
        Assert.True(JsonNode.DeepEquals(Pinned(false), Evaluate(JsonNode.Parse(json)!.AsObject())));
    }

    [Theory]
    [InlineData("fr-FR")]
    [InlineData("de-DE")]
    [InlineData("en-US")]
    [InlineData("ar-SA")]
    public void TheVerdictNeverDependsOnTheInjectedLocale(string name)
    {
        var locale = CultureInfo.GetCultureInfo(name);
        Assert.True(JsonNode.DeepEquals(Pinned(true),
            Evaluate(JsonNode.Parse("""{"value":"42.5","min":0,"max":100}""")!.AsObject(), locale: locale)));
        Assert.True(JsonNode.DeepEquals(Pinned(false),
            Evaluate(JsonNode.Parse("""{"value":"1,5","min":0,"max":100}""")!.AsObject(), locale: locale)));
    }

    [Fact]
    public void ModelChangesReevaluateTheBoundValue()
    {
        using var model = new SurfaceData(new JsonObject { ["travelers"] = "3" });
        var functions = Registry();
        var call = JsonNode.Parse("""{"@call":"numeric","args":{"value":{"@path":"/travelers"},"min":1,"max":10}}""")!;
        var evaluator = new Evaluation(model, new("/"), PureFunctions.Basic, functions);
        Assert.True(JsonNode.DeepEquals(Pinned(true), evaluator.Resolve(call)));
        Assert.True(evaluator.Dependencies.SetEquals(["/travelers"]));
        var observed = new List<bool>();
        using (model.Watch("/travelers", () =>
            observed.Add(ValidationResult.Boolean(new Evaluation(model, new("/"), PureFunctions.Basic, functions).Resolve(call)))))
        {
            Assert.True(model.Write("/travelers", "15"));
            Assert.True(model.Write("/travelers", "abc"));
            Assert.True(model.Write("/travelers", "7"));
        }
        Assert.Equal([false, false, true], observed);
        Assert.True(model.Write("/travelers", "9")); // The lease is disposed; nothing reevaluates.
        Assert.Equal(3, observed.Count);
    }

    [Fact]
    public void DynamicNumberAcceptsANestedCallResultAndRejectsNestedValidationObjects()
    {
        var functions = Registry();
        functions.Register(PureFunctions.Basic, "counter", (_, _) => JsonValue.Create(7));
        functions.Register(PureFunctions.Basic, "flag", (_, _) => JsonNode.Parse("""{"valid":true}"""));
        using var model = new SurfaceData(new JsonObject());
        Assert.True(JsonNode.DeepEquals(Pinned(true), new Evaluation(model, new("/"), PureFunctions.Basic, functions).Resolve(
            JsonNode.Parse("""{"@call":"numeric","args":{"value":{"@call":"counter"},"min":0,"max":10}}"""))));
        Assert.True(JsonNode.DeepEquals(Pinned(false), new Evaluation(model, new("/"), PureFunctions.Basic, functions).Resolve(
            JsonNode.Parse("""{"@call":"numeric","args":{"value":{"@call":"flag"},"min":0,"max":10}}"""))));
    }

    [Fact]
    public void EveryEvaluationReturnsAFreshResultObject()
    {
        var args = JsonNode.Parse("""{"value":42.5,"min":0,"max":100}""")!.AsObject();
        var first = Evaluate(args);
        var second = Evaluate(args);
        Assert.True(JsonNode.DeepEquals(first, second));
        Assert.NotSame(first, second);
    }

    [Fact]
    public void CheckRuleFallsBackToItsMessageWhenTheRangeCheckFails()
    {
        // The numeric side of test_validation_result_boolean_fallback: the typed
        // verdict plus the shared CheckRule coercion. The mounted TextField half
        // belongs to that card and to Phase 3, so this is not whole-case credit.
        var failing = ValidationResult.From(
            Evaluate(JsonNode.Parse("""{"value":15,"min":18}""")!.AsObject()), "Must be 18 or older.");
        Assert.False(failing.Valid);
        Assert.Equal("Must be 18 or older.", failing.Message);
        Assert.Equal("error", failing.Severity);
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""{"valid":false,"severity":"error","message":"Must be 18 or older."}"""), failing.Details));
        var passing = ValidationResult.From(
            Evaluate(JsonNode.Parse("""{"value":20,"min":18}""")!.AsObject()), "Must be 18 or older.");
        Assert.True(passing.Valid);
        Assert.Null(passing.Message);
    }
}