// Test-only extension: dotnet test Tests/Contract.Tests -c Release --filter "FullyQualifiedName~lengthTests."
// Subject: Expressions/Functions/length.cs. Pinned cases come from
// inputs/conformance/core/functions.yaml and inputs/conformance/core/validation_result.yaml.
using System.Globalization;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Expressions;
using Xunit;

public sealed class lengthTests
{
    private static PureFunctions Registry(CultureInfo? culture = null) =>
        new(new(culture ?? CultureInfo.InvariantCulture, TimeZoneInfo.Utc, TimeProvider.System));

    private static JsonNode? Resolve(PureFunctions functions, JsonObject args, JsonObject? seed = null)
    {
        using var model = new SurfaceData(seed ?? new JsonObject());
        return new Evaluation(model, new("/"), PureFunctions.Basic, functions).Resolve(
            new JsonObject { ["@call"] = LengthFunction.Name, ["args"] = args.DeepClone().AsObject() });
    }

    private static JsonNode? ResolveLength(JsonObject args, JsonObject? seed = null, CultureInfo? culture = null)
    {
        var functions = Registry(culture);
        LengthFunction.Register(functions);
        return Resolve(functions, args, seed);
    }

    // The pinned 1.0 shape is one ValidationResult object, never a bare boolean.
    private static void AssertResult(JsonNode? result, bool expected, string? message = null) =>
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["valid"] = expected }, result),
            message ?? "Unexpected length validation result.");

    // An empty seed string means the case has no data model.
    private static object[] Row(string caseId, string seed, string args, bool valid) =>
        [caseId, seed, args, valid];

    // Pinned rows keep the upstream case IDs so each isolated result maps to one case.
    public static IEnumerable<object[]> PinnedFunctionsCases()
    {
        // conformance/core/functions.yaml, scalar calls without a protocolVersion.
        yield return Row("test_evaluate_function_length_string_valid", "", """{"value":"hello","min":3,"max":10}""", true);
        yield return Row("test_evaluate_function_length_string_too_short", "", """{"value":"hi","min":3}""", false);
        yield return Row("test_evaluate_function_length_string_too_long", "", """{"value":"hello world","max":5}""", false);
        yield return Row("test_evaluate_function_length_array_count_valid", "", """{"value":["a","b","c"],"min":2,"max":4}""", true);
        yield return Row("test_evaluate_function_length_array_count_too_short", "", """{"value":["a"],"min":2}""", false);
        // conformance/core/functions.yaml, v1.0 ChoicePicker-style bindings and literal arrays.
        yield return Row("test_evaluate_function_v10_length_array_binding_valid", """{"form":{"choices":["A","B"]}}""", """{"value":{"@path":"/form/choices"},"min":2,"max":3}""", true);
        yield return Row("test_evaluate_function_v10_length_array_binding_empty", """{"form":{"choices":[]}}""", """{"value":{"@path":"/form/choices"},"min":2,"max":3}""", false);
        yield return Row("test_evaluate_function_v10_length_array_binding_too_short", """{"form":{"choices":["A"]}}""", """{"value":{"@path":"/form/choices"},"min":2,"max":3}""", false);
        yield return Row("test_evaluate_function_v10_length_array_binding_too_long", """{"form":{"choices":["A","B","C","D"]}}""", """{"value":{"@path":"/form/choices"},"min":2,"max":3}""", false);
        yield return Row("test_evaluate_function_v10_length_literal_array_valid", "", """{"value":["A","B"],"min":2,"max":3}""", true);
    }

    [Theory]
    [MemberData(nameof(PinnedFunctionsCases))]
    public void PinnedCases(string caseId, string seed, string args, bool valid) =>
        AssertResult(ResolveLength(JsonNode.Parse(args)!.AsObject(),
            seed.Length == 0 ? null : JsonNode.Parse(seed)!.AsObject()), valid, caseId);

    // conformance/core/validation_result.yaml: the length rule of the ordered multi-rule case.
    // Rule order, warning severity and blocking belong to the frozen CheckState layer and the
    // email card; only the length condition and its CheckRule conversion are proved here.
    [Fact]
    public void OrderedRuleCaseLengthConditionIsInvalidWithFallbackMessage()
    {
        using var model = new SurfaceData(JsonNode.Parse("""{"email":"bad"}""")!.AsObject());
        var functions = Registry();
        LengthFunction.Register(functions);
        var evaluator = new Evaluation(model, new("/"), PureFunctions.Basic, functions);
        var result = evaluator.Resolve(
            JsonNode.Parse("""{"@call":"length","args":{"value":{"@path":"/email"},"min":10}}"""));
        AssertResult(result, false, "test_validation_result_multiple_rules_preserve_order");
        Assert.Equal("/email", Assert.Single(evaluator.Dependencies));
        var check = ValidationResult.From(result, "Email must be at least 10 characters.");
        Assert.False(check.Valid);
        Assert.Equal("error", check.Severity);
        Assert.Equal("Email must be at least 10 characters.", check.Message);
    }

    // Private fixture read from the test output directory, never from the checkout.
    public static IEnumerable<object[]> PrivateFixtureCases()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "length", "cases.json");
        foreach (var row in JsonNode.Parse(File.ReadAllText(path))!.AsArray())
        {
            var test = row!.AsObject();
            yield return [test["name"]!.GetValue<string>(), test["args"]!.DeepClone().AsObject(), test["expect"]!.GetValue<bool>()];
        }
    }

    [Theory]
    [MemberData(nameof(PrivateFixtureCases))]
    public void PrivateFixtureBoundaryAndUnicodeCases(string name, JsonObject args, bool expect) =>
        AssertResult(ResolveLength(args), expect, name);

    [Theory]
    [InlineData("""{"value":"ab","min":"3"}""")]
    [InlineData("""{"value":"ab","min":-1}""")]
    [InlineData("""{"value":"ab","max":1.5}""")]
    [InlineData("""{"value":"ab","min":true}""")]
    [InlineData("""{"value":"ab","max":"10"}""")]
    public void MalformedBoundsFailClosedWithAFixedMessage(string argsJson)
    {
        var error = Assert.Throws<FormatException>(() => ResolveLength(JsonNode.Parse(argsJson)!.AsObject()));
        Assert.Equal("Length bounds must be non-negative integers.", error.Message);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"value":null,"max":10}""")]
    [InlineData("""{"value":42,"min":0,"max":100}""")]
    [InlineData("""{"value":true,"min":0}""")]
    public void MissingOrUnmeasurableValuesAreInvalid(string argsJson) =>
        AssertResult(ResolveLength(JsonNode.Parse(argsJson)!.AsObject()), false);

    // A bound validation object reaches the handler as data. length declares no
    // DynamicBoolean arguments, so nothing coerces it to a boolean.
    [Fact]
    public void BoundValidationObjectIsNotCoercedAndLeavesTheModelUnchanged()
    {
        using var model = new SurfaceData(JsonNode.Parse("""{"check":{"valid":true,"code":"KEEP"}}""")!.AsObject());
        var functions = Registry();
        LengthFunction.Register(functions);
        AssertResult(Resolve(functions,
            JsonNode.Parse("""{"value":{"@path":"/check"},"max":10}""")!.AsObject()), false);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"valid":true,"code":"KEEP"}"""), model.Read("/check")));
    }

    // The value may be a nested FunctionCall result (catalog oneOf branch).
    [Fact]
    public void NestedFunctionCallResultFeedsLength()
    {
        var functions = Registry();
        LengthFunction.Register(functions);
        functions.Register(PureFunctions.Basic, "probeList", (_, _) => new JsonArray("x", "y", "z"));
        AssertResult(Resolve(functions,
            JsonNode.Parse("""{"value":{"@call":"probeList","args":{}},"min":3,"max":3}""")!.AsObject()), true);
    }

    [Fact]
    public void BoundStringReevaluatesOnEveryWrite()
    {
        using var model = new SurfaceData(new JsonObject { ["name"] = "hi" });
        var functions = Registry();
        LengthFunction.Register(functions);
        var call = JsonNode.Parse("""{"@call":"length","args":{"value":{"@path":"/name"},"min":3,"max":5}}""")!;
        var evaluator = new Evaluation(model, new("/"), PureFunctions.Basic, functions);
        AssertResult(evaluator.Resolve(call), false);
        Assert.Equal("/name", Assert.Single(evaluator.Dependencies));
        using (model.Watch(Assert.Single(evaluator.Dependencies), () =>
            AssertResult(new Evaluation(model, new("/"), PureFunctions.Basic, functions).Resolve(call), true)))
        {
            Assert.True(model.Write("/name", "hello"));
        }
        using (model.Watch(Assert.Single(evaluator.Dependencies), () =>
            AssertResult(new Evaluation(model, new("/"), PureFunctions.Basic, functions).Resolve(call), false)))
        {
            Assert.True(model.Write("/name", "hello world"));
        }
    }

    [Fact]
    public void BoundArrayReevaluatesAsElementsChange()
    {
        using var model = new SurfaceData(JsonNode.Parse("""{"form":{"choices":["A","B"]}}""")!.AsObject());
        var functions = Registry();
        LengthFunction.Register(functions);
        var call = JsonNode.Parse("""{"@call":"length","args":{"value":{"@path":"/form/choices"},"min":2,"max":3}}""")!;
        var evaluator = new Evaluation(model, new("/"), PureFunctions.Basic, functions);
        AssertResult(evaluator.Resolve(call), true);
        Assert.Equal("/form/choices", Assert.Single(evaluator.Dependencies));
        using (model.Watch(Assert.Single(evaluator.Dependencies), () =>
            AssertResult(new Evaluation(model, new("/"), PureFunctions.Basic, functions).Resolve(call), false)))
        {
            Assert.True(model.Write("/form/choices", new JsonArray("A", "B", "C", "D")));
        }
        AssertResult(new Evaluation(model, new("/"), PureFunctions.Basic, functions).Resolve(call), false);
        Assert.True(model.Write("/form/choices", new JsonArray()));
        AssertResult(new Evaluation(model, new("/"), PureFunctions.Basic, functions).Resolve(call), false);
    }

    // Length never consults the injected locale, so cultures cannot change the result.
    [Fact]
    public void LengthIsLocaleIndependent()
    {
        var args = JsonNode.Parse("""{"value":"stra\u00dfe","min":6,"max":6}""")!.AsObject();
        AssertResult(ResolveLength(args, culture: CultureInfo.InvariantCulture), true);
        var turkish = CultureInfo.GetCultureInfo("tr-TR");
        AssertResult(ResolveLength(args, culture: turkish), true);
        foreach (var (text, scalars) in new[] { ("😀", 1), ("e\u0301", 2), ("👩‍💻", 3) })
        {
            var bounds = new JsonObject { ["value"] = text, ["min"] = scalars, ["max"] = scalars };
            AssertResult(ResolveLength(bounds, culture: turkish), true);
            AssertResult(ResolveLength(new() { ["value"] = text, ["max"] = 1 }), scalars == 1);
        }
    }
}