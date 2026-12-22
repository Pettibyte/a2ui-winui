using System.Text.Json.Nodes;
using A2UI.WinUI.Protocol;
using Xunit;

public sealed class HostCatalogTests
{

    [Theory]
    [InlineData("4", true)]
    [InlineData("4.0", true)]
    [InlineData("4e0", true)]
    [InlineData("40e-1", true)]
    [InlineData("4.5", false)]
    [InlineData("4.00000000000000000000001", false)]
    [InlineData("1e-100", false)]
    public void IntegerUsesDecimalValue(string number, bool accepted)
    {
        var schema = CatalogSchema.Read(new(), "app");
        Assert.Equal(accepted, schema.Matches(Parse("""{"type":"integer"}"""), JsonNode.Parse(number), new BasicSchema(null)));
    }

    private const string ExampleId = "https://example.invalid/catalogs/example.json";
    private static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();

    private static string ExampleDocument(string catalogId = ExampleId) => $$"""
        {
          "catalogId": "{{catalogId}}",
          "protocolVersion": "1.0",
          "components": {
            "Frame": {
              "type": "object",
              "properties": {
                "component": { "const": "Frame" },
                "heading": { "$ref": "common_types.json#/$defs/Child" },
                "body": { "$ref": "common_types.json#/$defs/ChildList" }
              },
              "required": ["component", "heading", "body"]
            },
            "Caption": {
              "type": "object",
              "properties": {
                "component": { "const": "Caption" },
                "text": { "$ref": "common_types.json#/$defs/DynamicString" }
              },
              "required": ["component", "text"]
            }
          }
        }
        """;


    [Theory]
    [InlineData("""{"catalogId":"x","components":{}}""", "protocolVersion")]
    [InlineData("""{"catalogId":"x","protocolVersion":"0.9","components":{}}""", "protocolVersion")]
    [InlineData("""{"catalogId":"x","protocolVersion":10,"components":{}}""", "protocolVersion")]
    [InlineData("""{"catalogId":"x","protocolVersion":"1.0","components":{},"extra":1}""", "Unsupported root key")]
    [InlineData("""{"catalogId":"x","protocolVersion":"1.0","components":[]}""", "components must be an object")]
    [InlineData("""{"catalogId":5,"protocolVersion":"1.0"}""", "catalogId")]
    [InlineData("""{"protocolVersion":"1.0"}""", "catalogId")]
    [InlineData("""{"catalogId":"x","protocolVersion":"1.0","title":5}""", "title must be a string")]
    [InlineData("""{"catalogId":"x","protocolVersion":"1.0","metadata":{"other":1}}""", "metadata")]
    [InlineData("""{"catalogId":"x","protocolVersion":"1.0","$defs":[]}""", "$defs must be an object")]
    public void DocumentShapeRejections(string document, string fragment)
    {
        var error = Assert.Throws<ArgumentException>(() => HostCatalogDocument.Read(Parse(document)));
        Assert.Contains(fragment, error.Message);
    }


