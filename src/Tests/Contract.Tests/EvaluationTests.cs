// Offline evaluation checks. Run dotnet test Tests/Contract.Tests --filter FullyQualifiedName~EvaluationTests.
using System.Globalization;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Expressions;
using A2UI.WinUI.Hosting;
using Xunit;

public sealed class EvaluationTests
{
    private static PureFunctions Functions() => new(new(CultureInfo.InvariantCulture, TimeZoneInfo.Utc, TimeProvider.System));

    [Fact]
    public void ScopedTemplateReadsInnermostIndexAndOnlyItsOwnDependencies()
    {
        using var model = new SurfaceData(JsonNode.Parse("""{"title":"T","rows":[{"items":[{}, {"value":true}]}]}""")!.AsObject());
        var scope = new BindingScope("/").Item("rows", 0).Item("items", 1);
        var evaluator = new Evaluation(model, scope, PureFunctions.Basic, Functions());
        var call = JsonNode.Parse("""{"@call":"formatString","args":{"value":"${/title} ${@index()}: ${value} / ${missing}"}}""");
        Assert.Equal("T 1: true / ", evaluator.Resolve(call)!.GetValue<string>());
        Assert.True(evaluator.Dependencies.SetEquals(["/title", "/rows/0/items/1/value", "/rows/0/items/1/missing"]));
        call!["args"]!["value"] = "Total ${} USD";
        Assert.Throws<FormatException>(() => evaluator.Resolve(call));
        var row = new JsonObject { ["name"] = "Café", ["special"] = "\"\\\n\t" };
        Assert.True(model.Write("/rows/0/items/1", row));
        call["args"]!["value"] = "${.}";
        Assert.Equal("""{"name":"Café","special":"\"\\\n\t"}""", (string?)evaluator.Resolve(call));
        Assert.Contains(@"Caf\u00E9", row.ToJsonString());
    }

    [Fact]
    public void NestedTemplateUsesEnclosingCallCatalogAndNeverReinterpretsModelData()
    {
        var functions = Functions();
        functions.Register(PureFunctions.Basic, "probe", (_, args) => "basic:" + args["text"]!.GetValue<string>());
        functions.Register("custom", "probe", (_, _) => "wrong catalog");
        using var model = new SurfaceData(new JsonObject { ["name"] = "${probe()}" });
        var evaluator = new Evaluation(model, new BindingScope("/"), "custom", functions);
        var call = JsonNode.Parse("""{"@call":"formatString","args":{"value":"${probe(text: /name)}"}}""")!;
        call["catalogId"] = PureFunctions.Basic;
        Assert.Equal("basic:${probe()}", evaluator.Resolve(call)!.GetValue<string>());
    }

