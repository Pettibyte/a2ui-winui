// Isolated Phase 2 card test for the pure function formatDate. Run only this card:
// dotnet test Tests/Contract.Tests -c Release --filter "FullyQualifiedName~formatDateTests."
// Expected values come from the pinned upstream cases and hand-derived calendar, zone and
// epoch boundaries, never from the handler under test. The private fixture is read from
// AppContext.BaseDirectory, not from the checkout.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Expressions;
using Xunit;

public sealed class formatDateTests
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    private static PureFunctions Registry(CultureInfo locale, TimeZoneInfo zone, TimeProvider clock)
    {
        // formatDate has no DynamicBoolean argument; value and format stay as resolved.
        var functions = new PureFunctions(new FunctionEnvironment(locale, zone, clock));
        functions.Register(PureFunctions.Basic, "formatDate", FormatDateCard.Handler);
        return functions;
    }

    private static PureFunctions UsRegistry() => Registry(Us, TimeZoneInfo.Utc, TimeProvider.System);

    // A timestamp argument is a JSON string, not a bare JSON number.
    private static JsonNode Stamp(string stamp) => JsonValue.Create(stamp)!;

    private static string? Evaluate(PureFunctions functions, JsonNode? value, string? format)
    {
        var args = new JsonObject { ["value"] = value };
        if (format != null) args["format"] = format;
        var call = new JsonObject { ["@call"] = "formatDate", ["args"] = args };
        using var model = new SurfaceData(new JsonObject());
        var result = new Evaluation(model, new BindingScope("/"), PureFunctions.Basic, functions).Resolve(call);
        Assert.NotNull(result);
        Assert.Equal(JsonValueKind.String, result!.GetValueKind());
        return result.GetValue<string>();
    }

    public static IEnumerable<object[]> PinnedRows()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures/formatDate/pinned-cases.json");
        foreach (var row in JsonNode.Parse(File.ReadAllText(path))!.AsArray())
            yield return [row!.ToJsonString()];
    }

    [Theory]
    [MemberData(nameof(PinnedRows))]
    public void PinnedCase(string row)
    {
        var parsed = JsonNode.Parse(row)!;
        var expected = parsed["expected"]!.GetValue<string>();
        var value = Stamp(parsed["value"]!.GetValue<string>());
        Assert.Equal(expected, Evaluate(UsRegistry(), value, parsed["format"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData("2026-01-16T14:30:05Z", "MMM dd, yyyy", "Jan 16, 2026")]
    [InlineData("2026-01-16T14:30:05Z", "EEEE, d MMMM", "Friday, 16 January")]
    [InlineData("2026-01-16T14:30:05Z", "HH:mm", "14:30")]
    [InlineData("2026-01-16T14:30:05Z", "h:mm a", "2:30 PM")]
    [InlineData("2026-01-16T00:00:00Z", "h:mm a", "12:00 AM")]
    [InlineData("2026-01-16T12:00:00Z", "h a", "12 PM")]
    [InlineData("2026-01-16T09:05:03Z", "yy/M/d HH:mm:ss", "26/1/16 09:05:03")]
    [InlineData("2026-01-16T14:30:05Z", "yyyy-MM-ddTHH:mm:ss", "2026-01-16T14:30:05")]
    [InlineData("2026-01-16T14:30:05Z", "ss E", "05 Fri")]
    [InlineData("2026-01-16T14:30:05Z", "EEEE", "Friday")]
    [InlineData("2026-01-16T14:30:05Z", "M/d/yy", "1/16/26")]
    public void Tr35TokensExpandPerCatalogReference(string value, string format, string expected) =>
        Assert.Equal(expected, Evaluate(UsRegistry(), Stamp(value), format));

    [Theory]
    [InlineData("fr-FR", "EEEE d MMMM yyyy", "vendredi 16 janvier 2026")]
    [InlineData("de-DE", "EEEE d MMMM yyyy", "Freitag 16 Januar 2026")]
    public void LocaleSelectsMonthWeekdayAndPeriodNames(string culture, string format, string expected) =>
        Assert.Equal(expected, Evaluate(Registry(CultureInfo.GetCultureInfo(culture), TimeZoneInfo.Utc, TimeProvider.System),
            Stamp("2026-01-16T14:30:05Z"), format));

    [Theory]
    [InlineData("Eastern Standard Time")]
    [InlineData("Tokyo Standard Time")]
    public void InjectedZoneNeverRewritesWrittenFields(string zoneId)
    {
        var functions = Registry(Us, TimeZoneInfo.FindSystemTimeZoneById(zoneId), TimeProvider.System);
        // Tokyo local time is 2026-09-05 08:30; the written UTC fields must stay as written.
        Assert.Equal("2026-09-04 23:30", Evaluate(functions, Stamp("2026-09-04T23:30:00Z"), "yyyy-MM-dd HH:mm"));
        Assert.Equal("2026-09-04 23:30", Evaluate(functions, Stamp("2026-09-04T23:30:00-05:00"), "yyyy-MM-dd HH:mm"));
        Assert.Equal("2026-09-04T23:30:00.000Z", Evaluate(functions, Stamp("2026-09-04T23:30:00Z"), "ISO"));
    }

    private sealed class ThrowingClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => throw new InvalidOperationException("formatDate must not consult the clock.");
    }

    [Fact]
    public void ResultDoesNotDependOnTheInjectedClock()
    {
        var functions = Registry(Us, TimeZoneInfo.Utc, new ThrowingClock());
        Assert.Equal("2026-09-04", Evaluate(functions, Stamp("2026-09-04T12:00:00Z"), "yyyy-MM-dd"));
    }

    [Theory]
    [InlineData("0000-01-01")]
    [InlineData("0001-01-01T00:00:00+14:00")]
    [InlineData("9999-12-31T23:59:59-03:00")]
    [InlineData("not-a-date")]
    [InlineData("2026-00-10")]
    [InlineData("2026-04-31")]
    [InlineData("2026-9-4")]
    [InlineData("")]
    [InlineData("2026-09-04T25:00:00Z")]
    [InlineData("2026-09-04T12:60:00Z")]
    [InlineData("2026-09-04T12:00:60Z")]
    [InlineData("2026-09-04T12:00:00+15:00")]
    [InlineData("2026-02-29")]
    public void InvalidTimestampsYieldEmptyString(string value) =>
        Assert.Equal("", Evaluate(UsRegistry(), Stamp(value), "yyyy-MM-dd"));

    [Fact]
    public void NonDateValuesYieldEmptyString()
    {
        Assert.Equal("", Evaluate(UsRegistry(), JsonNode.Parse("true"), "yyyy-MM-dd"));
        Assert.Equal("", Evaluate(UsRegistry(), JsonNode.Parse("[1,2]"), "yyyy-MM-dd"));
        Assert.Equal("", Evaluate(UsRegistry(), JsonNode.Parse("{\"a\":1}"), "yyyy-MM-dd"));
        Assert.Equal("", Evaluate(UsRegistry(), JsonNode.Parse("null"), "yyyy-MM-dd"));
        Assert.Equal("", Evaluate(UsRegistry(), null, "yyyy-MM-dd"));
    }

    [Fact]
    public void MissingValueYieldsEmptyString()
    {
        var call = JsonNode.Parse("""{"@call":"formatDate","args":{"format":"yyyy-MM-dd"}}""")!;
        using var model = new SurfaceData(new JsonObject());
        var result = new Evaluation(model, new BindingScope("/"), PureFunctions.Basic, UsRegistry()).Resolve(call);
        Assert.Equal("", (string?)result);
    }

    [Theory]
    [InlineData("2024-02-29", "2024-02-29")]
    [InlineData("2000-02-29", "2000-02-29")]
    [InlineData("1900-02-29", "")]
    [InlineData("2026-02-28", "2026-02-28")]
    [InlineData("2026-12-31", "2026-12-31")]
    public void CalendarBoundaries(string value, string expected) =>
        Assert.Equal(expected, Evaluate(UsRegistry(), Stamp(value), "yyyy-MM-dd"));

    [Theory]
    [InlineData("2026-09-04T12:00+05:00", "12:00")]
    [InlineData("2026-09-04T12:00:00+0530", "12:00")]
    [InlineData("2026-09-04T12:00:00+14:00", "12:00")]
    [InlineData("2026-09-04T12:00:00-05:00", "12:00")]
    [InlineData("2026-09-04", "00:00")]
    public void OffsetAndDateOnlyForms(string value, string expected) =>
        Assert.Equal(expected, Evaluate(UsRegistry(), Stamp(value), "HH:mm"));

    [Theory]
    [InlineData("253402300799999", "ISO", "9999-12-31T23:59:59.999Z")]
    [InlineData("0", "yyyy-MM-dd", "1970-01-01")]
    [InlineData("-86400000", "yyyy-MM-dd", "1969-12-31")]
    [InlineData("3600000", "HH:mm", "01:00")]
    [InlineData("86399999", "HH:mm", "23:59")]
    [InlineData("1e20", "yyyy-MM-dd", "")]
    [InlineData("-1e20", "yyyy-MM-dd", "")]
    [InlineData("1.9", "ISO", "1970-01-01T00:00:00.001Z")]
    public void EpochMillisecondsRenderAsUtc(string number, string format, string expected) =>
        Assert.Equal(expected, Evaluate(UsRegistry(), JsonNode.Parse(number), format));

    [Theory]
    [InlineData("2026-08-26T12:00:00.000Z", "2026-08-26T12:00:00.000Z")]
    [InlineData("2026-09-04T23:30:00-05:00", "2026-09-05T04:30:00.000Z")]
    [InlineData("2026-09-04T04:30:00+05:00", "2026-09-03T23:30:00.000Z")]
    [InlineData("2026-09-04", "2026-09-04T00:00:00.000Z")]
    [InlineData("2026-09-04T12:00:00.5Z", "2026-09-04T12:00:00.500Z")]
    [InlineData("2026-02-30", "")]
    public void IsoSentinelNormalizesToUtc(string value, string expected) =>
        Assert.Equal(expected, Evaluate(UsRegistry(), Stamp(value), "ISO"));

    [Fact]
    public void MissingOrNonStringFormatFails()
    {
        using var model = new SurfaceData(new JsonObject());
        var functions = UsRegistry();
        var missing = JsonNode.Parse("""{"@call":"formatDate","args":{"value":"2026-09-04"}}""")!;
        Assert.Throws<FormatException>(() =>
            new Evaluation(model, new BindingScope("/"), PureFunctions.Basic, functions).Resolve(missing));
        var numeric = JsonNode.Parse("""{"@call":"formatDate","args":{"value":"2026-09-04","format":5}}""")!;
        Assert.Throws<FormatException>(() =>
            new Evaluation(model, new BindingScope("/"), PureFunctions.Basic, functions).Resolve(numeric));
    }

    [Fact]
    public void ReactiveReevaluationFollowsWatchedPaths()
    {
        var functions = UsRegistry();
        using var model = new SurfaceData(new JsonObject
        {
            ["when"] = "2026-09-04T12:00:00Z",
            ["fmt"] = "yyyy-MM-dd",
        });
        var call = JsonNode.Parse("""{"@call":"formatDate","args":{"value":{"@path":"/when"},"format":{"@path":"/fmt"}}}""")!;
        string? Resolve() => (string?)new Evaluation(model, new BindingScope("/"), PureFunctions.Basic, functions).Resolve(call);
        Assert.Equal("2026-09-04", Resolve());
        using (model.Watch("/when", () => Assert.Equal("2026-09-05", Resolve())))
        {
            Assert.True(model.Write("/when", Stamp("2026-09-05T00:00:00Z")));
        }
        using (model.Watch("/fmt", () => Assert.Equal("2026-09-05T00:00:00.000Z", Resolve())))
        {
            Assert.True(model.Write("/fmt", Stamp("ISO")));
        }
        Assert.Equal(0, model.SubscriptionCount);
    }

    [Fact]
    public void NestedCallsResolveThroughEvaluation()
    {
        var calls = new List<string>();
        var functions = Registry(Us, TimeZoneInfo.Utc, TimeProvider.System);
        functions.Register(PureFunctions.Basic, "timestamp", (_, _) =>
        {
            calls.Add("value");
            return Stamp("2026-09-04T12:00:00Z");
        });
        functions.Register(PureFunctions.Basic, "pattern", (_, _) =>
        {
            calls.Add("format");
            return Stamp("yyyy-MM-dd");
        });
        var call = JsonNode.Parse("""{"@call":"formatDate","args":{"value":{"@call":"timestamp"},"format":{"@call":"pattern"}}}""")!;
        using var model = new SurfaceData(new JsonObject());
        Assert.Equal("2026-09-04", (string?)new Evaluation(model, new BindingScope("/"), PureFunctions.Basic, functions).Resolve(call));
        Assert.Equal(["value", "format"], calls);
    }

    [Fact]
    public void CatalogIdOverrideRoutesToNamedCatalog()
    {
        var functions = new PureFunctions(new FunctionEnvironment(Us, TimeZoneInfo.Utc, TimeProvider.System));
        functions.Register(PureFunctions.Basic, "formatDate", FormatDateCard.Handler);
        functions.Register("app-cat", "formatDate", (_, _) => JsonNode.Parse("\"wrong catalog\""));
        using var model = new SurfaceData(new JsonObject());
        var evaluation = new Evaluation(model, new BindingScope("/"), "app-cat", functions);
        var overridden = new JsonObject
        {
            ["@call"] = "formatDate",
            ["catalogId"] = PureFunctions.Basic,
            ["args"] = new JsonObject { ["value"] = "2026-09-04T12:00:00Z", ["format"] = "yyyy-MM-dd" },
        };
        Assert.Equal("2026-09-04", (string?)evaluation.Resolve(overridden));
        var defaulted = new JsonObject
        {
            ["@call"] = "formatDate",
            ["args"] = new JsonObject { ["value"] = "2026-09-04T12:00:00Z", ["format"] = "yyyy-MM-dd" },
        };
        Assert.Equal("wrong catalog", (string?)evaluation.Resolve(defaulted));
    }
}