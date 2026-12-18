// Logical NOT for the Basic catalog: inverts one DynamicBoolean scalar argument named value.
// Example: NotFunction.Register(functions) registers "not" with its boolean declaration,
// then Evaluation.Resolve evaluates {"@call":"not","args":{"value":...}} to a boolean.
using System.Text.Json.Nodes;

namespace A2UI.WinUI.Expressions;

/// <summary>Pure negation of the DynamicBoolean argument <c>value</c>. Returns the boolean type.</summary>
internal static class NotFunction
{
    internal const string Name = "not";

    /// <summary>The single DynamicBoolean scalar the shared registration coerces before this handler runs.</summary>
    internal static (string Key, bool Elements)[] Booleans => [("value", false)];

    /// <summary>Registers <c>not</c> in an isolated registry. Production catalog registration belongs to the integrator.</summary>
    internal static void Register(PureFunctions functions, string catalog = PureFunctions.Basic) =>
        functions.Register(catalog, Name, Invoke, dynamicBooleans: Booleans);

    /// <summary>Handler shape (FunctionEnvironment, JsonObject) -> JsonNode?. The shared wrapper already coerced <c>value</c>.</summary>
    internal static JsonNode? Invoke(FunctionEnvironment environment, JsonObject args)
    {
        if (!args.TryGetPropertyValue("value", out var value) ||
            value is not JsonValue node || !node.TryGetValue(out bool flag))
            throw new FormatException("Expected a boolean value.");
        return !flag;
    }
}