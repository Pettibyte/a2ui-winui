// Corpus-only argument probes. Run with -p:A2UICorpus=... --filter FullyQualifiedName~SharedCallTests.
#if A2UI_CORPUS
using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Expressions;
using Xunit;

public sealed class SharedCallTests(Xunit.Abstractions.ITestOutputHelper output)
{
    public static IEnumerable<object[]> Cases()
    {
        var root = typeof(SharedCallTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "A2UICorpus").Value!;
        foreach (var row in JsonNode.Parse(File.ReadAllText(Path.Combine(root, "shared_calls.json")))!.AsArray())
        {
            if ((string?)row!["suite"] is not ("core/functions.yaml" or "core/multi_catalog.yaml")) continue;
            var test = row["case"]!;
            var name = (string)test["name"]!;
            // Keep the distinguishing suffix within xUnit's display limit.
            yield return [name.Length > 50 ? name[^50..] : name, Trace(name).Checks, test.ToJsonString()];
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Arguments(string suffix, string checks, string json)
    {
        output.WriteLine(new Receipt.Arguments(suffix, checks.Split(' ')).Json());
        var test = JsonNode.Parse(json)!;
        var name = (string)test["name"]!;
        Assert.EndsWith(suffix, name);
        var surface = test["surface"] ?? test["steps"]![0]!["payload"]![0]!["createSurface"]!;
        using var data = new SurfaceData((test["dataModel"] ?? surface["dataModel"])?.AsObject() ?? new());
        var functions = new PureFunctions(new(CultureInfo.InvariantCulture, TimeZoneInfo.Utc, TimeProvider.System));
        var catalog = test["surface"] == null ? "basic" : PureFunctions.Basic;
        if (catalog == "basic") functions.RegisterBuiltin(catalog, "formatString");
        var calls = new List<(string Function, JsonObject Args)>();
        var validity = new Queue<bool>(name switch
        {
            "test_evaluate_function_v10_validation_result_coerced_in_format_number_grouping_valid" => [true],
            "test_evaluate_function_v10_validation_result_coerced_in_and_operands_on_surface" => [true, false],
            "test_evaluate_function_v10_validation_result_coerced_in_format_number_grouping" or
            "test_evaluate_function_v10_validation_result_coerced_in_not_operand_on_surface" => [false],
            _ => [],
        });
        foreach (var fn in new[] { "formatDate", "formatCurrency", "pluralize", "formatNumber", "and", "or", "not", "required" })
        {
            functions.Register(catalog, fn, (_, args) =>
            {
                calls.Add((fn, args));
                if (fn == "required") return new JsonObject { ["valid"] = validity.Dequeue() };
                if (fn == "not") return false;
                return "probe" + calls.Count;
            }, dynamicBooleans: fn switch
            {
                "formatNumber" => [("grouping", false)],
                "not" => [("value", false)],
                "and" or "or" => [("values", true)],
                _ => [],
            });
        }

        if (surface["catalogId"]?.GetValue<string>() is { } id && id != catalog)
            foreach (var fn in new[] { "formatDate", "pluralize" })
                functions.Register(id, fn, (_, _) => throw new InvalidOperationException("Used surface default"));

        JsonNode? Resolve(JsonNode call, BindingScope scope) =>
            new Evaluation(data, scope, (string?)surface["catalogId"], functions).Resolve(call);

        if (test["function"] != null)
        {
            var call = new JsonObject { ["@call"] = test["function"]!.DeepClone(), ["args"] = test["args"]!.DeepClone() };
            if (test["catalogId"] != null) call["catalogId"] = test["catalogId"]!.DeepClone();
            var result = Resolve(call, new("/"));
            if ((string?)test["function"] == "formatString")
                Assert.Equal(name.EndsWith("_nested", StringComparison.Ordinal) ? "Count: probe2 (false)" : "Count: probe1", (string?)result);
        }
        else
        {
            var components = surface["components"]!.AsArray();
            if (components[0]!["children"] is JsonObject template)
            {
                var row = components.Single(c => (string?)c!["id"] == (string?)template["componentId"])!;
                for (var i = 0; i < 2; i++)
                {
                    var scope = new BindingScope("/").Item((string)template["path"]!, i);
                    Assert.Equal($"Row {i}: probe{i + 1}", (string?)Resolve(row["text"]!, scope));
                }
            }
            else foreach (var component in components)
                if (component!["text"] is { } text) Resolve(text, new("/"));
        }

        Assert.Empty(validity);
        // Independent typed arguments, including order. No expected formatter or predicate output.
        var (observations, expected) = Trace(name);
        Assert.Equal(observations, checks);
        Assert.Equal(expected.Length, calls.Count);
        for (var i = 0; i < calls.Count; i++)
        {
            var args = JsonNode.Parse(expected[i].Args)!.AsObject();
            Assert.Equal(expected[i].Function, calls[i].Function);
            Assert.Equal(args.Select(p => p.Key), calls[i].Args.Select(p => p.Key));
            Assert.True(JsonNode.DeepEquals(args, calls[i].Args), $"{calls[i].Function}: {calls[i].Args}");
        }
    }

    private static (string Checks, (string Function, string Args)[] Calls) Trace(string name) => name switch
    {
        "test_function_format_date_tr35_tokens" =>
            ("typed-arguments", [("formatDate", """{"value":"2026-09-04T12:00:00Z","format":"yyyy-MM-dd"}""")]),
        "test_multi_catalog_function_call_catalog_id_override" =>
            ("function-override", [("formatDate", """{"value":"2026-09-04T12:00:00Z","format":"yyyy-MM-dd"}""")]),
        "test_function_format_currency_locale_and_symbol" =>
            ("typed-arguments", [("formatCurrency", """{"value":1234.5,"currency":"USD","decimals":2}""")]),
        "test_function_pluralize_categories" =>
            ("ordered-arguments", [("pluralize", """{"value":1,"one":"1 item","other":"items"}"""),
             ("pluralize", """{"value":5,"one":"1 item","other":"5 items"}""")]),
        "test_function_logical_and_or_not" =>
            ("nested-arguments", [("and", """{"values":[true,false]}"""), ("or", """{"values":[true,false]}"""), ("not", """{"value":false}""")]),
        "test_evaluate_function_v10_format_string_template_call_inherits_catalog_without_default" =>
            ("template-inheritance", [("pluralize", """{"value":2,"one":"drop","other":"drops"}""")]),
        "test_evaluate_function_v10_format_string_template_call_inherits_named_catalog_over_default" =>
            ("template-override", [("pluralize", """{"value":2,"one":"drop","other":"drops"}""")]),
        "test_evaluate_function_v10_format_string_template_call_inherits_catalog_nested" =>
            ("nested-inheritance", [("formatNumber", """{"value":42,"grouping":false}"""), ("pluralize", """{"value":1,"one":"probe1","other":"many"}"""),
             ("not", """{"value":true}"""), ("not", """{"value":false}""")]),
        "test_evaluate_function_v10_validation_result_coerced_in_format_number_grouping" =>
            ("false-grouping", [("required", """{"value":""}"""), ("formatNumber", """{"value":1234,"decimals":0,"grouping":false}""")]),
        "test_evaluate_function_v10_validation_result_coerced_in_format_number_grouping_valid" =>
            ("true-grouping", [("required", """{"value":"x"}"""), ("formatNumber", """{"value":1234,"decimals":0,"grouping":true}""")]),
        "test_evaluate_function_v10_validation_result_coerced_in_not_operand_on_surface" =>
            ("boolean-operand", [("required", """{"value":""}"""), ("not", """{"value":false}""")]),
        "test_evaluate_function_v10_validation_result_coerced_in_and_operands_on_surface" =>
            ("boolean-operands", [("required", """{"value":"a@b.c"}"""), ("required", """{"value":""}"""), ("and", """{"values":[true,false]}""")]),
        "test_multi_catalog_format_string_index_and_catalog_call_without_default" =>
            ("catalogless-index template-inheritance", [("pluralize", """{"value":1,"one":"drop","other":"drops"}"""),
             ("pluralize", """{"value":2,"one":"drop","other":"drops"}""")]),
        _ => throw new InvalidOperationException(name),
    };
}
#endif
