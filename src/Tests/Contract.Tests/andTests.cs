// Isolated card tests for the 'and' pure function. Run with:
// dotnet test Tests/Contract.Tests -c Release --filter "FullyQualifiedName~andTests."
// Only the frozen PureFunctions/Evaluation seams are used, in a private registry.
// The mixed upstream cases (test_function_logical_and_or_not,
// test_validation_result_coercion_in_logical_and_or_not and
// test_evaluate_function_v10_validation_result_coerced_in_and_operands_on_surface)
// are proven here only for their 'and' subject with named sibling substitutes.
// Whole-case credit stays with Phase 3 integration.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Expressions;
using Xunit;

public sealed class andTests
{
    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }

    private static PureFunctions Registry()
    {
        var functions = new PureFunctions(new(CultureInfo.GetCultureInfo("fr-FR"), TimeZoneInfo.Utc, new Clock()));
        functions.Register(PureFunctions.Basic, AndFunction.Name, AndFunction.Evaluate,
            dynamicBooleans: [("values", true)]);
        return functions;
    }

    private static JsonNode? Resolve(JsonObject call, SurfaceData data) =>
        new Evaluation(data, new("/"), PureFunctions.Basic, Registry()).Resolve(call);

    private static JsonObject Call(string values) => JsonNode.Parse(
        """{"@call":"and","args":{"values":""" + values + """}}""")!.AsObject();

    private static JsonObject Fixture(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "and", name)))!.AsObject();

    // test_evaluate_function_and_all_true
    [Fact]
    public void AllTrueReturnsTrue()
    {
        var result = Resolve(Call("[true,true]"), new SurfaceData(new()));
        Assert.Equal(JsonValueKind.True, result!.GetValueKind());
        Assert.True(result.GetValue<bool>());
    }

    // test_evaluate_function_and_one_false
    [Fact]
    public void OneFalseReturnsFalse()
    {
        Assert.False(Resolve(Call("[true,false]"), new SurfaceData(new()))!.GetValue<bool>());
        Assert.False(Resolve(Call("[false,true]"), new SurfaceData(new()))!.GetValue<bool>());
    }

    // test_evaluate_function_and_truthiness_coercion_true: non-"true" strings coerce to false.
    [Fact]
    public void NonTrueStringCoercesFalse()
    {
        Assert.False(Resolve(Call("""[1,"non-empty"]"""), new SurfaceData(new()))!.GetValue<bool>());
    }

    // test_evaluate_function_and_coercion_string_true: case-insensitive "true" and non-zero numbers.
    [Fact]
    public void CaseInsensitiveTrueStringAndNonZeroNumberCoerceTrue()
    {
        Assert.True(Resolve(Call("""["TRUE",2]"""), new SurfaceData(new()))!.GetValue<bool>());
        Assert.True(Resolve(Call("""["true","TrUe",0.5,-1]"""), new SurfaceData(new()))!.GetValue<bool>());
        // Boundaries: zero is false, an empty-ish non-"true" string is false.
        Assert.False(Resolve(Call("[0,true]"), new SurfaceData(new()))!.GetValue<bool>());
    }

    // test_evaluate_function_and_truthiness_coercion_false: empty string coerces to false.
    [Fact]
    public void EmptyStringCoercesFalse()
    {
        Assert.False(Resolve(Call("""[1,""]"""), new SurfaceData(new()))!.GetValue<bool>());
    }

    // test_evaluate_function_and_fewer_than_two_values_error and invalid shapes.
    [Fact]
    public void FewerThanTwoValuesThrows()
    {
        Assert.Throws<FormatException>(() => Resolve(Call("[true]"), new SurfaceData(new())));
        Assert.Throws<FormatException>(() => Resolve(Call("[]"), new SurfaceData(new())));
    }

    [Fact]
    public void MissingOrNonArrayValuesThrows()
    {
        var missing = JsonNode.Parse("""{"@call":"and","args":{}}""")!.AsObject();
        Assert.Throws<FormatException>(() => Resolve(missing, new SurfaceData(new())));
        Assert.Throws<FormatException>(() => Resolve(Call("true"), new SurfaceData(new())));
        Assert.Throws<FormatException>(() => Resolve(Call("null"), new SurfaceData(new())));
    }

    // test_evaluate_function_and_validation_result_operands
    [Fact]
    public void ValidationResultOperandsReadByValidity()
    {
        var failing = JsonNode.Parse("""[{"valid":true},{"valid":false,"message":"Required","code":"required"}]""")!;
        Assert.False(Resolve(JsonNode.Parse("""{"@call":"and","args":{"values":""" + failing.ToJsonString() + """}}""")!.AsObject(),
            new SurfaceData(new()))!.GetValue<bool>());
        var passing = JsonNode.Parse("""{"@call":"and","args":{"values":[{"valid":true},{"valid":true}]}}""")!.AsObject();
        Assert.True(Resolve(passing, new SurfaceData(new()))!.GetValue<bool>());
    }

    // test_evaluate_function_and_non_boolean_valid_operand
    [Fact]
    public void NonBooleanValidMemberCoercesFalse()
    {
        var call = JsonNode.Parse("""{"@call":"and","args":{"values":[{"valid":"true"},true]}}""")!.AsObject();
        Assert.False(Resolve(call, new SurfaceData(new()))!.GetValue<bool>());
        // null and objects without a boolean valid member are false.
        Assert.False(Resolve(Call("[null,{}]"), new SurfaceData(new()))!.GetValue<bool>());
    }

    // test_evaluate_function_v10_validation_result_coerced_in_and_operands_on_surface.
    // 'required' is a sibling substitute returning ValidationResult-shaped objects;
    // the subject 'and' runs for real over the fixture's nested calls.
    [Fact]
    public void NestedValidationOperandsOnSurfaceUseValidityAndReevaluate()
    {
        var fixture = Fixture("surface.json");
        using var model = new SurfaceData(fixture["dataModel"]!.AsObject());
        var functions = Registry();
        functions.Register(PureFunctions.Basic, "required", (_, args) => new JsonObject
        {
            ["valid"] = args["value"] is JsonValue text && text.TryGetValue<string>(out var s) && s.Length != 0,
        });
        JsonNode? Evaluate() => new Evaluation(model, new("/"), PureFunctions.Basic, functions)
            .Resolve(fixture["call"]!.DeepClone().AsObject());

        var evaluator = new Evaluation(model, new("/"), PureFunctions.Basic, functions);
        var first = evaluator.Resolve(fixture["call"]!.DeepClone().AsObject());
        Assert.False(first!.GetValue<bool>());
        Assert.Equal(["/email", "/phone"], evaluator.Dependencies.OrderBy(k => k, StringComparer.Ordinal));

        // Reactive reevaluation: fill the failing operand, the conjunction flips.
        using (model.Watch("/phone", () =>
                   Assert.True(new Evaluation(model, new("/"), PureFunctions.Basic, functions)
                       .Resolve(fixture["call"]!.DeepClone().AsObject())!.GetValue<bool>())))
        {
            Assert.True(model.Write("/phone", "555-0100"));
        }
        Assert.True(Evaluate()!.GetValue<bool>());
        // Clearing it again returns to false.
        Assert.True(model.Write("/phone", ""));
        Assert.False(Evaluate()!.GetValue<bool>());
    }

    // test_function_logical_and_or_not, isolated to the 'and' subject:
    // values [true,false] render as "false" for the and text binding.
    [Fact]
    public void LogicalCaseAndOperandIsFalse()
    {
        var result = Resolve(Call("[true,false]"), new SurfaceData(new()));
        Assert.Equal(JsonValueKind.False, result!.GetValueKind());
        Assert.Equal("false", Evaluation.Display(result));
    }

    // test_validation_result_coercion_in_logical_and_or_not, isolated to the
    // and_field check: email(...) is a sibling substitute returning a
    // ValidationResult object; /allowOverride is a plain DynamicBoolean binding.
    [Fact]
    public void ValidationCoercionInLogicalCheckFollowsEmailThenOverride()
    {
        var fixture = Fixture("check.json");
        using var model = new SurfaceData(fixture["dataModel"]!.AsObject());
        var functions = Registry();
        functions.Register(PureFunctions.Basic, "email", (_, args) => new JsonObject
        {
            ["valid"] = args["value"] is JsonValue text
                && text.TryGetValue<string>(out var s)
                && s.Contains('@') && s.Contains('.'),
        });
        JsonNode? Evaluate() => new Evaluation(model, new("/"), PureFunctions.Basic, functions)
            .Resolve(fixture["check"]!.DeepClone().AsObject());

        // invalid-email + allowOverride -> false despite the true operand.
        Assert.False(Evaluate()!.GetValue<bool>());
        Assert.True(model.Write("/email", "user@example.com"));
        Assert.True(Evaluate()!.GetValue<bool>());
        // A valid email with the override removed is false again.
        Assert.True(model.Write("/allowOverride", false));
        Assert.False(Evaluate()!.GetValue<bool>());
    }

    // DynamicBoolean coercion is culture-invariant under the injected fr-FR locale,
    // and Unicode strings that are not "true" coerce to false.
    [Fact]
    public void CoercionIsCultureInvariantAndUnicodeSafe()
    {
        Assert.True(Resolve(Call("""["TRUE",2]"""), new SurfaceData(new()))!.GetValue<bool>());
        Assert.False(Resolve(Call("""["TRÜE",true]"""), new SurfaceData(new()))!.GetValue<bool>());
        Assert.False(Resolve(Call("""["true ",true]"""), new SurfaceData(new()))!.GetValue<bool>());
    }

    // Boundaries: many operands, false anywhere, true only when all are true.
    [Fact]
    public void ManyOperandsConjoin()
    {
        var allTrue = string.Join(",", Enumerable.Repeat("true", 64));
        Assert.True(Resolve(Call("[" + allTrue + "]"), new SurfaceData(new()))!.GetValue<bool>());
        var oneFalse = string.Join(",", Enumerable.Repeat("true", 63)) + ",false";
        Assert.False(Resolve(Call("[" + oneFalse + "]"), new SurfaceData(new()))!.GetValue<bool>());
    }

    // Reactive reevaluation over plain bound operands.
    [Fact]
    public void BoundOperandsReevaluateOnModelWrite()
    {
        using var model = new SurfaceData(new JsonObject { ["a"] = true, ["b"] = true });
        var call = JsonNode.Parse(
            """{"@call":"and","args":{"values":[{"@path":"/a"},{"@path":"/b"}]}}""")!.AsObject();
        JsonNode? Evaluate() => Resolve(call, model);
        Assert.True(Evaluate()!.GetValue<bool>());
        using (model.Watch("/b", () =>
                   Assert.False(Evaluate()!.GetValue<bool>())))
        {
            Assert.True(model.Write("/b", false));
        }
        Assert.True(model.Write("/a", false));
        Assert.False(Evaluate()!.GetValue<bool>());
        Assert.True(model.Write("/a", true));
        Assert.True(model.Write("/b", true));
        Assert.True(Evaluate()!.GetValue<bool>());
    }
}