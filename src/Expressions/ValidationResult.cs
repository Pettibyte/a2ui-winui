// Normalize resolved checks without editing a shared function result or model value.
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

    internal static ValidationResult From(JsonNode? value, string? ruleMessage, bool isFunctionCall = false)
    {
        var details = value is JsonObject obj && obj["valid"]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False
            ? obj.DeepClone().AsObject() : new JsonObject { ["valid"] = value?.GetValueKind() == JsonValueKind.True };
        var valid = details["valid"]!.GetValue<bool>();
        var severity = details["severity"] is JsonValue level && level.TryGetValue<string>(out var s) && s is "warning" or "info" ? s : "error";
        var message = details["message"] is JsonValue text && text.TryGetValue<string>(out var m) ? m : null;
        if (!valid)
        {
            // Rule text overrides an @call default but only fills a missing @path message.
            // Upstream clarified this after our original pin: https://github.com/a2ui-project/a2ui/issues/4779
            message = isFunctionCall ? ruleMessage ?? message : message ?? ruleMessage;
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
