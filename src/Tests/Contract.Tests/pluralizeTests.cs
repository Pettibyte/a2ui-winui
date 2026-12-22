// Isolated pluralize proof. Run only this card:
//   dotnet test Tests/Contract.Tests -c Release --filter "FullyQualifiedName~pluralizeTests."
// Every case registers the subject in a private PureFunctions instance with an injected locale.
using System.Globalization;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Expressions;
using Xunit;

public sealed class pluralizeTests
{
    private const string Basic = PureFunctions.Basic;
    private static readonly string[] Categories = ["zero", "one", "two", "few", "many", "other"];

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }

    private static PureFunctions Registry(string culture = "en-US")
    {
        var functions = new PureFunctions(new(CultureInfo.GetCultureInfo(culture), TimeZoneInfo.Utc, new Clock()));
        PluralizeFunction.Register(functions, Basic);
        return functions;
    }

    private static JsonObject Named()
    {
        var args = new JsonObject();
        foreach (var category in Categories) args[category] = JsonValue.Create(category);
        return args;
    }

    private static JsonNode? Resolve(JsonObject args, string culture = "en-US", JsonObject? data = null,
        string catalog = Basic, BindingScope? scope = null)
    {
        using var model = new SurfaceData(data ?? new JsonObject());
        return new Evaluation(model, scope ?? new BindingScope("/"), catalog, Registry(culture))
            .Resolve(new JsonObject { ["@call"] = PluralizeFunction.Name, ["args"] = args.DeepClone() });
    }

    private static JsonObject Arguments(string json) => JsonNode.Parse(json)!.AsObject();

    // The catalog returnType is string, so a non-string result must fail here.
    private static string Selected(JsonNode? result) =>
        result is null ? throw new Xunit.Sdk.XunitException("pluralize returned no value.") : result.GetValue<string>();

    // Pinned rows come from the private fixture copied to AppContext.BaseDirectory.
    public static IEnumerable<object[]> Pinned()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "pluralize", "cases.json");
        var fixture = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        foreach (var row in fixture["cases"]!.AsArray()) yield return [row!.ToJsonString()];
    }

    [Theory]
    [MemberData(nameof(Pinned))]
    public void PinnedCasesSelectTheExpectedBranch(string row)
    {
        var pinned = JsonNode.Parse(row)!.AsObject();
        var template = (string?)pinned["kind"] == "template";
        var surface = (string?)pinned["surface"];
        using var model = new SurfaceData(pinned["data"]!.AsObject());
        var functions = Registry((string?)pinned["culture"] ?? "en-US");
        foreach (var call in pinned["calls"]!.AsArray())
        {
            var args = call!["args"]!.AsObject();
            var scope = call["scope"] is JsonValue index
                ? new BindingScope("/").Item("/items", index.GetValue<int>())
                : new BindingScope("/");
            var evaluator = new Evaluation(model, scope, surface, functions);
            JsonNode? result = template
                ? evaluator.Resolve(new JsonObject
                {
                    ["@call"] = "formatString",
                    ["args"] = args.DeepClone(),
                    ["catalogId"] = pinned["catalogId"]!.DeepClone(),
                })
                : evaluator.Resolve(new JsonObject { ["@call"] = PluralizeFunction.Name, ["args"] = args.DeepClone() });
            Assert.Equal((string)call["expect"]!, Selected(result));
        }
    }

    public static TheoryData<string, double, string> Locales => new()
    {
        // English distinguishes only one and other, as the catalog documents. The exact
        // counts 0 and 2 belong to the explicit-branch test, which owns that upgrade.
        { "en-US", 1, "one" }, { "en-US", 1.5, "other" }, { "en-US", 5, "other" },
        // Russian: one, few, many for whole counts, other for fractions.
        { "ru-RU", 1, "one" }, { "ru-RU", 21, "one" }, { "ru-RU", 2, "few" }, { "ru-RU", 4, "few" },
        { "ru-RU", 0, "many" }, { "ru-RU", 5, "many" }, { "ru-RU", 11, "many" }, { "ru-RU", 1.5, "other" },
        // Polish separates one from few and many, including a distinct many for 0.
        { "pl-PL", 1, "one" }, { "pl-PL", 3, "few" }, { "pl-PL", 22, "few" }, { "pl-PL", 0, "many" },
        { "pl-PL", 12, "many" }, { "pl-PL", 25, "many" },
        // Czech and Slovak put every fraction in many.
        { "cs-CZ", 1, "one" }, { "cs-CZ", 3, "few" }, { "cs-CZ", 2.5, "many" }, { "sk-SK", 1, "one" }, { "sk-SK", 10.25, "many" },
        // Arabic defines all six categories.
        { "ar", 0, "zero" }, { "ar", 1, "one" }, { "ar", 2, "two" }, { "ar", 5, "few" },
        { "ar", 11, "many" }, { "ar", 100, "other" },
        // Welsh has zero, one, two, few and many at exact counts.
        { "cy", 0, "zero" }, { "cy", 1, "one" }, { "cy", 2, "two" }, { "cy", 3, "few" },
        { "cy", 6, "many" }, { "cy", 7, "other" },
        // Cases missed by an English fallback or incomplete language tables.
        { "ja-JP", 1, "other" }, { "fr-FR", 1.5, "one" }, { "pl-PL", 21, "many" },
        { "ar", 3.5, "other" },
        { "sv-SE", 1, "one" }, { "de-DE", 1, "one" },
    };

    [Theory]
    [MemberData(nameof(Locales))]
    public void LocaleSelectsTheCLDRCategory(string culture, double count, string expected)
    {
        var args = Named();
        args["value"] = JsonValue.Create(count);
        // With all branches present, an exact form wins even over a different CLDR category.
        var exact = count switch { 0 => "zero", 1 => "one", 2 => "two", _ => expected };
        Assert.Equal(exact, Selected(Resolve(args, culture)));
        if (exact != expected)
        {
            args.Remove(exact);
            Assert.Equal(expected, Selected(Resolve(args, culture)));
        }
    }

    [Theory]
    [InlineData(0, """{"zero":"none","one":"item","other":"items"}""", "none")]
    [InlineData(2, """{"one":"item","two":"couple","other":"items"}""", "couple")]
    [InlineData(2, """{"two":"","one":"item","other":"items"}""", "")]
    [InlineData(0, """{"one":"item","other":"items"}""", "items")]
    [InlineData(2, """{"one":"item","other":"items"}""", "items")]
    [InlineData(1, """{"zero":"none","two":"couple","other":"items"}""", "items")]
    public void ExactCountsHonorExplicitZeroAndTwoBranches(double count, string branches, string expected)
    {
        var args = Arguments(branches);
        args["value"] = JsonValue.Create(count);
        Assert.Equal(expected, Selected(Resolve(args)));
    }

    [Theory]
    [InlineData("ar", 0, """{"one":"one","other":"other"}""")]
    [InlineData("ru-RU", 5, """{"one":"one","other":"other"}""")]
    [InlineData("en-US", 1, """{"zero":"zero","two":"two","other":"other"}""")]
    public void MissingCategoryBranchFallsBackToOther(string culture, double count, string branches)
    {
        var args = Arguments(branches);
        args["value"] = JsonValue.Create(count);
        Assert.Equal("other", Selected(Resolve(args, culture)));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"\"")]
    [InlineData("\"  \"")]
    [InlineData("\"abc\"")]
    [InlineData("\"1,5\"")]
    [InlineData("\"NaN\"")]
    [InlineData("true")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void UnusableCountFallsBackToOther(string value)
    {
        var args = JsonNode.Parse("""{"zero":"none","one":"item","other":"items"}""")!.AsObject();
        args["value"] = JsonNode.Parse(value);
        Assert.Equal("items", Selected(Resolve(args)));
    }

    [Theory]
    [InlineData(-1, "en-US", "one")]
    [InlineData(-5, "en-US", "other")]
    [InlineData(-3, "ar", "few")]
    [InlineData(-11, "ru-RU", "many")]
    [InlineData(0.5, "en-US", "other")]
    [InlineData(1000000, "en-US", "other")]
    [InlineData(1.0, "en-US", "one")]
    public void CountsUseTheAbsoluteValueAndIgnoreInvisibleFractions(double count, string culture, string expected)
    {
        var args = Named();
        args["value"] = JsonValue.Create(count);
        Assert.Equal(expected, Selected(Resolve(args, culture)));
    }

    [Fact]
    public void MissingCountArgumentIsRejected()
    {
        var args = Arguments("""{"one":"item","other":"items"}""");
        var error = Assert.Throws<FormatException>(() => Resolve(args));
        Assert.Contains("value", error.Message);
    }

    [Fact]
    public void MissingOrNonStringFallbackIsRejected()
    {
        Assert.Contains("other", Assert.Throws<FormatException>(() => Resolve(Arguments("""{"value":1,"one":"item"}"""))).Message);
        Assert.Contains("other", Assert.Throws<FormatException>(() => Resolve(Arguments("""{"value":1,"other":42}"""))).Message);
    }

    [Fact]
    public void UnknownArgumentIsRejected()
    {
        var error = Assert.Throws<FormatException>(() => Resolve(Arguments("""{"value":1,"three":"items","other":"items"}""")));
        Assert.Contains("three", error.Message);
    }

    [Fact]
    public void NoBooleanCoercionIsDeclaredForStringBranches()
    {
        // pluralize declares no DynamicBoolean arguments, so validation objects stay untouched.
        var args = Arguments("""{"value":{"valid":true},"one":{"valid":true},"other":"items"}""");
        Assert.Equal("items", Selected(Resolve(args)));
    }

    [Fact]
    public void ModelChangesReevaluateTheSelectedBranch()
    {
        var functions = Registry();
        using var model = new SurfaceData(new JsonObject { ["travelers"] = "1" });
        var call = new JsonObject
        {
            ["@call"] = PluralizeFunction.Name,
            ["args"] = Arguments("""{"value":{"@path":"/travelers"},"zero":"no travelers","one":"traveler","other":"travelers"}"""),
        };
        var evaluator = new Evaluation(model, new BindingScope("/"), Basic, functions);
        Assert.Equal("traveler", Selected(evaluator.Resolve(call)));
        Assert.Equal(new[] { "/travelers" }, evaluator.Dependencies);
        using (model.Watch(Assert.Single(evaluator.Dependencies), () =>
            Assert.Equal("no travelers", Selected(new Evaluation(model, new BindingScope("/"), Basic, functions).Resolve(call)))))
        {
            Assert.True(model.Write("/travelers", 0));
        }
        Assert.True(model.Write("/travelers", 3));
        Assert.Equal("travelers", Selected(new Evaluation(model, new BindingScope("/"), Basic, functions).Resolve(call)));
    }

    [Fact]
    public void OnlyTheRegisteredCatalogMayCallPluralize()
    {
        var functions = new PureFunctions(new(CultureInfo.InvariantCulture, TimeZoneInfo.Utc, new Clock()));
        PluralizeFunction.Register(functions, "app-cat");
        Assert.True(functions.Contains("app-cat", PluralizeFunction.Name));
        Assert.False(functions.Contains(Basic, PluralizeFunction.Name));
        var args = Arguments("""{"value":1,"one":"item","other":"items"}""");
        using var model = new SurfaceData(new JsonObject());
        Assert.Equal("item", Selected(new Evaluation(model, new BindingScope("/"), "app-cat", functions)
            .Resolve(new JsonObject { ["@call"] = PluralizeFunction.Name, ["args"] = args.DeepClone() })));
        Assert.Throws<FormatException>(() => new Evaluation(model, new BindingScope("/"), Basic, functions)
            .Resolve(new JsonObject { ["@call"] = PluralizeFunction.Name, ["args"] = args.DeepClone() }));
    }
}
