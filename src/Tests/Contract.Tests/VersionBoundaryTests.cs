// Offline wire checks. Run with dotnet test Tests/Contract.Tests.
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Protocol;
using Xunit;

public sealed class VersionBoundaryTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Theory]
    [InlineData("""{"$ref":"#/$defs/Bounded"}""")]
    [InlineData("""{"properties":{"label":{"maxLength":4}}}""")]
    [InlineData("""{"not":{"required":["label"]}}""")]
    [InlineData("""{"properties":{"id":{"maxLength":4}}}""")]
    [InlineData("""{"properties":{"component":{"const":"Other"}}}""")]
    [InlineData("""{"properties":{"@catalogId":{"const":"other"}}}""")]
    public void FlattenNeverDropsUnrepresentableMixinConstraints(string mixin)
    {
        var source = System.Text.Json.Nodes.JsonNode.Parse("""
            {"catalogId":"local","protocolVersion":"1.0",
             "$defs":{"Bounded":{"properties":{"label":{"maxLength":4}}}},
             "components":{"Notice":{"properties":{"label":{"type":"string"}},"allOf":[]}}}
            """)!.AsObject();
        source["components"]!["Notice"]!["allOf"]!.AsArray().Add(System.Text.Json.Nodes.JsonNode.Parse(mixin));
        var schema = CatalogSchema.Read(source);
        Assert.Throws<FormatException>(() => CatalogDocuments.Validation(schema));
    }

    [Fact]
    public void PermissiveThemeRemovalIsConfinedToVersionOneCreation()
    {
        const string themed = """{"version":"1.0","createSurface":{"surfaceId":"s","theme":{"primaryColor":"red"},"dataModel":{"theme":"keep"}}}""";
        Assert.Throws<FormatException>(() => A2UIMessageParser.ParseLine(themed));
        var stream = string.Join('\n',
            themed.Replace("1.0", "0.9"),
            themed.Replace("primaryColor", "other").Replace("dataModel", "unknown"),
            """{"version":"1.0","updateComponents":{"surfaceId":"s","theme":{},"components":[]}}""",
            themed);
        var faults = new List<string>();
        var messages = A2UIMessageParser.ParseForRouter(stream, null, null, (message, _) => faults.Add(message),
            ignoreLegacyTheme: true);
        var accepted = Assert.IsType<VersionedEnvelope>(Assert.Single(messages));
        Assert.Equal(3, faults.Count);
        Assert.False(accepted.Body.ContainsKey("theme"));
        Assert.Equal("keep", (string?)accepted.Body["dataModel"]!["theme"]);
    }

    [Fact]
    public void VersionedDeleteNeverBecomesLegacyDelete()
    {
        var messages = A2UIMessageParser.Parse("""
            {"version":"1.0","deleteSurface":{"surfaceId":"a"}}
            {"deleteSurface":{"surfaceId":"a"}}
            """);
        Assert.Collection(messages,
            first => Assert.Equal(EnvelopeOperation.DeleteSurface, Assert.IsType<VersionedEnvelope>(first).Operation),
            second => Assert.Equal("a", Assert.IsType<DeleteSurfaceMessage>(second).SurfaceId));
    }

    [Theory]
    [InlineData("""{"version":null,"deleteSurface":{"surfaceId":"a"}}""")]
    [InlineData("""{"version":1.0,"deleteSurface":{"surfaceId":"a"}}""")]
    [InlineData("""{"version":"1.0","version":"1.0","deleteSurface":{"surfaceId":"a"}}""")]
    [InlineData("""{"deleteSurface":{"surfaceId":"a","surfaceId":"b"}}""")]
    [InlineData("""{"version":"1.0","deleteSurface":{"surfaceId":"a","extra":true}}""")]
    [InlineData("""{"version":"1.0","beginRendering":{"surfaceId":"a","root":"x"}}""")]
    [InlineData("""{"createSurface":{"surfaceId":"a"}}""")]
    [InlineData("""{"version":"1.0","updateDataModel":{"surfaceId":"a"}}""")]
    [InlineData("""{"version":"1.0","agentFunctionResponse":{"functionCallId":"a","value":null,"error":{}}}""")]
    public void InvalidEnvelopeIsDroppedWithoutLosingNextLine(string invalid)
    {
        var valid = """{"version":"1.0","updateDataModel":{"surfaceId":"next","path":"/a~0b~1c","value":null}}""";
        var result = Assert.IsType<VersionedEnvelope>(Assert.Single(A2UIMessageParser.Parse(invalid + "\n" + valid)));
        Assert.Equal("next", result.Body["surfaceId"]!.GetValue<string>());
        Assert.True(result.Body.ContainsKey("value"));
        Assert.Null(result.Body["value"]);
        var response = Assert.IsType<VersionedEnvelope>(A2UIMessageParser.ParseLine(
            """{"version":"1.0","agentFunctionResponse":{"functionCallId":"void","value":null}}"""));
        Assert.True(response.Body.ContainsKey("value"));
        foreach (var invalidCall in new[]
        {
            """{"version":"1.0","callRendererFunction":{"functionCallId":"x","callFunction":{"@call":"f"}}}""",
            """{"version":"1.0","callRendererFunction":{"functionCallId":"x","callFunction":{"@call":"f","catalogId":"c","args":[]}}}""",
            """{"version":"1.0","agentFunctionResponse":{"functionCallId":"x"}}""",
            """{"version":"1.0","agentFunctionResponse":{"functionCallId":"x","value":null,"error":{"code":"x","message":"y"}}}""",
        })
            Assert.Throws<FormatException>(() => A2UIMessageParser.ParseLine(invalidCall));
    }

    [Fact]
    public void PinnedLegacyMapKeepsRelativePathAndNestedValues()
    {
        output.WriteLine(new Receipt.ContractCase("core/message_processor_v0_8.yaml", "test_v08_data_model_update_path_and_value_map").Json());
        var fixture = Case("core/message_processor_v0_8.yaml", "test_v08_data_model_update_path_and_value_map");
        var model = new DataModelStore();
        var messages = fixture["messages"]!.AsArray().Select(message => A2UIMessageParser.ParseLine(message!.ToJsonString()));
        Assert.Collection(messages, start => Assert.IsType<BeginRenderingMessage>(start), message =>
        {
            var update = Assert.IsType<DataModelUpdateMessage>(message);
            model.ApplyDataModelUpdate(update.SurfaceId, update.Path, update.Contents);
        });
        Assert.True(JsonNode.DeepEquals(fixture["expect"]!["surfaces"]!["s_v08"]!["dataModel"], model.Read("s_v08", "/")));
    }

    [Theory]
    [InlineData("core/message_processor_v0_8.yaml", "test_v08_multiple_conflicting_update_types_error")]
    [InlineData("core/message_processor_v1_0.yaml", "test_unsupported_protocol_version_error")]
    [InlineData("core/validator_v1_0.yaml", "test_v10_multiple_action_envelope_error")]
    [InlineData("core/validator_v1_0.yaml", "test_v10_invalid_json_pointer_path_error")]
    public void PinnedValidationNegativesAreRejectedAtWireBoundary(string suite, string name)
    {
        output.WriteLine(new Receipt.ContractCase(suite, name).Json());
        var fixture = Case(suite, name);
        var step = fixture["steps"] is JsonArray steps ? Assert.Single(steps)! : fixture;
        Assert.Equal("ValidationError", step["expectError"]!["category"]!.GetValue<string>());
        var input = Assert.Single(step["messages"]!.AsArray())!.ToJsonString();
        Assert.Throws<FormatException>(() => A2UIMessageParser.ParseLine(input));
    }

    private static JsonNode Case(string suite, string name)
    {
        var smoke = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "smoke.json")))!;
        return smoke[suite]!.AsArray().Single(item => item!["name"]!.GetValue<string>() == name)!;
    }
}
