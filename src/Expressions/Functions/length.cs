// Purpose: the 1.0 Basic catalog `length` validation function. Measures the
// Unicode code point length of a string or the element count of an array and
// checks it against the optional non-negative integer min/max bounds declared
// by the catalog. Returns a ValidationResult object: {"valid": bool}.
// Usage: LengthFunction.Register(functions); then resolve
// {"@call":"length","args":{...}} through Evaluation.
using System.Text.Json.Nodes;

namespace A2UI.WinUI.Expressions;

/// <summary>Pure validation of string or array length bounds. Never mutates the model.</summary>
internal static class LengthFunction
{
    internal const string Name = "length";
    private const string BoundError = "Length bounds must be non-negative integers.";

    // Registers only in the supplied registry. Production registration waits for integration.
    internal static void Register(PureFunctions functions, string catalog = PureFunctions.Basic) =>
        functions.Register(catalog, Name, (_, args) => new JsonObject { ["valid"] = WithinBounds(args) });

    // Strings count Unicode code points, arrays count elements. Values without a
    // measurable length (null, numbers, booleans, objects) are never valid.
    private static bool WithinBounds(JsonObject args)
    {
        var length = args["value"] switch
        {
            JsonArray items => items.Count,
            JsonValue value when value.TryGetValue<string>(out var text) => text.EnumerateRunes().Count(),
            _ => -1,
        };
        if (length < 0) return false;
        var min = Bound(args, "min");
        var max = Bound(args, "max");
        return (min is null || length >= min.Value) && (max is null || length <= max.Value);
    }

    // A missing or null bound is absent. A present bound must be an integer >= 0.
    private static int? Bound(JsonObject args, string key) => args[key] is not JsonValue bound ? null :
        bound.TryGetValue<int>(out var number) && number >= 0 ? number :
        throw new FormatException(BoundError);
}