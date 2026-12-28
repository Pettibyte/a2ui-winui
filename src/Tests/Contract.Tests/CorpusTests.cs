// Pinned full-corpus checks: dotnet test Tests/Contract.Tests -p:A2UICorpus=<absolute import directory>.
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Expressions;
using Xunit;

public sealed class CorpusTests(Xunit.Abstractions.ITestOutputHelper output)
{
#if A2UI_CORPUS
    private static readonly string Root = typeof(CorpusTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "A2UICorpus").Value!;

    private static JsonObject Lock => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "upstream.lock.json")))!.AsObject();

#endif
    public static IEnumerable<object[]> RendererIdentity()
    {
        using var stream = File.OpenRead(typeof(VersionedEnvelope).Assembly.Location);
        var digest = Convert.ToHexStringLower(SHA256.HashData(stream));
        // Keep each argument below xUnit's display truncation limit.
        yield return [digest[..32], digest[32..]];
    }

    [Theory]
    [MemberData(nameof(RendererIdentity))]
    public void LoadedRenderer(string first, string last)
    {
        output.WriteLine(new Receipt.Renderer(first + last).Json());
        Assert.Equal(first + last, string.Concat(RendererIdentity().Single()));
    }

#if A2UI_CORPUS
    [Fact]
    public void PinnedInputsMatchCommittedChecksumsAndCaseCounts()
    {
        var pin = Lock;
        foreach (var (path, expected) in pin["sha256"]!.AsObject())
        {
            using var stream = File.OpenRead(Path.Combine(Root, path));
            Assert.Equal(expected!.GetValue<string>(), Convert.ToHexStringLower(SHA256.HashData(stream)));
        }
        var suites = pin["suites"]!.AsObject();
        var index = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "case-index.json")))!.AsObject();
        Assert.Equal(suites.Count, index.Count);
        Assert.NotEmpty(index);
        foreach (var (suite, count) in suites)
        {
            var names = index[suite]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();
            Assert.Equal(count!.GetValue<int>(), names.Length);
            Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());
            Assert.DoesNotContain(names, string.IsNullOrWhiteSpace);
        }
    }

    public static IEnumerable<object[]> Expressions()
    {
        var cases = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "expressions.json")))!.AsArray();
        Assert.Equal(IntegrationEvidence.AcceptedRows("expressions"), cases.Count);
        for (var i = 0; i < cases.Count; i++)
            yield return [i, cases[i]!["name"]!.GetValue<string>(), cases[i]!.ToJsonString()];
    }

    [Theory]
    [MemberData(nameof(Expressions))]
    public void ExpressionSyntax(int ordinal, string name, string json)
    {
        output.WriteLine(new Receipt.Indexed(ordinal, name).Json());
        var test = JsonNode.Parse(json)!;
        Assert.Equal(name, test["name"]!.GetValue<string>());
        Assert.InRange(ordinal, 0, 104);
        var input = test["input"]!.GetValue<string>();
        if (test["expect_error"] is { } error)
        {
            Assert.Equal("ParseError", error["category"]!.GetValue<string>());
            var thrown = Assert.Throws<FormatException>(() => ExpressionTemplate.Parse(input));
            Assert.Contains(error["message"]!.GetValue<string>(), thrown.Message);
            return;
        }
        var actual = new JsonArray(ExpressionTemplate.Parse(input).Select(Project).ToArray());
        Assert.True(JsonNode.DeepEquals(test["expect"], actual), name);

        static JsonNode? Project(Expression expression) => expression switch
        {
            Literal literal => literal.Value is null ? null : System.Text.Json.JsonSerializer.SerializeToNode(literal.Value)!,
            Reference path => new JsonObject { ["path"] = path.Path },
            Invocation call => new JsonObject
            {
                ["call"] = call.Name, ["returnType"] = "any",
                ["args"] = new JsonObject(call.Arguments.Select(pair => KeyValuePair.Create<string, JsonNode?>(pair.Key, Project(pair.Value)))),
            },
            _ => throw new InvalidOperationException(),
        };
    }

    public static IEnumerable<object[]> BindingCases()
    {
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Root, "bindings.json")));
        var cases = document.RootElement;
        Assert.Equal(IntegrationEvidence.AcceptedRows("bindings"), cases.GetArrayLength());
        for (var i = 0; i < cases.GetArrayLength(); i++)
        {
            var json = cases[i].GetRawText();
            yield return [i, cases[i].GetProperty("name").GetString()!, BindingDigest(json), json];
        }
    }

    // A base64 SHA-256 fits in xUnit's 50-character display limit. Names alone can collide.
    private static string BindingDigest(string json) =>
        Convert.ToBase64String(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json)));

    // Observe resolved arguments, not the unimplemented Phase 2 function result.
    [Theory]
    [MemberData(nameof(BindingCases))]
    public void SharedBinding(int ordinal, string name, string digest, string json)
    {
        output.WriteLine(new Receipt.Binding(ordinal, name, digest).Json());
        Assert.InRange(ordinal, 0, 35);
        Assert.Equal(digest, BindingDigest(json));
        var test = JsonNode.Parse(json)!;
        Assert.Equal(name, test["name"]!.GetValue<string>());
        var seed = test["dataModel"]!.AsObject();
        var args = test["args"]!.AsObject();
        var path = args["value"]!["@path"]!.GetValue<string>();
        var expected = path switch
        {
            "/travelers" => seed["travelers"],
            "/amount" => seed["amount"],
            "/form/choices" => seed["form"]!["choices"],
            _ => throw new InvalidOperationException(path),
        };
        using var model = new A2UI.WinUI.DataModel.SurfaceData(seed);
        var functions = new PureFunctions(new(System.Globalization.CultureInfo.InvariantCulture, TimeZoneInfo.Utc, TimeProvider.System));
        var catalog = test["surface"]!["catalogId"]!.GetValue<string>();
        var evaluator = new Evaluation(model, new("/"), catalog, functions);
        var resolved = evaluator.Arguments(args);
        Assert.Equal(path, Assert.Single(evaluator.Dependencies));
        Assert.Equal(args.Select(p => p.Key), resolved.Select(p => p.Key));
        foreach (var pair in args)
            Assert.True(JsonNode.DeepEquals(pair.Key == "value" ? expected : pair.Value, resolved[pair.Key]), name);
    }

    public static IEnumerable<object[]> FormatCases()
    {
        var cases = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "format.json")))!.AsArray();
        Assert.Equal(IntegrationEvidence.AcceptedRows("format"), cases.Count);
        for (var i = 0; i < cases.Count; i++)
            yield return [i, cases[i]!["name"]!.GetValue<string>(), cases[i]!.ToJsonString()];
    }

    [Theory]
    [MemberData(nameof(FormatCases))]
    public void FormatString(int ordinal, string name, string json)
    {
        output.WriteLine(new Receipt.Indexed(ordinal, name).Json());
        Assert.InRange(ordinal, 0, 4);
        var test = JsonNode.Parse(json)!;
        Assert.Equal(name, test["name"]!.GetValue<string>());
        using var model = new A2UI.WinUI.DataModel.SurfaceData(null);
        var functions = new PureFunctions(new(System.Globalization.CultureInfo.InvariantCulture, TimeZoneInfo.Utc, TimeProvider.System));
        var defaultId = test["surface"] is { } surface ? surface["catalogId"]?.GetValue<string>() : PureFunctions.Basic;
        var evaluator = new Evaluation(model, new("/"), defaultId, functions);
        var call = new JsonObject { ["@call"] = test["function"]!.DeepClone(), ["args"] = test["args"]!.DeepClone() };
        if (test["catalogId"] is { } id) call["catalogId"] = id.DeepClone();
        Assert.True(JsonNode.DeepEquals(test["expect"], evaluator.Resolve(call)), name);
    }

    public static IEnumerable<object[]> RegexCases()
    {
        var cases = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "regex.json")))!.AsArray();
        Assert.Equal(IntegrationEvidence.AcceptedRows("regex"), cases.Count);
        for (var i = 0; i < cases.Count; i++)
            yield return [i, cases[i]!["name"]!.GetValue<string>(), cases[i]!.ToJsonString()];
    }

    [Theory]
    [MemberData(nameof(RegexCases))]
    public void RegexDialect(int ordinal, string name, string json)
    {
        output.WriteLine(new Receipt.Indexed(ordinal, name).Json());
        var test = JsonNode.Parse(json)!;
        Assert.InRange(ordinal, 0, 28);
        Assert.Equal(name, test["name"]!.GetValue<string>());
        using var model = new A2UI.WinUI.DataModel.SurfaceData(null);
        var functions = new PureFunctions(new(System.Globalization.CultureInfo.InvariantCulture, TimeZoneInfo.Utc, TimeProvider.System));
        var evaluator = new Evaluation(model, new("/"), PureFunctions.Basic, functions);
        var call = new JsonObject { ["@call"] = test["function"]!.DeepClone(), ["args"] = test["args"]!.DeepClone() };
        if (test["expectError"] is { } error)
        {
            Assert.Equal("ExpressionError", error["category"]!.GetValue<string>());
            Assert.Equal(error["message"]!.GetValue<string>(), Assert.Throws<FormatException>(() => evaluator.Resolve(call)).Message);
        }
        else Assert.True(JsonNode.DeepEquals(test["expect"], evaluator.Resolve(call)), name);
    }

    public static IEnumerable<object[]> Topologies()
    {
        var cases = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "topology.json")),
            documentOptions: new() { MaxDepth = 128 })!.AsArray();
        Assert.Equal(IntegrationEvidence.AcceptedRows("topology"), cases.Count);
        for (var i = 0; i < cases.Count; i++)
        {
            var test = cases[i]!["case"]!;
            yield return [i, test["name"]!.GetValue<string>(), test.ToJsonString(new() { MaxDepth = 128 })];
        }
    }

    [Theory]
    [MemberData(nameof(Topologies))]
    public void Topology(int ordinal, string name, string json)
    {
        output.WriteLine(new Receipt.Indexed(ordinal, name).Json());
        var test = JsonNode.Parse(json, documentOptions: new() { MaxDepth = 128 })!;
        Assert.InRange(ordinal, 0, 48);
        Assert.Equal(name, test["name"]!.GetValue<string>());
        var step = Assert.Single(test["steps"]!.AsArray())!;
        var validator = new TopologyValidator();
        void Validate()
        {
            foreach (var line in step["messages"]!.AsArray())
                validator.Accept(A2UIMessageParser.ParseLine(line!.ToJsonString())!);
        }
        if (step["expectError"] is not { } expected)
        {
            Validate();
            return;
        }
        var error = Assert.Throws<FormatException>(Validate);
        if (expected is JsonValue) Assert.Contains(expected.GetValue<string>(), error.Message);
        else
        {
            Assert.All(expected.AsObject(), p => Assert.Contains(p.Key, new[] { "category", "message" }));
            if (expected["message"] is { } message) Assert.Contains(message.GetValue<string>(), error.Message);
            if (expected["category"]?.GetValue<string>() == "RecursionError")
                Assert.Contains("Global recursion limit exceeded", error.Message);
            else Assert.Equal("ValidationError", expected["category"]!.GetValue<string>());
        }
    }

    public static IEnumerable<object[]> Examples()
    {
        var files = Lock["sha256"]!.AsObject().Select(pair => pair.Key)
            .Where(path => path.StartsWith("catalogs/basic/v1/examples/", StringComparison.Ordinal)).ToArray();
        Assert.Equal(Lock["examples"]!.GetValue<int>(), files.Length);
        return files.Select(path => new object[] { Path.GetFileName(path) });
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void BasicExampleEnvelopes(string file)
    {
        output.WriteLine(new Receipt.Parse(file).Json());
        var path = "catalogs/basic/v1/examples/" + file;
        var messages = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, path)))!["messages"]!.AsArray();
        Assert.NotEmpty(messages);
        var parsed = A2UIMessageParser.Parse(string.Join('\n', messages.Select(line => line!.ToJsonString()))).ToArray();
        Assert.Equal(messages.Count, parsed.Length);
        for (var i = 0; i < parsed.Length; i++)
        {
            var envelope = Assert.IsType<VersionedEnvelope>(parsed[i]);
            var operation = messages[i]!.AsObject().Single(pair => pair.Key != "version");
            Assert.Equal(operation.Key, envelope.Operation switch
            {
                EnvelopeOperation.CreateSurface => "createSurface",
                EnvelopeOperation.DeleteSurface => "deleteSurface",
                EnvelopeOperation.UpdateComponents => "updateComponents",
                EnvelopeOperation.UpdateDataModel => "updateDataModel",
                EnvelopeOperation.CallRendererFunction => "callRendererFunction",
                EnvelopeOperation.AgentFunctionResponse => "agentFunctionResponse",
                _ => throw new InvalidOperationException(),
            });
            Assert.True(JsonNode.DeepEquals(operation.Value, envelope.Body));
        }
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void BasicExampleComponentSchemas(string file)
    {
        output.WriteLine(new Receipt.Schema(file).Json());
        var path = "catalogs/basic/v1/examples/" + file;
        var messages = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, path)))!["messages"]!.AsArray();
        Assert.NotEmpty(messages);
        var schema = new BasicSchema(A2UI.WinUI.Expressions.PureFunctions.Basic);
        foreach (var message in messages)
        {
            var body = message!.AsObject().Single(pair => pair.Key != "version").Value!;
            if (body["components"] is not JsonArray components) continue;
            foreach (var component in components)
                Assert.True(schema.Component(component!.AsObject()), $"{path}: {component["id"]} ({component["component"]})");
        }
    }
#endif
}