    [Theory]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Other"},"a":{"$ref":"common_types.json#/$defs/DynamicString"}},"required":["component"]}""", "matching the catalog entry name")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame","description":"extra"},"a":{"$ref":"common_types.json#/$defs/DynamicString"}},"required":["component"]}""", "matching the catalog entry name")]
    [InlineData("""{"type":"string","properties":{"component":{"const":"Frame"}},"required":["component"]}""", "type must be \"object\"")]
    [InlineData("""{"type":"object","anyOf":[],"properties":{"component":{"const":"Frame"}},"required":["component"]}""", "unsupported key 'anyOf'")]
    [InlineData("""{"type":"object","oneOf":[],"properties":{"component":{"const":"Frame"}},"required":["component"]}""", "unsupported key 'oneOf'")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"type":"string","id":"x"}},"required":["component"]}""", "unsupported keyword 'id'")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"@catalogId":{"type":"string"}},"required":["component"]}""", "envelope property '@catalogId'")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"id":{"type":"string"}},"required":["component"]}""", "envelope property 'id'")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"type":"number","maximum":"3"}},"required":["component"]}""", "maximum must be a number")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"type":"string","minLength":-1}},"required":["component"]}""", "minLength must be a nonnegative integer")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"type":"string","format":"unsupported"}},"required":["component"]}""", "format is unsupported")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"if":{"type":"string"}}},"required":["component"]}""", "requires both if and then")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"not":{"type":"string"}}},"required":["component"]}""", "unsupported keyword 'not'")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"type":"array","minItems":-1}},"required":["component"]}""", "minItems must be a nonnegative integer")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"$ref":"https://example.com/other.json#/$defs/X"}},"required":["component"]}""", "allowed common_types.json")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"$ref":"common_types.json#/$defs/ComponentCommon"}},"required":["component"]}""", "allowed common_types.json")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"$ref":"#/components/Caption"}},"required":["component"]}""", "allowed common_types.json")]
    [InlineData("""{"type":"object","properties":{"component":{"const":"Frame"},"a":{"$ref":"#/$defs/Missing"}},"required":["component"]}""", "local leaf definition")]
    [InlineData("""{"type":"object","allOf":[{"$ref":"common_types.json#/$defs/ComponentCommon"}],"properties":{"component":{"const":"Frame"}},"required":["component"]}""", "not an allowed common trait")]
    [InlineData("""{"type":"object","allowedParents":["Surface","Surface"],"properties":{"component":{"const":"Frame"}},"required":["component"]}""", "must not repeat")]
    public void ComponentRejections(string component, string fragment)
    {
        var document = Parse("""{"catalogId":"x","protocolVersion":"1.0","components":{"Frame":FRAME}}""".Replace("FRAME", component));
        var error = Assert.Throws<ArgumentException>(() => HostCatalogDocument.Read(document));
        Assert.Contains(fragment, error.Message);
    }


    [Fact]
    public void ValidComponentWithTraitMetadataAndCompositionConstraintsRegisters()
    {
        var document = Parse("""
            {"catalogId":"x","protocolVersion":"1.0","components":{"Frame":{
              "type":"object",
              "allOf":[{"$ref":"common_types.json#/$defs/Checkable"}],
              "allowedParents":["Surface"],"allowedChildren":["Caption"],
              "metadata":{"extensions":{"org_example":{"theme":"dark"}}},
              "properties":{"component":{"const":"Frame"},"a":{"$ref":"common_types.json#/$defs/DynamicString"}},
              "required":["component"]}}}
            """);
        var schema = HostCatalogDocument.Read(document);
        var frame = schema.Components["Frame"]!.AsObject();
        Assert.Equal("object", frame["type"]!.GetValue<string>());
        var declaration = document["components"]!["Frame"]!.AsObject();
        declaration.Remove("required");
        Assert.Throws<ArgumentException>(() => HostCatalogDocument.Read(document));
        declaration["required"] = new JsonArray("component");
        declaration["properties"]!["a"] = Parse("""{"type":"string","pattern":"["}""");
        Assert.Throws<ArgumentException>(() => HostCatalogDocument.Read(document));
        // CatalogSchema keeps the authored composition constraints for the graph checks.
        Assert.NotNull(frame["allowedParents"]);
    }


    [Fact]
    public void SurfaceComponentNameIsReserved()
    {
        var document = Parse("""
            {"catalogId":"x","protocolVersion":"1.0","components":{
              "Surface":{"type":"object","properties":{"component":{"const":"Surface"}},"required":["component"]}}}
            """);
        var error = Assert.Throws<ArgumentException>(() => HostCatalogDocument.Read(document));
        Assert.Contains("reserved", error.Message);
    }


    [Theory]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"},"args":{"type":"object","properties":{"v":{"type":"string"}},"required":["v"]}},"required":["@call","args"],"returnType":"string"}""", null)]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"Other"}},"required":["@call"],"returnType":"string"}""", "matching the catalog entry name")]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"}},"returnType":"string"}""", "required")]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"}},"required":["value"],"returnType":"string"}""", "must contain")]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"},"extra":{"type":"string"}},"required":["@call"],"returnType":"string"}""", "may only describe")]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"}},"required":["@call"]}""", "returnType")]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"}},"required":["@call"],"returnType":"integer"}""", "returnType")]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"}},"required":["@call"],"returnType":"string","allowedCallers":"admin"}""", "allowedCallers")]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"}},"required":["@call"],"returnType":"string","requiresUserActivation":"yes"}""", "requiresUserActivation")]
    [InlineData("""{"type":"object","properties":{"@call":{"const":"ping"}},"required":["@call"],"returnType":"string","maximum":3}""", "unsupported key")]
    public void FunctionRejections(string definition, string? fragment)
    {
        var document = Parse("""{"catalogId":"x","protocolVersion":"1.0","functions":{"ping":DEFINITION}}""".Replace("DEFINITION", definition));
        if (fragment is null) { HostCatalogDocument.Read(document); return; }
        var error = Assert.Throws<ArgumentException>(() => HostCatalogDocument.Read(document));
        Assert.Contains(fragment, error.Message);
    }


    [Fact]
    public void UserActivationRequiresRendererOnly()
    {
        var document = Parse("""
            {"catalogId":"x","protocolVersion":"1.0","functions":{"ping":{
              "type":"object","properties":{"@call":{"const":"ping"}},"required":["@call"],
              "returnType":"string","allowedCallers":"agentOnly","requiresUserActivation":true}}}
            """);
        var error = Assert.Throws<ArgumentException>(() => HostCatalogDocument.Read(document));
        Assert.Contains("requiresUserActivation requires rendererOnly", error.Message);
    }


    [Theory]
    [InlineData("""{"catalogId":"x","protocolVersion":"1.0","$defs":{"anyFunction":{"oneOf":[]}}}""", "anyComponent")]
    [InlineData("""{"catalogId":"x","protocolVersion":"1.0","components":{"Caption":{"type":"object","properties":{"component":{"const":"Caption"}},"required":["component"]}},"$defs":{"anyComponent":{"oneOf":[{"$ref":"#/components/Missing"}],"discriminator":{"propertyName":"component"}},"anyFunction":{"oneOf":[]}}}""", "missing components entry")]
    [InlineData("""{"catalogId":"x","protocolVersion":"1.0","components":{"Caption":{"type":"object","properties":{"component":{"const":"Caption"}},"required":["component"]}},"$defs":{"anyComponent":{"oneOf":[]},"anyFunction":{"oneOf":[]}}}""", "must declare discriminator")]
    [InlineData("""{"catalogId":"x","protocolVersion":"1.0","$defs":{"anyComponent":{"oneOf":[],"discriminator":{"propertyName":"component"}},"anyFunction":{"oneOf":[{"$ref":"https://example.com/x.json#/$defs/F"}]}}}""", "top-level functions entry")]
    [InlineData("""{"catalogId":"x","protocolVersion":"1.0","$defs":{"anyComponent":{"oneOf":[],"discriminator":{"propertyName":"component"}},"anyFunction":{"oneOf":[]},"Token":{"type":"object","properties":{"component":{"const":"Frame"}}}}}""", "must not define a component schema")]
    public void DefsRejections(string document, string fragment)
    {
        var error = Assert.Throws<ArgumentException>(() => HostCatalogDocument.Read(Parse(document)));
        Assert.Contains(fragment, error.Message);
    }


    [Fact]
    public void SelectorsCannotHideComponentOrFunctionDeclarations()
    {
        var document = Parse(ExampleDocument());
        var defs = Parse("""
            {"anyComponent":{"oneOf":[{"$ref":"#/components/Frame"}],"discriminator":{"propertyName":"component"}},
             "anyFunction":{"not":{}}}
            """);
        document["$defs"] = defs;
        Assert.Contains("anyComponent", Assert.Throws<ArgumentException>(() => HostCatalogDocument.Read(document)).Message);
        defs["anyComponent"]!["oneOf"]!.AsArray().Add(Parse("""{"$ref":"#/components/Caption"}"""));
        Assert.Equal(2, HostCatalogDocument.Read(document).Components.Count);
        document["functions"] = Parse("""
            {"ping":{"type":"object","properties":{"@call":{"const":"ping"}},"required":["@call"],"returnType":"string"}}
            """);
        Assert.Contains("anyFunction", Assert.Throws<ArgumentException>(() => HostCatalogDocument.Read(document)).Message);
    }
}
