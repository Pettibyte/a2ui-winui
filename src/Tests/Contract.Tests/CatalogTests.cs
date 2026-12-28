// Pinned declaration, schema and selection tests. Run with -p:A2UICorpus=<verified import>.
#if A2UI_CORPUS
using System.Reflection;
using System.Text.Json.Nodes;
using A2UI.WinUI.Expressions;
using A2UI.WinUI.Protocol;
using Xunit;

public sealed class CatalogTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly string Root = typeof(CatalogTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "A2UICorpus").Value!;
    private static JsonNode Read(string path) => JsonNode.Parse(File.ReadAllText(Path.Combine(Root, path)), documentOptions: new() { MaxDepth = 128 })!;
    private static readonly JsonArray Cases = Read("contracts.json").AsArray();
    public static IEnumerable<object[]> Rows() => Cases.Select((row, index) => new object[] { index, row!["case"]!["name"]!.GetValue<string>() });

    private static void Function(JsonNode test)
    {
        if ((string?)test["action"] == "validate")
        {
            var validator = new DocumentValidator([CatalogSchema.Read(BasicSchema.Builtin, "basic")]);
            foreach (var step in test["steps"]!.AsArray())
            {
                var problem = validator.AcceptBatch(step!["payload"]!.AsArray(), true);
                Assert.Equal((string?)step["expectError"]!["category"], problem?.Category);
                Assert.Equal("/components/0/text/args/value", problem!.Path);
            }
            return;
        }
        var functions = new PureFunctions(new(System.Globalization.CultureInfo.InvariantCulture, TimeZoneInfo.Utc, TimeProvider.System));
        var supported = new HashSet<string>(StringComparer.Ordinal);
        int invoked = 0;
        if (test["catalogPaths"] is JsonArray paths)
            foreach (var path in paths)
            {
                var schema = CatalogSchema.Read(Read((string)path!).AsObject(), defaultVersion: "v0.9");
                if (schema.Version != "1.0") continue;
                supported.Add(schema.Id);
                foreach (var (name, spec) in schema.Functions)
                    if ((string?)spec!["allowedCallers"] == "agentOnly")
                        functions.Register(schema.Id, name, (_, _) => ++invoked, Callers.AgentOnly);
            }
        else supported.Add(PureFunctions.Basic);
        using var data = new A2UI.WinUI.DataModel.SurfaceData(test["dataModel"] as JsonObject);
        var evaluator = new Evaluation(data, new("/"), test["surface"] == null ? PureFunctions.Basic :
            (string?)test["surface"]!["catalogId"], functions) { AvailableCatalogs = supported };
        var call = new JsonObject { ["@call"] = test["function"]!.DeepClone(), ["args"] = test["args"]!.DeepClone() };
        if (test["catalogId"] != null) call.Add("catalogId", test["catalogId"]!.DeepClone());
        if (test["expectError"] is { } expected)
        {
            var error = Record.Exception(() => evaluator.Resolve(call));
            Assert.NotNull(error);
            Assert.Equal((string?)expected["category"], error switch
            {
                SurfaceFault fault => fault.Category,
                FormatException => "ExpressionError",
                _ => throw error,
            });
            if (expected["message"] != null) Assert.Contains((string)expected["message"]!, error.Message);
            Assert.Equal(0, invoked);
        }
        else Assert.Equal((bool)test["expect"]!, ValidationResult.Boolean(evaluator.Resolve(call)));
    }

    [Theory, MemberData(nameof(Rows))]
    public void Schema(int ordinal, string name)
    {
        output.WriteLine(new Receipt.Indexed(ordinal, name).Json());
        var t = Cases[ordinal]!["case"]!;
        Assert.Equal(name, t["name"]!.GetValue<string>());
        if ((string?)Cases[ordinal]!["suite"] == "core/functions.yaml") { Function(t); return; }
        if (t["action"]!.GetValue<string>() == "validate")
        {
            if ((string?)Cases[ordinal]!["suite"] == "core/validator_v0_8.yaml")
            {
                var authored = t["catalog"] ?? Read("specification/v0_8/json/standard_catalog_definition.json");
                var legacy = new LegacyDocumentValidator(CatalogSchema.Read(authored.AsObject(), "legacy", "v0.8"));
                foreach (var step in t["steps"]!.AsArray())
                {
                    var fault = legacy.AcceptBatch(step!["messages"]!.AsArray());
                    var expected = step["expectError"];
                    if (expected == null) { Assert.Null(fault); continue; }
                    Assert.NotNull(fault);
                    if (expected is JsonValue literal) Assert.Contains(literal.GetValue<string>(), fault.Message);
                    else
                    {
                        Assert.Equal((string?)expected["category"], fault.Category);
                        if (expected["message"] is JsonValue part) Assert.Contains(part.GetValue<string>(), fault.Message);
                    }
                }
                return;
            }
            var schemas = new List<CatalogSchema> { CatalogSchema.Read(BasicSchema.Builtin) };
            if (t["catalog"] is JsonObject inline) schemas.Add(CatalogSchema.Read(inline));
            foreach (var path in t["catalogPaths"]?.AsArray() ?? [])
            {
                var declared = CatalogSchema.Read(Read((string)path!).AsObject());
                if (schemas.All(s => s.Id != declared.Id)) schemas.Add(declared);
            }
            var validator = new DocumentValidator(schemas);
            foreach (var step in t["steps"]!.AsArray())
            {
                var expected = step!["expectError"];
                var fault = validator.AcceptBatch(step["messages"]!.AsArray(), (bool?)t["strictMode"] == true);
                if (expected == null) { Assert.Null(fault); continue; }
                Assert.NotNull(fault);
                Assert.Equal((string?)expected["category"], fault.Category);
                if (expected["details"] != null) Assert.True(JsonNode.DeepEquals(expected["details"], fault.Details));
                if (expected["message"] != null) Assert.Contains((string)expected["message"]!, fault.Message);
                if (expected["surfaceId"] != null) Assert.Equal((string?)expected["surfaceId"], validator.SurfaceId);
                if (expected["path"] != null) Assert.Equal((string?)expected["path"], fault.Path);
                if (expected["rendererError"] is JsonObject envelope)
                {
                    var actual = fault.RendererError(validator.SurfaceId!);
                    Assert.Contains((string)envelope["error"]!["message"]!, (string)actual["error"]!["message"]!);
                    actual["error"]!["message"] = envelope["error"]!["message"]!.DeepClone();
                    Assert.True(JsonNode.DeepEquals(envelope, actual), actual.ToJsonString());
                }
            }
            return;
        }
        if ((string?)t["action"] is "agent_to_renderer_schema" or "common_types_schema")
        {
            var version = (string)t["protocolVersion"]!;
            var actual = (string)t["action"]! == "agent_to_renderer_schema"
                ? WireSchemas.Messages(version) : WireSchemas.CommonTypes();
            // Object order is immaterial, but all arrays (including required and enum) are ordered here.
            var expected = Read((string)t["expectFile"]!);
            if (version == ProtocolVersions.V1)
            {
                var core = ((string)t["action"]! == "agent_to_renderer_schema"
                    ? actual["$defs"]!["Component"] : actual["$defs"]!["FunctionCall"])!;
                Assert.DoesNotContain("catalog.json#", core!.ToJsonString());
                Assert.Null(core!["unevaluatedProperties"]);
                if ((string)t["action"]! == "common_types_schema")
                {
                    var action = actual["$defs"]!["Action"]!;
                    Assert.All(action["oneOf"]!.AsArray(), branch =>
                        Assert.False(branch!["additionalProperties"]!.GetValue<bool>()));
                    var response = actual["$defs"]!["FunctionResponse"]!;
                    Assert.Equal(2, response["oneOf"]!.AsArray().Count);
                    var ordinary = actual["$defs"]!["FunctionCall"]!["allOf"]![1]!["oneOf"]![1]!;
                    Assert.False(ordinary["additionalProperties"]!.GetValue<bool>());
                    Assert.True(ordinary["properties"]!["args"]!["additionalProperties"]!.GetValue<bool>());
                }
            }
            Assert.True(JsonNode.DeepEquals(expected, actual), name);
            return;
        }
        if (t["action"]!.GetValue<string>() == "validate_common_type")
        {
            var schema = new BasicSchema("common", (_, _) => true);
            foreach (var step in t["steps"]!.AsArray())
            {
                var valid = schema.Common(t["definition"]!.GetValue<string>(), step!["value"]);
                Assert.True(valid == (step["expectError"] == null), step.ToJsonString());
                if (!valid) Assert.Equal("ValidationError", step["expectError"]!["category"]!.GetValue<string>());
            }
            return;
        }
        void Exercise()
        {
            if (t["action"]!.GetValue<string>() == "select_catalog") { Select(t); return; }
            var version = (string?)t["protocolVersion"] ?? "1.0";
            if ((string?)t["action"] == "to_json")
            {
                Assert.Equal("basic", (string?)t["builtinCatalog"]);
                Compare(Read((string)t["expectFile"]!), CatalogDocuments.Builtin(version).Export(), "");
                return;
            }
            var input = t["catalogPath"] is { } path ? Read(path.GetValue<string>()) : t["catalog"]!;
            var catalog = CatalogSchema.Read(input.AsObject(), t["catalogId"]?.GetValue<string>(), version);
            if ((string?)t["action"] == "validation_schema")
            {
                Compare(Read((string)t["expectFile"]!), CatalogDocuments.Validation(catalog), "");
                return;
            }
            if (t["action"]!.GetValue<string>() == "derive") catalog = catalog.Derive(t["args"]!.AsObject());
            if (t["action"]!.GetValue<string>() == "round_trip")
            {
                var serialized = JsonNode.Parse(catalog.Export().ToJsonString())!.AsObject();
                var roundTrip = CatalogSchema.Read(serialized, t["catalogId"]?.GetValue<string>(), version);
                Assert.True(JsonNode.DeepEquals(input, serialized));
                Assert.True(JsonNode.DeepEquals(catalog.Components, roundTrip.Components));
                Assert.True(JsonNode.DeepEquals(catalog.Functions, roundTrip.Functions));
            }
            if (t["expect"] is not JsonObject expected) return;
            var document = catalog.Export();
            foreach (var (key, value) in expected)
            {
                switch (key)
                {
                    case "components": case "functions":
                        var entries = key == "components" ? catalog.Components : catalog.Functions;
                        if (value is JsonArray names)
                            Assert.Equal(names.Select(n => n!.GetValue<string>()).Order(), entries.Select(p => p.Key).Order());
                        else Assert.True(JsonNode.DeepEquals(value, entries), key);
                        break;
                    case "absentKeys":
                        foreach (var missing in value!.AsArray()) Assert.False(document.ContainsKey(missing!.GetValue<string>()));
                        break;
                    case "componentMetadata":
                        foreach (var (type, metadata) in value!.AsObject())
                            Assert.True(JsonNode.DeepEquals(metadata, catalog.Components[type]!["metadata"]));
                        break;
                    case "validComponents": case "invalidComponents":
                        var schema = new BasicSchema(catalog.Id, (id, _) => id != catalog.Id, localFunctions: catalog.Functions);
                        foreach (var item in value!.AsArray())
                        {
                            var component = item!.AsObject();
                            bool valid = catalog.Id == PureFunctions.Basic ? schema.Component(component) :
                                catalog.Matches(catalog.Components[component["component"]!.GetValue<string>()]!, component, schema);
                            Assert.True(valid == (key == "validComponents"), component["id"]!.ToString());
                        }
                        break;
                    case "matchesBuiltinCatalog":
                        Assert.True(value!.GetValue<bool>());
                        var builtin = CatalogDocuments.Builtin(version);
                        Assert.Equal(builtin.Id, catalog.Id);
                        Assert.Equal(builtin.Version, catalog.Version);
                        Compare(builtin.Components, catalog.Components, "components");
                        Compare(builtin.Functions, catalog.Functions, "functions");
                        break;
                    case "selfContained":
                        Assert.True(value!.GetValue<bool>());
                        var resolved = CatalogDocuments.Validation(catalog);
                        CheckReferences(resolved, resolved);
                        break;
                    default:
                        Assert.True(document.ContainsKey(key) && JsonNode.DeepEquals(value, document[key]), key);
                        break;
                }
            }
        }
        if (t["expectError"] is not { } error) { Exercise(); return; }
        Assert.Equal("CatalogError", error["category"]!.GetValue<string>());
        var thrown = Assert.Throws<FormatException>(Exercise);
        if (error["message"] is { } message) Assert.Contains(message.GetValue<string>(), thrown.Message);
    }

    private static void Compare(JsonNode? expected, JsonNode? actual, string path)
    {
        if (JsonNode.DeepEquals(expected, actual)) return;
        if (expected is JsonObject obj && actual is JsonObject other)
        {
            foreach (var key in obj.Select(p => p.Key).Union(other.Select(p => p.Key)))
            {
                Assert.True(obj.ContainsKey(key) && other.ContainsKey(key), $"Key {path}/{key} expected={obj.ContainsKey(key)}");
                Compare(obj[key], other[key], path + "/" + key);
            }
            return;
        }
        if (expected is JsonArray a && actual is JsonArray b && a.Count == b.Count)
        {
            if (path.Split('/')[^1] is "enum" or "required")
                Assert.Equal(a.Select(x => x?.ToJsonString()).Order(), b.Select(x => x?.ToJsonString()).Order());
            else for (int i = 0; i < a.Count; i++) Compare(a[i], b[i], path + "/" + i);
            return;
        }
        Assert.Fail($"Mismatch at {path}: expected {expected}, got {actual}");
    }

    private static void CheckReferences(JsonNode? value, JsonNode local)
    {
        if (value is JsonArray array) foreach (var item in array) CheckReferences(item, local);
        if (value is not JsonObject obj) return;
        if (obj["$ref"] is JsonValue reference)
        {
            var parts = reference.GetValue<string>().Split('#');
            Assert.Equal("", parts[0]);
            JsonNode? target = local;
            foreach (var segment in parts[1].Split('/', StringSplitOptions.RemoveEmptyEntries)) target = target?[segment];
            Assert.NotNull(target);
        }
        foreach (var pair in obj) CheckReferences(pair.Value, local);
    }

    private static void Select(JsonNode test)
    {
        var args = test["args"]!;
        var surface = args["surface"]!;
        var supported = surface["supportedCatalogIds"]!.AsArray().ToDictionary(id => id!.GetValue<string>(),
            id => args["catalogs"]?[id!.GetValue<string>()]?["protocolVersion"]?.GetValue<string>() ?? "1.0");
        string last = "";
        void Resolve(string? id) => last = CatalogSchema.Select(surface["id"]!.GetValue<string>(),
            surface["defaultCatalogId"]?.GetValue<string>(), id, supported);
        foreach (var id in supported.Keys) Resolve(id);
        if (args["components"] is JsonObject components)
            foreach (var component in components) Resolve(component.Value!["catalogId"]?.GetValue<string>());
        if (args["functionCall"] is { } call) Resolve(call["catalogId"]?.GetValue<string>());
        Assert.Equal(test["expectSelected"]!.GetValue<string>(), last);
    }
}
#endif
