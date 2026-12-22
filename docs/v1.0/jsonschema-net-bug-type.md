# JsonSchema.Net: `type: integer` rejects `40e-1`

Reproduced with JsonSchema.Net 9.7.3 on .NET 10, Windows x64. Run the example
in a C# console project with that NuGet version. No A2UI code or network
resolution is required.

## Reproduce

```csharp
using System;
using System.Text.Json;
using Json.Schema;

var schema = JsonSchema.FromText("""{"type":"integer"}""");
foreach (var input in new[] { "4", "40e-1", "4.5" })
{
    using var data = JsonDocument.Parse(input);
    Console.WriteLine($"{input}: {schema.Evaluate(data.RootElement,
        new EvaluationOptions { OutputFormat = OutputFormat.Hierarchical }).IsValid}");
}
```

| JSON number | Expected | Observed |
| --- | --- | --- |
| `4` | True | True |
| `40e-1` | True | False |
| `4.5` | False | False |

Keep the original numeric spelling. Parsing to a double and serializing
again can turn the reproducer into `4`. Under [JSON Schema Validation §6.1.1](https://json-schema.org/draft/2020-12/json-schema-validation#section-6.1.1),
an integer is a number with zero fractional part. Forty times ten to the
power of minus one is exactly four.

## Impact and retest

This is an acceptance error, not a diagnostic path error. A valid catalog
value could be rejected. WinUI asks JsonSchema.Net to check the number kind
and uses the same exact decimal integrality test as Basic and Slider.
A type union that already accepts all numbers must still allow fractions.

Run [IntegerExponent](../../src/Tests/Conformance/SchemaCandidate.cs)
with the [validator instructions](winui-api-gaps.md#validator-decision).
Compare the raw observation with the renderer test
`HostCatalogTests.IntegerUsesDecimalValue`. Remove the adaptation only
after the library accepts the exact integer and rejects near integers
without rounding them.
