# JsonSchema.Net: `items` appears twice in the evaluation path

Reproduced with JsonSchema.Net 9.7.3 on .NET 10, Windows x64. Run the example
in a C# console project with that NuGet version. No A2UI code or network
resolution is required.

## Reproduce

```csharp
using System;
using System.Text.Json;
using Json.Schema;

var schema = JsonSchema.FromText("""
    {"items":{"type":"integer"}}
    """, new BuildOptions(), new Uri("https://example.invalid/test.json"));
using var data = JsonDocument.Parse("[4]");
var result = schema.Evaluate(data.RootElement,
    new EvaluationOptions { OutputFormat = OutputFormat.Hierarchical });
var item = result.Details![0];
Console.WriteLine($"{result.IsValid} {item.InstanceLocation} {item.EvaluationPath} {item.SchemaLocation}");
```

| Field | Expected | Observed |
| --- | --- | --- |
| Valid | `True` | `True` |
| Instance location | `/0` | `/0` |
| Evaluation path | `/items` | `/items/items` |
| Schema location | `https://example.invalid/test.json#/items` | Correct |

## Cause and impact

The [9.7.3 implementation](https://github.com/json-everything/json-everything/blob/80d9275053255c705878c3a31468433ee3dd9a43/src/JsonSchema/Keywords/ItemsKeyword.cs#L78-L91)
appends `Name` when constructing `evaluationPath`, then appends it again
when constructing the item context. The second `items` does not exist in
this schema. This reproduces **without** a reference.

A consumer following the path can miss the item schema. Do not collapse
adjacent tokens: nested arrays can legitimately have two `items` steps.
WinUI uses the validation result for local assertions and obtains child
locations from its own bounded traversal.

## Retest

Run [LocalReferenceLocations](../../src/Tests/Conformance/SchemaCandidate.cs) with detailed output using the
[validator instructions](winui-api-gaps.md#validator-decision). Check both
the direct path above and `/$ref/items` for the [referenced case](jsonschema-net-bug-ref.md).
A correct evaluation path does not by itself prove a correct schema location.
