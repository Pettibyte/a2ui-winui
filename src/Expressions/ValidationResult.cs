// Check owners consume CheckState.From(values); warning and info results never block an action.
using System.Text.Json;
using System.Text.Json.Nodes;

namespace A2UI.WinUI.Expressions;

/// <summary>One evaluated rule, retaining catalog-defined result fields independently of the model.</summary>
internal sealed record ValidationResult(bool Valid, string Severity, string? Message, JsonObject Details)
{
    internal static bool Boolean(JsonNode? value) => value?.GetValueKind() switch
    {
        JsonValueKind.True => true,
        JsonValueKind.String => string.Equals(value.GetValue<string>(), "true", StringComparison.OrdinalIgnoreCase),
        JsonValueKind.Number => value.Deserialize<double>() != 0,
        JsonValueKind.Object => value["valid"]?.GetValueKind() == JsonValueKind.True,
        _ => false,
    };

    internal static ValidationResult From(JsonNode? value, string? fallback)
    {
        var details = value is JsonObject obj && obj["valid"]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False
            ? obj.DeepClone().AsObject() : new JsonObject { ["valid"] = value?.GetValueKind() == JsonValueKind.True };
        var valid = details["valid"]!.GetValue<bool>();
        var severity = details["severity"] is JsonValue level && level.TryGetValue<string>(out var s) && s is "warning" or "info" ? s : "error";
        var message = details["message"] is JsonValue text && text.TryGetValue<string>(out var m) ? m : valid ? null : fallback;
        if (!valid)
        {
            details["severity"] = severity;
            if (message != null) details["message"] = message;
        }
        return new(valid, severity, message, details);
    }
}

/// <summary>Ordered validation snapshot. Pending is not a successful validation.</summary>
internal sealed record CheckState(bool Pending, IReadOnlyList<ValidationResult> Results)
{
    internal IEnumerable<ValidationResult> Errors => Results.Where(result => !result.Valid && result.Severity == "error");
    internal bool IsValid => !Pending && !Errors.Any();
}
