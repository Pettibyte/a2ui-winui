// Logical OR over the DynamicBoolean elements of args.values (pinned Basic catalog function "or").
// Example: register with dynamicBooleans: [("values", true)], then
// OrFunction.Evaluate(environment, new JsonObject { ["values"] = new JsonArray(true, false) }) returns true.
using System.Text.Json.Nodes;

namespace A2UI.WinUI.Expressions;

/// <summary>
/// Disjunction over at least two resolved boolean operands. Elements arrive already coerced by
/// the trusted registration's array DynamicBoolean declaration, so this handler reads booleans,
/// never validation objects. The schema minimum of two values is enforced here because the
/// pinned evaluate_function cases run without surface schema validation.
/// </summary>
internal static class OrFunction
{
    /// <summary>Schema minItems for args.values. Fewer values is an expression error, not a result.</summary>
    internal const int MinimumValues = 2;

    /// <summary>Returns true when any operand coerces to true. Short-circuits at the first true.</summary>
    internal static JsonNode? Evaluate(FunctionEnvironment environment, JsonObject args)
    {
        if (args["values"] is not JsonArray values || values.Count < MinimumValues)
            throw new FormatException("Function 'or' requires at least 2 values.");
        return values.Any(ValidationResult.Boolean);
    }
}