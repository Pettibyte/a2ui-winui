using System.Text.Json.Nodes;
using A2UI.WinUI.Protocol;
using Xunit;

public sealed class StrictCatalogTests
{
    private static CatalogSchema JsonBasic() => CatalogSchema.Read(BasicSchema.Builtin.AsObject(), "json-basic");

    private static JsonArray Message(string checks, string? value = null)
    {
        var boundValue = value ?? """{"@path":"/name"}""";
        return JsonNode.Parse($$"""
            [{
              "version":"1.0",
              "createSurface":{
                "surfaceId":"s",
                "catalogId":"json-basic",
                "components":[{
                  "id":"root",
                  "component":"TextField",
                  "label":"Name",
                  "value":{{boundValue}},
                  "@checks":[{{checks}}]
                }]
              }
            }]
            """)!.AsArray();
    }

    private static SurfaceFault? Validate(string checks, string? value = null) =>
        new DocumentValidator([JsonBasic()]).AcceptBatch(Message(checks, value), strict: true);

    [Fact]
    public void StrictOpenUrlRequiresUriAndRelaxedValidationStillChecksOtherFormats()
    {
        var catalog = A2UI.WinUI.Rendering.NativeCatalog.Create(new(), [A2UI.WinUI.Hosting.BasicCatalog.V1], null);
        var surface = catalog.Capture("s", A2UI.WinUI.Expressions.PureFunctions.Basic);
        var button = JsonNode.Parse("""
            {"id":"root","component":"Button","child":"label",
             "action":{"functionCall":{"@call":"openUrl","args":{"url":"not a uri"}}}}
            """)!.AsObject();
        Assert.Throws<SurfaceFault>(() => surface.Normalize(button, 0, true));
        // In permissive mode the navigation policy reports URL_BLOCKED at activation.
        surface.Normalize(button, 0, false);
        button["action"]!["functionCall"]!["args"]!["url"] = "https://example.org/";
        surface.Normalize(button, 0, true);

        var schema = JsonBasic();
        var date = JsonNode.Parse("""{"type":"string","format":"date"}""")!;
        var invalid = JsonValue.Create("invalid");
        Assert.False(schema.Matches(date, invalid, new BasicSchema("json-basic"), deferredUri: invalid));
    }

    [Fact]
    public void JsonLoadedV10ValidatesNormalizedCheckRules()
    {
        foreach (var rule in new[]
                 {
                     """{"condition":true}""",
                     """{"condition":{"@path":"/valid"},"bogus":1}""",
                     """{"condition":{"path":"/valid"}}""",
                     """{"message":"missing condition"}""",
                 })
            Assert.NotNull(Validate(rule));

        foreach (var rule in new[]
                 {
                     """{"condition":{"@path":"/valid"}}""",
                     """{"condition":{"@call":"required","args":{"value":{"@path":"/name"}}},"message":"Required"}""",
                 })
            Assert.Null(Validate(rule));
        LegacyLiteralCheckRemainsAccepted();
    }

    [Fact]
    public void JsonLoadedV10RejectsUnknownFunctionCallKeys()
    {
        const string validCheck = """{"condition":{"@path":"/valid"}}""";
        foreach (var value in new[]
                 {
                     """{"@call":"required","args":{"value":{"@path":"/name"}},"bogus":1}""",
                     """{"@call":"required","args":{"value":{"@path":"/name"}},"returnType":"boolean"}""",
                     """{"call":"required","args":{"value":{"@path":"/name"}}}""",
                     """{"path":"/name"}""",
                 })
            Assert.NotNull(Validate(validCheck, value));

        Assert.Null(Validate(validCheck,
            """{"@call":"required","args":{"value":{"@path":"/name"}}}"""));
    }

    private static void LegacyLiteralCheckRemainsAccepted()
    {
        var catalog = CatalogSchema.Read(JsonNode.Parse("""
            {
              "catalogId":"legacy",
              "protocolVersion":"v0.9",
              "$defs":{
                "CheckRule":{
                  "type":"object",
                  "properties":{"condition":{"type":"boolean"},"message":{"type":"string"}},
                  "required":["condition"],
                  "additionalProperties":false
                },
                "LegacyBinding":{
                  "type":"object",
                  "properties":{"path":{"type":"string"}},
                  "required":["path"],
                  "additionalProperties":false
                }
              },
              "components":{
                "TextField":{
                  "type":"object",
                  "properties":{
                    "label":{"type":"string"},
                    "value":{"oneOf":[{"type":"string"},{"$ref":"#/$defs/LegacyBinding"}]},
                    "checks":{"type":"array","items":{"$ref":"#/$defs/CheckRule"}}
                  },
                  "required":["label","value"]
                }
              }
            }
            """)!.AsObject(), "legacy", "v0.9");
        var messages = JsonNode.Parse("""
            [
              {"beginRendering":{"surfaceId":"legacy","root":"root"}},
              {"surfaceUpdate":{"surfaceId":"legacy","components":[{
                "id":"root",
                "component":{"TextField":{
                  "label":"Name","value":{"path":"/name"},
                  "checks":[{"condition":true,"message":"Required"}]
                }}
              }]}}
            ]
            """)!.AsArray();
        Assert.Null(new LegacyDocumentValidator(catalog).AcceptBatch(messages));
    }

    [Fact]
    public void V10DynamicValueKeepsBareLiteralObjects()
    {
        var common = new BasicSchema("json-basic", (_, _) => true);
        foreach (var literal in new[]
                 {
                     """{"path":"/var/log/system.log","call":"audit"}""",
                     """{"path":"/name"}""",
                     """{"call":"required"}""",
                 })
        {
            var value = JsonNode.Parse(literal);
            Assert.True(common.Common("DynamicValue", value));
            Assert.False(common.Common("DataBinding", value));
            Assert.False(common.Common("FunctionCall", value));
        }
    }
}
