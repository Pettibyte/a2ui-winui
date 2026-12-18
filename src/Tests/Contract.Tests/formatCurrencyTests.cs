// Isolated Phase 2 proof for formatCurrency. Run:
// dotnet test Tests/Contract.Tests -c Release --filter "FullyQualifiedName~formatCurrencyTests."
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Expressions;
using Xunit;

public sealed class formatCurrencyTests
{
    private static readonly CultureInfo Us = new("en-US");

    // Pinned expectations transcribed from the upstream cases, independent of this implementation.
    private static readonly Lazy<JsonObject> Pinned = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "formatCurrency", "cases.json");
        return JsonNode.Parse(File.ReadAllText(path))!.AsObject();
    });

    private static PureFunctions Registry(CultureInfo locale)
    {
        var functions = new PureFunctions(new(locale, TimeZoneInfo.Utc, TimeProvider.System));
        functions.Register(PureFunctions.Basic, "formatCurrency", FormatCurrencyFunction.Invoke,
            dynamicBooleans: [("grouping", false)]);
        return functions;
    }

    private static string? Evaluate(CultureInfo locale, JsonNode? call, SurfaceData model) =>
        (string?)new Evaluation(model, new("/"), PureFunctions.Basic, Registry(locale)).Resolve(call);

    [Theory]
    [InlineData("test_evaluate_function_format_currency_usd")]
    [InlineData("test_function_format_currency_locale_and_symbol")]
    public void PinnedDirectArguments(string name)
    {
        var pinned = Pinned.Value[name]!.AsObject();
        var call = new JsonObject
        {
            ["@call"] = "formatCurrency",
            ["args"] = new JsonObject
            {
                ["value"] = pinned["value"]!.DeepClone(),
                ["currency"] = pinned["currency"]!.DeepClone(),
                ["decimals"] = pinned["decimals"]!.DeepClone(),
            },
        };
        Assert.Equal((string?)pinned["expect"], Evaluate(Us, call, new SurfaceData(new JsonObject())));
    }

    [Theory]
    [InlineData("test_evaluate_function_v10_format_currency_string_binding")]
    [InlineData("test_evaluate_function_v10_format_currency_string_binding_empty")]
    [InlineData("test_evaluate_function_v10_format_currency_string_binding_unparseable")]
    [InlineData("test_evaluate_function_v10_format_currency_string_binding_neg_infinity")]
    [InlineData("test_evaluate_function_v10_format_currency_null_binding")]
    public void PinnedBoundStringCases(string name)
    {
        var pinned = Pinned.Value[name]!.AsObject();
        var model = new SurfaceData(new JsonObject { ["amount"] = pinned["amount"]?.DeepClone() });
        var call = JsonNode.Parse("""
            {"@call":"formatCurrency","args":{"value":{"@path":"/amount"},"currency":"USD","decimals":2}}
            """);
        Assert.Equal((string?)pinned["expect"], Evaluate(Us, call, model));
    }

    [Fact]
    public void PinnedNestedCallInsideFormatString()
    {
        var pinned = Pinned.Value["test_expression_parser_nested_function_call"]!.AsObject();
        var model = new SurfaceData(new JsonObject { ["price"] = pinned["price"]!.DeepClone() });
        var call = JsonNode.Parse("""
            {"@call":"formatString","args":{"value":"Total: ${formatCurrency(value: /price, currency: 'USD')}"}}
            """)!;
        Assert.Equal((string?)pinned["expect"], Evaluate(Us, call, model));
    }

    [Fact]
    public void ResultIsATypedJsonStringAndDefaultsToLocaleFractionDigits()
    {
        using var model = new SurfaceData(new JsonObject());
        var call = JsonNode.Parse("""{"@call":"formatCurrency","args":{"value":1,"currency":"USD"}}""");
        var result = new Evaluation(model, new("/"), PureFunctions.Basic, Registry(Us)).Resolve(call);
        Assert.Equal(JsonValueKind.String, result!.GetValueKind());
        Assert.Equal("$1.00", result.GetValue<string>());
    }

    [Fact]
    public void GroupingDefaultsToLocaleSeparators()
    {
        Assert.Equal("$1,234.50", Currency(Us, 1234.5, "USD", decimals: null));
    }

    [Theory]
    [InlineData(false, "$1234.50")]
    [InlineData(true, "$1,234.50")]
    public void GroupingFalseReturnsRawDigits(bool grouping, string expect)
    {
        using var model = new SurfaceData(new JsonObject());
        var call = new JsonObject
        {
            ["@call"] = "formatCurrency",
            ["args"] = new JsonObject { ["value"] = 1234.5, ["currency"] = "USD", ["grouping"] = grouping },
        };
        Assert.Equal(expect, Evaluate(Us, call, model));
    }

    [Theory]
    [InlineData("""{"valid":false}""", "$1234.50")]
    [InlineData("""{"valid":true}""", "$1,234.50")]
    [InlineData("""{"valid":"true","code":"KEEP"}""", "$1234.50")]
    [InlineData("false", "$1234.50")]
    [InlineData("true", "$1,234.50")]
    public void GroupingCoercesDynamicBooleanStringsAndValidationObjects(string bound, string expect)
    {
        using var model = new SurfaceData(JsonNode.Parse("""{"group":true}""")!.AsObject());
        var call = new JsonObject
        {
            ["@call"] = "formatCurrency",
            ["args"] = new JsonObject
            {
                ["value"] = 1234.5,
                ["currency"] = "USD",
                ["grouping"] = JsonNode.Parse(bound)!,
            },
        };
        Assert.Equal(expect, Evaluate(Us, call, model));
    }

    [Theory]
    [InlineData(null, "$1,234.00")]
    [InlineData(0, "$1,234")]
    [InlineData(2, "$1,234.00")]
    [InlineData(4, "$1,234.0000")]
    // decimals=99 is the boundary the handler accepts; build the expected fraction.
    [InlineData(99, null)]
    public void ExplicitDecimalsOverrideTheLocaleDefault(int? decimals, string? expect)
    {
        var args = new JsonObject { ["value"] = 1234, ["currency"] = "USD" };
        if (decimals.HasValue) args["decimals"] = decimals.Value;
        expect ??= "$1,234." + new string('0', decimals!.Value);
        using var model = new SurfaceData(new JsonObject());
        Assert.Equal(expect, Evaluate(Us, new JsonObject { ["@call"] = "formatCurrency", ["args"] = args }, model));
    }

    [Fact]
    public void DefaultDecimalsFollowZeroFractionLocales()
    {
        using var model = new SurfaceData(new JsonObject());
        var result = Currency(new CultureInfo("ja-JP"), 1234, "JPY", decimals: null);
        Assert.DoesNotContain(".", result);
        Assert.Matches(@"^[^0-9]*1,234[^0-9]*$", result);
    }

    [Theory]
    // en-US currency format wraps negative amounts in parentheses.
    [InlineData(-1234.5, "($1,234.50)")]
    [InlineData(0, "$0.00")]
    [InlineData(1234.567, "$1,234.57")]
    [InlineData(1234.444, "$1,234.44")]
    [InlineData(1234567890.11, "$1,234,567,890.11")]
    public void SignZeroRoundingAndMagnitude(double value, string expect)
    {
        Assert.Equal(expect, Currency(Us, value, "USD", decimals: 2));
    }

    [Fact]
    public void LocaleDrivesSeparatorsAndSymbol()
    {
        Assert.Equal("£1,234.50", Currency(new CultureInfo("en-GB"), 1234.5, "GBP", decimals: 2));
        var german = Currency(new CultureInfo("de-DE"), 1234.5, "EUR", decimals: 2);
        Assert.Equal("1.234,50 €", german!.Replace('\u00A0', ' ').Replace('\u202F', ' '));
    }

    [Fact]
    public void CurrencyCodeIsCaseInsensitive()
    {
        Assert.Equal("$1,234.50", Currency(Us, 1234.5, "usd", decimals: 2));
    }

    [Theory]
    [InlineData(" 42 ", "$42.00")]
    [InlineData("1e3", "$1,000.00")]
    [InlineData("", "")]
    [InlineData("abc", "")]
    [InlineData("1,234", "")]
    [InlineData("-Infinity", "")]
    [InlineData("NaN", "")]
    [InlineData("1e400", "")]
    [InlineData("١٢٣٤", "")]
    public void BoundStringCoercion(string bound, string expect)
    {
        using var model = new SurfaceData(new JsonObject { ["amount"] = bound });
        var call = JsonNode.Parse("""
            {"@call":"formatCurrency","args":{"value":{"@path":"/amount"},"currency":"USD","decimals":2}}
            """);
        Assert.Equal(expect, Evaluate(Us, call, model));
    }

    [Fact]
    public void InvalidArgumentsFailClosed()
    {
        using var model = new SurfaceData(new JsonObject());
        string[] invalid =
        [
            """{"@call":"formatCurrency","args":{"value":1}}""",
            """{"@call":"formatCurrency","args":{"currency":"USD"}}""",
            """{"@call":"formatCurrency","args":{"value":1,"currency":123}}""",
            """{"@call":"formatCurrency","args":{"value":1,"currency":"ZZZ"}}""",
            """{"@call":"formatCurrency","args":{"value":true,"currency":"USD"}}""",
            """{"@call":"formatCurrency","args":{"value":{"valid":true},"currency":"USD"}}""",
            """{"@call":"formatCurrency","args":{"value":1,"currency":"USD","decimals":-1}}""",
            """{"@call":"formatCurrency","args":{"value":1,"currency":"USD","decimals":2.5}}""",
            """{"@call":"formatCurrency","args":{"value":1,"currency":"USD","decimals":100}}""",
            """{"@call":"formatCurrency","args":{"value":1,"currency":"USD","decimals":"2"}}""",
            """{"@call":"formatCurrency","args":{"value":1,"currency":"USD","unit":"dollars"}}""",
        ];
        foreach (var text in invalid)
            Assert.Throws<FormatException>(() => Evaluate(Us, JsonNode.Parse(text)!, model));
    }

    [Fact]
    public void BoundValueAndGroupingReEvaluateOnChange()
    {
        using var model = new SurfaceData(JsonNode.Parse("""{"amount":"1234.5","group":true}""")!.AsObject());
        var call = JsonNode.Parse("""
            {"@call":"formatCurrency","args":{"value":{"@path":"/amount"},"currency":"USD",
             "decimals":2,"grouping":{"@path":"/group"}}}
            """)!;
        var evaluator = new Evaluation(model, new("/"), PureFunctions.Basic, Registry(Us));
        Assert.Equal("$1,234.50", (string?)evaluator.Resolve(call));
        Assert.Equal(["/amount", "/group"], evaluator.Dependencies);
        using (model.Watch("/amount", () => Assert.Equal("$99.90",
                   (string?)new Evaluation(model, new("/"), PureFunctions.Basic, Registry(Us)).Resolve(call))))
        {
            Assert.True(model.Write("/amount", "99.9"));
        }
        Assert.True(model.Write("/group", false));
        Assert.Equal("$99.90", (string?)new Evaluation(model, new("/"), PureFunctions.Basic, Registry(Us)).Resolve(call));
    }

    private static string? Currency(CultureInfo locale, double value, string currency, int? decimals)
    {
        var args = new JsonObject { ["value"] = value, ["currency"] = currency };
        if (decimals.HasValue) args["decimals"] = decimals.Value;
        using var model = new SurfaceData(new JsonObject());
        return Evaluate(locale, new JsonObject { ["@call"] = "formatCurrency", ["args"] = args }, model);
    }
}
