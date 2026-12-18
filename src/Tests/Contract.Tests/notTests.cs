// Isolated card tests for the not function. Run with:
// dotnet test Tests/Contract.Tests -c Release --filter "FullyQualifiedName~notTests."
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Expressions;
using Xunit;

public sealed class notTests
{
    private const string Basic = PureFunctions.Basic;

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }

    // Isolated registry only: never the production table. The subject is NotFunction.Invoke.
    private static PureFunctions Registry(CultureInfo? culture = null)
    {
        var functions = new PureFunctions(new(culture ?? CultureInfo.InvariantCulture, TimeZoneInfo.Utc, new Clock()));
        NotFunction.Register(functions);
        return functions;
    }

    private static JsonNode? Resolve(PureFunctions functions, JsonNode call, JsonObject? model = null,
        string? catalog = Basic, bool agent = false)
    {
        using var data = new SurfaceData(model ?? new());
        return new Evaluation(data, new("/"), catalog, functions, agent).Resolve(call);
    }

    private static void AssertTyped(JsonNode? result, bool expected, string caseId)
    {
        Assert.NotNull(result);
        Assert.Equal(expected ? JsonValueKind.True : JsonValueKind.False, result!.GetValueKind());
        Assert.True(result.GetValue<bool>() == expected, caseId);
    }

    public static IEnumerable<object[]> PinnedCases()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "not", "pinned_cases.json");
        foreach (var row in JsonNode.Parse(File.ReadAllText(path))!.AsArray())
            yield return [(string)row!["case"]!, row["call"]!.ToJsonString(), (bool)row["expected"]!];
    }

    [Theory]
    [MemberData(nameof(PinnedCases))]
    public void PinnedEvaluateCases(string caseId, string call, bool expected)
    {
        AssertTyped(Resolve(Registry(), JsonNode.Parse(call)!), expected, caseId);
    }

    [Fact]
    public void NestedNotCallsInheritTheTemplateCatalogOnDefaultlessSurfaces()
    {
        var functions = Registry();
        var call = JsonNode.Parse("""
            {"@call":"formatString","catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json",
             "args":{"value":"Count: ${not(value: not(value: true))}"}}
            """)!;
        Assert.Equal("Count: true", (string?)Resolve(functions, call, catalog: null));
        // Without a catalogId or surface default the nested names have no catalog to inherit.
        var bare = JsonNode.Parse("""
            {"@call":"formatString","args":{"value":"Count: ${not(value: not(value: true))}"}}
            """)!;
        Assert.Equal("Function not permitted.", Assert.Throws<FormatException>(() => Resolve(functions, bare, catalog: null)).Message);
    }

    [Fact]
    public void ValidationResultFromANestedCallIsCoercedInNotOperand()
    {
        var functions = Registry();
        functions.Register(Basic, "invalid", (_, _) => new JsonObject { ["valid"] = false });
        functions.Register(Basic, "nonBoolean", (_, _) => new JsonObject { ["valid"] = "true" });
        functions.Register(Basic, "validObject", (_, _) => new JsonObject { ["valid"] = true });
        JsonNode? Not(string name) => Resolve(functions,
            new JsonObject { ["@call"] = "not", ["args"] = new JsonObject { ["value"] = new JsonObject { ["@call"] = name } } });
        AssertTyped(Not("invalid"), true, "invalid");
        AssertTyped(Not("nonBoolean"), true, "nonBoolean");
        AssertTyped(Not("validObject"), false, "validObject");
    }

    [Fact]
    public void ReactiveReevaluationFollowsModelWrites()
    {
        var functions = Registry();
        using var model = new SurfaceData(new JsonObject { ["flag"] = true });
        var call = JsonNode.Parse("""{"@call":"not","args":{"value":{"@path":"/flag"}}}""")!;
        var evaluator = new Evaluation(model, new("/"), Basic, functions);
        AssertTyped(evaluator.Resolve(call), false, "initial");
        Assert.Equal(["/flag"], evaluator.Dependencies);
        using (model.Watch(Assert.Single(evaluator.Dependencies), () =>
            AssertTyped(new Evaluation(model, new("/"), Basic, functions).Resolve(call), true, "rewritten")))
        {
            Assert.True(model.Write("/flag", false));
        }
    }

    [Theory]
    [InlineData("""{"@call":"not","args":{}}""")]
    [InlineData("""{"@call":"not"}""")]
    public void MissingValueIsRejected(string json)
    {
        var error = Assert.Throws<FormatException>(() => Resolve(Registry(), JsonNode.Parse(json)!));
        Assert.Equal("Expected a boolean value.", error.Message);
    }

    [Fact]
    public void RegistrationStaysInItsIsolatedCatalogAndDeniesAgentCalls()
    {
        var functions = Registry();
        var call = JsonNode.Parse("""{"@call":"not","args":{"value":true}}""")!;
        Assert.Equal("Function not permitted.", Assert.Throws<FormatException>(() => Resolve(functions, call, catalog: "other")).Message);
        Assert.IsType<CallBoundary>(Assert.Throws<CallBoundary>(() => Resolve(functions, call, agent: true)));
    }

    [Theory]
    [InlineData("TRUE", false)]
    [InlineData("true", false)]
    [InlineData("", true)]
    [InlineData("hello", true)]
    [InlineData("0", true)]
    [InlineData("truе", true)] // Cyrillic small ie: a near-miss Unicode string must not coerce.
    public void StringOperandsCoerceByFrozenBooleanRulesUnderAnyCulture(string value, bool expected)
    {
        var functions = Registry(CultureInfo.GetCultureInfo("tr-TR"));
        var call = new JsonObject { ["@call"] = "not", ["args"] = new JsonObject { ["value"] = value } };
        AssertTyped(Resolve(functions, call), expected, value);
    }

    [Theory]
    [InlineData(2.0, false)]
    [InlineData(0.0, true)]
    [InlineData(-3.0, false)]
    [InlineData(null, true)]
    public void NumericAndNullOperandsCoerceByFrozenBooleanRules(double? value, bool expected)
    {
        var functions = Registry();
        var args = new JsonObject();
        if (value.HasValue) args["value"] = value.Value;
        else args["value"] = null;
        var call = new JsonObject { ["@call"] = "not", ["args"] = args };
        AssertTyped(Resolve(functions, call), expected, value?.ToString(CultureInfo.InvariantCulture) ?? "null");
    }
}