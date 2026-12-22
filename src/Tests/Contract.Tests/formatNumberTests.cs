// Phase 2 card tests for formatNumber. Run with:
// dotnet test Tests/Contract.Tests -c Release --filter "FullyQualifiedName~formatNumberTests."
// The subject is registered only in this private PureFunctions registry. Sibling
// functions (required, pluralize, not) are substituted by named test doubles that
// mirror their pinned contracts, never by the subject.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Expressions;
using Xunit;

public sealed class formatNumberTests
{
    private const string Basic = PureFunctions.Basic;

    private static PureFunctions Functions(CultureInfo? locale = null)
    {
        var functions = new PureFunctions(new(locale ?? CultureInfo.GetCultureInfo("en-US"), TimeZoneInfo.Utc, TimeProvider.System));
        // The DynamicBoolean declaration coerces a resolved validation object into
        // the boolean the handler receives. Omitted arguments stay absent.
        functions.Register(Basic, "formatNumber", FormatNumber.Handle, dynamicBooleans: [("grouping", false)]);
        return functions;
    }

    private static string? Resolve(PureFunctions functions, JsonNode? call, SurfaceData model) =>
        (string?)new Evaluation(model, new("/"), Basic, functions).Resolve(call);

    // Pinned pure cases from inputs/conformance/core/functions.yaml, transcribed
    // into the private fixture and read from AppContext.BaseDirectory.
    public static IEnumerable<object[]> PinnedCaseRows()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "formatNumber", "cases.json")));
        var locale = document.RootElement.GetProperty("locale").GetString()!;
        foreach (var row in document.RootElement.GetProperty("cases").EnumerateArray())
            yield return [locale, row.GetProperty("id").GetString()!, row.GetRawText()];
    }

    [Theory]
    [MemberData(nameof(PinnedCaseRows))]
    public void PinnedCases(string locale, string id, string row)
    {
        var card = JsonNode.Parse(row)!;
        using var model = new SurfaceData(card["model"] as JsonObject);
        var functions = Functions(CultureInfo.GetCultureInfo(locale));
        var call = new JsonObject { ["@call"] = "formatNumber", ["args"] = (JsonObject)card["args"]!.DeepClone() };
        JsonNode? Resolve() => new Evaluation(model, new("/"), Basic, functions).Resolve(call);
        if (card["error"] is not null)
            Assert.Throws<FormatException>(() => Resolve());
        else
        {
            var expect = card["expect"]!.GetValue<string>();
            var result = Resolve();
            var actual = result is JsonValue text && text.TryGetValue<string>(out var value) ? value : result?.ToJsonString();
            Assert.True(string.Equals(expect, actual, StringComparison.Ordinal),
                $"{id}: expected [{expect}] but got [{actual}].");
        }
    }

    [Fact]
    public void BoundValueReformatsOnModelChange()
    {
        using var model = new SurfaceData(JsonNode.Parse("""{"amount":"1234.5"}""")!.AsObject());
        var functions = Functions();
        var call = JsonNode.Parse("""{"@call":"formatNumber","args":{"value":{"@path":"/amount"},"decimals":2}}""")!;
        var evaluator = new Evaluation(model, new("/"), Basic, functions);
        Assert.Equal("1,234.50", (string?)evaluator.Resolve(call));
        using (model.Watch(Assert.Single(evaluator.Dependencies), () =>
            Assert.Equal("9,876.54", (string?)new Evaluation(model, new("/"), Basic, functions).Resolve(call))))
        {
            Assert.True(model.Write("/amount", "9876.543"));
        }
    }

    [Fact]
    public void ValidationResultsCoerceIntoTheGroupingArgument()
    {
        // Pinned: test_evaluate_function_v10_validation_result_coerced_in_format_number_grouping
        // and its _valid counterpart. The required sibling is substituted by its
        // ValidationResult shape, never by the subject.
        var functions = Functions();
        functions.Register(Basic, "required", (_, args) =>
            new JsonObject { ["valid"] = args["value"]!.GetValue<string>().Length > 0 });
        using var model = new SurfaceData(new JsonObject());
        string? Format(JsonNode? grouping) => (string?)new Evaluation(model, new("/"), Basic, functions).Resolve(
            new JsonObject
            {
                ["@call"] = "formatNumber",
                ["args"] = new JsonObject { ["value"] = 1234, ["decimals"] = 0, ["grouping"] = grouping },
            });
        Assert.Equal("1234", Format(JsonNode.Parse("""{"@call":"required","args":{"value":""}}""")));
        Assert.Equal("1,234", Format(JsonNode.Parse("""{"@call":"required","args":{"value":"x"}}""")));
    }

    [Fact]
    public void NestedCallsInsideTemplatesInheritTheResolvedCatalog()
    {
        // Pinned: test_evaluate_function_v10_format_string_template_call_inherits_catalog_nested.
        // pluralize and not are named test siblings; formatNumber stays the subject.
        var functions = Functions();
        functions.Register(Basic, "pluralize", (_, args) =>
            args["value"]!.GetValue<int>() == 1 ? args["one"] : args["other"]);
        functions.Register(Basic, "not", (_, args) => !args["value"]!.GetValue<bool>());
        using var model = new SurfaceData(new JsonObject());
        var call = JsonNode.Parse("""
            {"@call":"formatString","catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json",
             "args":{"value":"Count: ${pluralize(value: 1, one: formatNumber(value: 42, grouping: false), other: 'many')} (${not(value: not(value: true))})"}}
            """)!;
        Assert.Equal("Count: 42 (true)", (string?)new Evaluation(model, new("/"), null, functions).Resolve(call));
    }

    [Fact]
    public void MissingValueArgumentFailsClosed()
    {
        // A resolved null or unset binding reaches the handler as an empty string,
        // but omitting the required value key is an expression error.
        using var model = new SurfaceData(new JsonObject());
        var functions = Functions();
        Assert.Throws<FormatException>(() => new Evaluation(model, new("/"), Basic, functions)
            .Resolve(JsonNode.Parse("""{"@call":"formatNumber","args":{}}""")));
    }

    [Theory]
    [InlineData("101")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("\"2\"")]
    [InlineData("true")]
    [InlineData("null")]
    public void InvalidDecimalCountsFailClosed(string decimals)
    {
        using var model = new SurfaceData(new JsonObject());
        var functions = Functions();
        var call = JsonNode.Parse("{\"@call\":\"formatNumber\",\"args\":{\"value\":1234.567,\"decimals\":" + decimals + "}}");
        Assert.Throws<FormatException>(() => new Evaluation(model, new("/"), Basic, functions).Resolve(call));
    }

    [Fact]
    public void FractionCountsUpToOneHundredAreAccepted()
    {
        using var model = new SurfaceData(new JsonObject());
        var functions = Functions();
        var call = JsonNode.Parse("""{"@call":"formatNumber","args":{"value":1234.567,"decimals":100,"grouping":true}}""");
        Assert.StartsWith("1,234.567", Resolve(functions, call, model));
    }

    [Theory]
    [InlineData("2.5", 0, "3")]
    [InlineData("-2.5", 0, "-3")]
    [InlineData("0.125", 2, "0.13")]
    [InlineData("0.75", 1, "0.8")]
    [InlineData("1234.567", 2, "1,234.57")]
    [InlineData("1234.567", 0, "1,235")]
    public void FractionsRoundHalfAwayFromZero(string value, int decimals, string expect)
    {
        using var model = new SurfaceData(new JsonObject());
        var functions = Functions();
        var call = JsonNode.Parse("{\"@call\":\"formatNumber\",\"args\":{\"value\":" + value
            + ",\"decimals\":" + decimals.ToString(CultureInfo.InvariantCulture) + ",\"grouping\":true}}");
        Assert.Equal(expect, Resolve(functions, call, model));
    }

    [Theory]
    [InlineData("1234.5", "1,234.50")]
    [InlineData(".5", "0.50")]
    [InlineData("5.", "5.00")]
    [InlineData("+7", "7.00")]
    [InlineData("1e3", "1,000.00")]
    [InlineData(" 1234.5 ", "1,234.50")]
    [InlineData("", "")]
    [InlineData("abc", "")]
    [InlineData("Infinity", "")]
    [InlineData("-Infinity", "")]
    [InlineData("NaN", "")]
    [InlineData("0x10", "")]
    [InlineData("1_000", "")]
    [InlineData("1,000", "")]
    [InlineData("1e400", "")]
    [InlineData("١٢٣", "")]
    [InlineData("１２３", "")]
    public void BoundStringsMustBePlainInvariantDecimals(string bound, string expect)
    {
        using var model = new SurfaceData(new JsonObject { ["amount"] = bound });
        var functions = Functions();
        var call = JsonNode.Parse("""{"@call":"formatNumber","args":{"value":{"@path":"/amount"},"decimals":2}}""");
        Assert.Equal(expect, Resolve(functions, call, model));
    }

    [Theory]
    [InlineData("true", "1.00")]
    [InlineData("false", "0.00")]
    public void BooleanValuesCoerceLikeTheReferenceEngine(string value, string expect)
    {
        using var model = new SurfaceData(JsonNode.Parse("{\"flag\":" + value + "}")!.AsObject());
        var functions = Functions();
        var call = JsonNode.Parse("""{"@call":"formatNumber","args":{"value":{"@path":"/flag"},"decimals":2}}""");
        Assert.Equal(expect, Resolve(functions, call, model));
    }

    [Fact]
    public void SeparatorsAndGroupSizesFollowTheInjectedLocale()
    {
        using var model = new SurfaceData(new JsonObject());
        var english = Functions(CultureInfo.GetCultureInfo("en-US"));
        var fraction = JsonNode.Parse("""{"@call":"formatNumber","args":{"value":1.23456}}""");
        Assert.Equal("1.235", Resolve(english, fraction, model));
        Assert.Equal("1.2", Resolve(english, JsonNode.Parse("""{"@call":"formatNumber","args":{"value":1.2}}"""), model));
        Assert.Equal("1.23456", Resolve(english, JsonNode.Parse("""{"@call":"formatNumber","args":{"value":1.23456,"decimals":5}}"""), model));
        var german = Functions(CultureInfo.GetCultureInfo("de-DE"));
        Assert.Equal("1,235", Resolve(german, fraction, model));
        Assert.Equal("1.234,57", Resolve(german,
            JsonNode.Parse("""{"@call":"formatNumber","args":{"value":1234.567,"decimals":2,"grouping":true}}"""), model));
        Assert.Equal("1234,57", Resolve(german,
            JsonNode.Parse("""{"@call":"formatNumber","args":{"value":1234.567,"decimals":2,"grouping":false}}"""), model));
        var once = (CultureInfo)CultureInfo.GetCultureInfo("en-US").Clone();
        once.NumberFormat.NumberGroupSizes = [3, 0];
        Assert.Equal("1234,567", Resolve(Functions(once),
            JsonNode.Parse("""{"@call":"formatNumber","args":{"value":1234567}}"""), model));
        var indian = Functions(CultureInfo.GetCultureInfo("en-IN"));
        Assert.Equal("12,34,567", Resolve(indian,
            JsonNode.Parse("""{"@call":"formatNumber","args":{"value":1234567}}"""), model));
    }
}
