// Purpose: the Basic catalog 'required' validator (returnType validationResult).
// Presence is false only for JSON null, the empty string and the empty array.
// Every other resolved value is present, including 0, false, whitespace strings
// and any object; decision D20 keeps an empty object present. The catalog schema
// requires the value argument, so a call without it fails closed instead of
// guessing. DynamicBoolean consumers (and, or, not, grouping) read the result
// through its 'valid' member.
// Usage: functions.Register(PureFunctions.Basic, "required", RequiredFunction.Evaluate);
using System.Text.Json;
using System.Text.Json.Nodes;

namespace A2UI.WinUI.Expressions;

/// <summary>
/// Evaluates {"@call":"required","args":{"value":...}} for any resolved value and
/// returns a ValidationResult object carrying only 'valid'. CheckRule messages,
/// severity defaults and DynamicBoolean coercion supply everything else.
/// </summary>
internal static class RequiredFunction
{
    internal static JsonNode? Evaluate(FunctionEnvironment environment, JsonObject args)
    {
        if (!args.TryGetPropertyValue("value", out var value))
            throw new FormatException("Expected a 'value' argument.");
        var valid = value is not null && value.GetValueKind() switch
        {
            JsonValueKind.String => value.GetValue<string>().Length > 0,
            JsonValueKind.Array => value.AsArray().Count > 0,
            _ => true,
        };
        return new JsonObject { ["valid"] = valid };
    }
}
