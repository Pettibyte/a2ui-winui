// Basic catalog 'and': logical conjunction over DynamicBoolean operands.
// There is no 0.8 handler for this function. Reuse the frozen 1B seams:
// register with PureFunctions.Register and declare ("values", true) so the
// shared wrapper coerces every resolved element through ValidationResult.Boolean
// (strings, numbers and validation objects included) before this handler runs.
// Example:
//   functions.Register(PureFunctions.Basic, AndFunction.Name, AndFunction.Evaluate,
//       dynamicBooleans: [("values", true)]);
using System.Text.Json.Nodes;

namespace A2UI.WinUI.Expressions;

/// <summary>Returns true only when every operand of 'values' coerces to true.</summary>
internal static class AndFunction
{
    internal const string Name = "and";

    // Catalog schema: args.values is required with minItems 2. The shared
    // wrapper preserves an omitted argument, so the handler enforces both rules.
    internal const int MinimumValues = 2;

    /// <summary>Handler shape (FunctionEnvironment, JsonObject) -> JsonNode?.</summary>
    internal static JsonNode? Evaluate(FunctionEnvironment _, JsonObject args)
    {
        if (args["values"] is not JsonArray values || values.Count < MinimumValues)
            throw new FormatException($"Function 'and' requires at least {MinimumValues} values.");
        return values.All(ValidationResult.Boolean);
    }
}