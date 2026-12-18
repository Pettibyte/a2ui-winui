// Purpose: Basic catalog `email` validation function (returnType validationResult).
// A resolved string must match the implementation guide address pattern carrying the
// conformance-pinned minimum two-scalar top-level domain. Every other DynamicString
// resolution (number, boolean, null, object, array) is invalid.
// Example: register in an isolated registry, then resolve a bound call.
//   functions.Register(PureFunctions.Basic, "email", EmailFunction.Evaluate);
//   new Evaluation(data, scope, PureFunctions.Basic, functions)
//       .Resolve(JsonNode.Parse("""{"@call":"email","args":{"value":{"@path":"/email"}}}"""));
using System.Text.Json;
using System.Text.Json.Nodes;

namespace A2UI.WinUI.Expressions;

internal static class EmailFunction
{
    // Guide pattern with the pinned two-scalar minimum TLD (D22). The shared bounded
    // matcher returns false, never throws, for inputs beyond its 4096-rune cap.
    private const string Pattern = @"^[^\s@]+@[^\s@]+\.[^\s@]{2,}$";
    private const string InvalidMessage = "Please enter a valid email address (e.g. user@example.com).";

    /// <summary>Typed validation result. Locale, time zone and clock never affect address validity.</summary>
    internal static JsonNode Evaluate(FunctionEnvironment environment, JsonObject args)
    {
        var valid = args["value"] is JsonValue value
            && value.GetValueKind() == JsonValueKind.String
            && RestrictedRegex.Matches(Pattern, value.GetValue<string>());
        return valid
            ? new JsonObject { ["valid"] = true }
            : new JsonObject { ["valid"] = false, ["code"] = "INVALID_EMAIL", ["message"] = InvalidMessage, ["severity"] = "error" };
    }
}