    [Fact]
    public void BooleanDeclarationsAreCatalogScopedAndDoNotRewriteModelOrUntypedArguments()
    {
        using var model = new SurfaceData(JsonNode.Parse("""{"check":{"valid":false,"code":"KEEP"}}""")!.AsObject());
        var functions = Functions();
        functions.Register("typed", "probe", (_, args) => args,
            dynamicBooleans: [("flag", false), ("optional", false), ("items", true)]);
        functions.Register("other", "probe", (_, args) => args);
        var call = JsonNode.Parse("""
            {"@call":"probe","args":{"flag":{"@path":"/check"},"raw":{"@path":"/check"},
             "items":[{"valid":"true"},true,"TRUE",0,null]}}
            """);
        var typed = new Evaluation(model, new("/"), "typed", functions).Resolve(call);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""
            {"flag":false,"raw":{"valid":false,"code":"KEEP"},"items":[false,true,true,false,false]}
            """), typed));
        var other = new Evaluation(model, new("/"), "other", functions).Resolve(call);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"valid":false,"code":"KEEP"}"""), other!["flag"]));
        Assert.True(JsonNode.DeepEquals(call!["args"]!["items"], other["items"]));
        call["args"]!["items"] = false;
        Assert.Throws<FormatException>(() => new Evaluation(model, new("/"), "typed", functions).Resolve(call));
    }

    [Fact]
    public void NullKeywordPreservesNullArgumentsAndEmptyInterpolation()
    {
        var text = Assert.IsType<Literal>(Assert.Single(ExpressionTemplate.Parse("a${null}b")));
        Assert.Equal("ab", text.Value);
        var call = Assert.IsType<Invocation>(Assert.Single(ExpressionTemplate.Parse("${probe(x: null)}")));
        Assert.Null(Assert.IsType<Literal>(call.Arguments["x"]).Value);
        Assert.IsType<Reference>(Assert.Single(ExpressionTemplate.Parse("${nullValue}")));
    }

    [Fact]
    public void NullExpressionArgumentReachesFunctionAsJsonNull()
    {
        var functions = Functions();
        functions.Register(PureFunctions.Basic, "probe", (_, args) => args);
        using var model = new SurfaceData(new JsonObject());
        var evaluator = new Evaluation(model, new("/"), PureFunctions.Basic, functions);
        var call = JsonNode.Parse("""{"@call":"formatString","args":{"value":"${probe(x: null)}"}}""");
        Assert.Equal("""{"x":null}""", evaluator.Resolve(call)!.GetValue<string>());
        call!["args"]!["value"] = "a${null}b";
        Assert.Equal("ab", evaluator.Resolve(call)!.GetValue<string>());
    }

    [Fact]
    public void LimitsApplyPerEvaluationAndDoNotPoisonTheNextRead()
    {
        using var data = new SurfaceData(new JsonObject { ["ok"] = "ready" });
        var functions = Functions();
        JsonNode? Resolve(JsonNode input) => new Evaluation(data, new("/"), PureFunctions.Basic, functions).Resolve(input);
        static JsonArray Paths(int count) => new(Enumerable.Range(0, count)
            .Select(i => new JsonObject { ["@path"] = "/" + i }).ToArray());
        static JsonNode Nested(int depth)
        {
            JsonNode input = JsonValue.Create(true);
            for (int i = 0; i < depth; i++) input = new JsonArray(input);
            return input;
        }
        Assert.Equal(257, Resolve(Paths(257))!.AsArray().Count);
        Assert.NotNull(Resolve(Nested(1000)));
        Assert.Equal("Expression limit exceeded.", Assert.Throws<FormatException>(() => Resolve(Nested(1001))).Message);
        Assert.Equal(4096, Resolve(new JsonArray(new JsonNode?[4096]))!.AsArray().Count);
        Assert.Equal(5000, Resolve(new JsonArray(new JsonNode?[5000]))!.AsArray().Count);
        Assert.Equal("ready", (string?)Resolve(new JsonObject { ["@path"] = "/ok" }));

        using var limited = new SurfaceData(new JsonObject(), new RendererLimits { MaxDynamicValueDepth = 2 });
        JsonNode? ResolveLimited(JsonNode input) => new Evaluation(limited, new("/"), PureFunctions.Basic, functions).Resolve(input);
        Assert.NotNull(ResolveLimited(Nested(2)));
        Assert.Throws<FormatException>(() => ResolveLimited(Nested(3)));
    }

    [Fact]
    public void TemplateSizeAndNodeLimitsRecoverOnTheNextParse()
    {
        Assert.Single(ExpressionTemplate.Parse(new string('x', 10000)));
        Assert.Equal("Template is too long.", Assert.Throws<FormatException>(() =>
            ExpressionTemplate.Parse(new string('x', 10001))).Message);
        var full = string.Concat(Enumerable.Repeat("${a}", 1000));
        Assert.Equal(1000, ExpressionTemplate.Parse(full).Count);
        Assert.Equal("Too many expressions.", Assert.Throws<FormatException>(() =>
            ExpressionTemplate.Parse(full + "${a}")).Message);
        Assert.Single(ExpressionTemplate.Parse("${ok}"));
    }

    [Fact]
    public void RegexChecksBeforeInitialModelStayInvalidAndRecover()
    {
        using var data = new SurfaceData(new());
        var call = JsonNode.Parse("""{"@call":"regex","args":{"pattern":"^[0-9]{5}$","value":{"@path":"/zip"}}}""")!;
        JsonNode? Read() => new Evaluation(data, new("/"), PureFunctions.Basic, Functions()).Resolve(call);
        Assert.False((bool)Read()!["valid"]!);
        Assert.True(data.Write("/zip", "98101"));
        Assert.True((bool)Read()!["valid"]!);
        Assert.True(data.Write("/zip", null));
        call["args"]!["pattern"] = "(?<=a)b";
        Assert.Throws<FormatException>(Read);
        call["args"]!.AsObject().Remove("value");
        Assert.Throws<FormatException>(Read);
    }

    [Fact]
    public void RegexLimitsCountScalarsAndBoundWorkPerMatch()
    {
        var scalar = char.ConvertFromUtf32(0x1F600);
        var pattern = string.Concat(Enumerable.Repeat(scalar, 256));
        Assert.True(RestrictedRegex.Matches(pattern, pattern));
        Assert.Equal("PATTERN_TOO_LONG", Assert.Throws<FormatException>(() =>
            RestrictedRegex.Matches(pattern + scalar, pattern)).Message);
        var input = new string('a', 4096);
        Assert.True(RestrictedRegex.Matches("a", input));
        Assert.False(RestrictedRegex.Matches("a", input + "a"));
        Assert.Throws<FormatException>(() => RestrictedRegex.Matches("a{65536}", "a"));
        Assert.True(RestrictedRegex.Matches("^a$", "a"));
    }

    [Theory]
    [InlineData("""{"@call":"@index"}""")]
    [InlineData("""{"@call":"openUrl","args":{"url":"https://example.org"}}""")]
    [InlineData("""{"@call":"formatString","args":{"value":"${openUrl(url: 'https://example.org')}"}}""")]
    [InlineData("""{"@path":"/large","@call":"probe"}""")]
    [InlineData("""{"@call":"formatString","catalogId":"unknown","args":{"value":"test"}}""")]
    public void InvalidOrUnsafePassiveExpressionFailsClosed(string input)
    {
        using var model = new SurfaceData(new JsonObject { ["large"] = new string('x', 40000) });
        var evaluator = new Evaluation(model, new BindingScope("/"), PureFunctions.Basic, Functions());
        Assert.Throws<FormatException>(() => evaluator.Resolve(JsonNode.Parse(input)));
    }
}
