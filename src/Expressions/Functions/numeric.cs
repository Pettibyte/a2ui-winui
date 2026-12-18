// Basic catalog numeric range check. The pinned catalog declares this function's
// returnType as validationResult, so the handler answers with exactly
// {"valid": true} or {"valid": false} and never raises for bad input.
// Example: functions.Register(catalog, "numeric", Numeric.Execute) lets
// Evaluation.Resolve of {"@call":"numeric","args":{"value":42.5,"min":0,"max":100}}
// return {"valid":true}.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace A2UI.WinUI.Expressions.Functions;

/// <summary>
/// Pure range validator for the Basic catalog numeric function. The value
/// argument is a DynamicNumber: a JSON number or a numeric string. Only the
/// invariant decimal grammar counts (optional sign, digits, optional fraction
/// and optional exponent, the same rule ExpressionTemplate applies to number
/// literals); hex, underscore grouping, locale separators, Infinity, NaN,
/// empty, whitespace-only, missing, null and wrong-typed values all fail
/// closed to {"valid":false} without raising (pinned case D23). Optional min
/// and max bound the value inclusively; a present but wrong-typed bound also
/// fails closed. The check is locale-independent, so the injected environment
/// plays no part, and every evaluation returns a fresh result object.
/// </summary>
internal static class Numeric
{
    internal static JsonNode? Execute(FunctionEnvironment environment, JsonObject args)
    {
        if (!TryValue(args["value"], out var value)) return Result(false);
        if (args["min"] is { } min && (!ReadNumber(min, out var lower) || value < lower)) return Result(false);
        if (args["max"] is { } max && (!ReadNumber(max, out var upper) || value > upper)) return Result(false);
        return Result(true);
    }

    private static JsonObject Result(bool valid) => new() { ["valid"] = valid };

    private static bool TryValue(JsonNode? node, out double value)
    {
        value = 0;
        if (node is null) return false; // Missing arguments, JSON null and unset paths fail closed.
        switch (node.GetValueKind())
        {
            case JsonValueKind.Number:
                return ReadNumber(node, out value);
            case JsonValueKind.String:
                return node is JsonValue text && text.TryGetValue<string>(out var literal) && TryParse(literal, out value);
            default:
                return false; // Booleans, objects and arrays are not numbers.
        }
    }

    private static bool TryParse(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    // A JSON number is a JSON number regardless of the CLR backing store
    // System.Text.Json uses: a parsed JsonElement, or an in-memory double,
    // long or int such as the bare number the @index system function returns.
    // Non-finite doubles fail closed; other numeric kinds are always finite.
    private static bool ReadNumber(JsonNode? node, out double value)
    {
        value = 0;
        if (node is not JsonValue json) return false;
        if (json.TryGetValue<double>(out value)) return double.IsFinite(value);
        if (json.TryGetValue<long>(out var wide)) { value = wide; return true; }
        if (json.TryGetValue<int>(out var narrow)) { value = narrow; return true; }
        return false;
    }
}