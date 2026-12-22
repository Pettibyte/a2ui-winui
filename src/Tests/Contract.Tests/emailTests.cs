// Isolated email card proof; no production registration. Run with
// dotnet test Tests/Contract.Tests -c Release --filter "FullyQualifiedName~emailTests."
using System.Globalization;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Expressions;
using Xunit;

public sealed class emailTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const string Basic = PureFunctions.Basic;
    private const string Invalid = """
        {"valid":false,"code":"INVALID_EMAIL","message":"Please enter a valid email address (e.g. user@example.com).","severity":"error"}
        """;

    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("de-DE");
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time");

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }

    // The pinned schema declares DynamicString, so the registration must not coerce operands.
    private static PureFunctions Registry()
    {
        var functions = new PureFunctions(new(Culture, Zone, new Clock()));
        functions.Register(Basic, "email", EmailFunction.Evaluate);
        return functions;
    }

    private static JsonNode Resolve(JsonNode call, PureFunctions? functions = null)
    {
        using var model = new SurfaceData(new JsonObject());
        return new Evaluation(model, new("/"), Basic, functions ?? Registry()).Resolve(call)!;
    }

    private static JsonNode Valid() => JsonNode.Parse("""{"valid":true}""")!;

    private static JsonObject Call(string value) => new()
    {
        ["@call"] = "email",
        ["args"] = new JsonObject { ["value"] = value },
    };

    [Fact]
    public void PinnedStandardAddressIsValid()
    {
        // functions.yaml test_evaluate_function_email_valid.
        var result = Resolve(Call("user@example.com"));
        Assert.True(JsonNode.DeepEquals(Valid(), result), result.ToJsonString());
        Assert.True(ValidationResult.Boolean(result));
    }

    [Fact]
    public void PinnedMissingDomainIsInvalid()
    {
        // functions.yaml test_evaluate_function_email_invalid_no_domain.
        var result = Resolve(Call("invalid-email"));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Invalid), result), result.ToJsonString());
        Assert.False(ValidationResult.Boolean(result));
    }

    [Fact]
    public void PinnedSingleCharacterTldIsInvalid()
    {
        // functions.yaml test_evaluate_function_email_invalid_single_char_tld (D22).
        var result = Resolve(Call("test@test.c"));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Invalid), result), result.ToJsonString());
        Assert.False(ValidationResult.Boolean(result));
    }

    public static IEnumerable<object[]> FixtureRows()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "email", "addresses.json");
        var rows = JsonNode.Parse(File.ReadAllText(path))!.AsArray();
        Assert.Equal(20, rows.Count);
        foreach (var row in rows)
            yield return [row!["call"]!.DeepClone(), row["result"]!.DeepClone()];
    }

    [Theory]
    [MemberData(nameof(FixtureRows))]
    public void FixtureBoundariesYieldTheTypedValidationResult(JsonNode call, JsonNode expected)
    {
        using var model = new SurfaceData(new JsonObject());
        var actual = new Evaluation(model, new("/"), Basic, Registry()).Resolve(call)!;
        Assert.True(JsonNode.DeepEquals(expected, actual), actual.ToJsonString());
        Assert.Equal(expected["valid"]!.GetValue<bool>(), ValidationResult.Boolean(actual));
        CardInput.Record(output, "email", "addresses.json", new JsonObject
        {
            ["call"] = call.DeepClone(), ["result"] = expected.DeepClone(),
        });
    }

    [Fact]
    public void MissingValueArgumentIsInvalidWithoutThrowing()
    {
        var result = Resolve(new JsonObject { ["@call"] = "email", ["args"] = new JsonObject() });
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Invalid), result), result.ToJsonString());
    }

    [Fact]
    public void NestedValidationObjectsReachTheHandlerUncocoerced()
    {
        // A DynamicString registration performs no .valid coercion, so an inner result
        // object arrives intact and can never form an address.
        var inner = JsonNode.Parse("""{"@call":"email","args":{"value":"a@b.co"}}""")!;
        var result = Resolve(new JsonObject { ["@call"] = "email", ["args"] = new JsonObject { ["value"] = inner } });
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Invalid), result), result.ToJsonString());
    }

    [Fact]
    public void TypedFailureKeepsCodeAndMessageThroughTheCheckOwner()
    {
        const string rule = "Must be a valid email address.";
        var result = Resolve(Call("bad"));
        var state = ValidationResult.From(result, rule, isFunctionCall: true);
        Assert.False(state.Valid);
        Assert.Equal("error", state.Severity);
        Assert.Equal(rule, state.Message);
        Assert.Equal(rule, state.Details["message"]!.GetValue<string>());
        Assert.Equal("INVALID_EMAIL", state.Details["code"]!.GetValue<string>());
        const string original = "Please enter a valid email address (e.g. user@example.com).";
        Assert.Equal(original, result["message"]!.GetValue<string>());
        Assert.Equal(original, ValidationResult.From(result, null, isFunctionCall: true).Message);
        Assert.Equal(original, ValidationResult.From(result, rule, isFunctionCall: false).Message);
        var pass = ValidationResult.From(Resolve(Call("a@b.co")), rule, isFunctionCall: true);
        Assert.True(pass.Valid);
        Assert.Null(pass.Message);
    }

    [Fact]
    public void InjectedEnvironmentReachesTheHandler()
    {
        FunctionEnvironment? seen = null;
        var functions = new PureFunctions(new(Culture, Zone, new Clock()));
        functions.Register(Basic, "email", (environment, args) =>
        {
            seen = environment;
            return EmailFunction.Evaluate(environment, args);
        });
        var result = Resolve(Call("a@b.co"), functions);
        Assert.Equal("de-DE", seen!.Locale.Name);
        Assert.Equal(Zone, seen.TimeZone);
        Assert.Equal(DateTimeOffset.UnixEpoch, seen.Clock.GetUtcNow());
        Assert.True(ValidationResult.Boolean(result));
    }

    [Fact]
    public void BoundAddressReevaluatesOnModelWrite()
    {
        using var model = new SurfaceData(JsonNode.Parse("""{"email":"not-an-email"}""")!.AsObject());
        var functions = Registry();
        var call = JsonNode.Parse("""{"@call":"email","args":{"value":{"@path":"/email"}}}""")!;
        var evaluator = new Evaluation(model, new("/"), Basic, functions);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Invalid), evaluator.Resolve(call)));
        using (model.Watch(Assert.Single(evaluator.Dependencies), () =>
                   Assert.True(ValidationResult.Boolean(new Evaluation(model, new("/"), Basic, functions).Resolve(call)))))
        {
            Assert.True(model.Write("/email", "user@example.com"));
        }
        Assert.True(model.Write("/email", "still not one"));
        Assert.False(ValidationResult.Boolean(new Evaluation(model, new("/"), Basic, functions).Resolve(call)));
    }

    [Fact]
    public void InputsBeyondTheSharedRuneCapAreInvalidWithoutError()
    {
        // The bounded matcher rejects values past 4096 runes instead of throwing.
        var capped = "a@" + new string('b', 4091) + ".co";
        Assert.Equal(4096, capped.EnumerateRunes().Count());
        Assert.True(JsonNode.DeepEquals(Valid(), Resolve(Call(capped))));
        Assert.False(ValidationResult.Boolean(Resolve(Call(capped + "x"))));
    }
}