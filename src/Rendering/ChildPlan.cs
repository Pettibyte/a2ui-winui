// One ordered child plan per host component definition. ChildSlots JSON Pointers
// identify present fields; a template field expands from the data model at its slot
// in model order. Materialize the plan once per candidate definition and use it for
// graph checks, expansion budgets, pending references and native placement. Example:
// HostCatalogRegistration.BuildFactory resolves /heading (Child) and /body (ChildList,
// possibly a {componentId, path} template) into ChildPlanEntry values.
using System.Globalization;
using System.Text.Json.Nodes;
using A2UI.WinUI.Protocol;

namespace A2UI.WinUI.Rendering;

/// <summary>One entry of an ordered child plan. A template entry expands from the data
/// model at <see cref="ModelPath"/>; every row owns a distinct occurrence and repeats
/// the source <see cref="Pointer"/>. A static entry contributes exactly one child.</summary>
internal sealed record ChildPlanEntry(string Pointer, string ComponentId, string? ModelPath = null)
{
    internal bool IsTemplate => ModelPath != null;
}

/// <summary>Resolves ChildSlots JSON Pointers into one ordered plan. Every pointer must be
/// valid, unique, target a declared child field, and identify a present component ID, ID
/// list or template. A template expands at its slot in model order; list order and
/// repeated IDs at distinct positions are preserved. Absent optional fields are the
/// host's omission, never a renderer fallback. Usage: call once per candidate
/// definition; the result drives graph checks, budgets, pending references and placement.</summary>
internal static class ChildPlanResolver
{
    internal static IReadOnlyList<ChildPlanEntry> Resolve(JsonObject definition, IReadOnlySet<string> fields,
        Func<JsonObject, IReadOnlyList<string>>? slots)
    {
        var pointers = slots is null ? [] : slots(definition.DeepClone().AsObject());
        if (pointers is null) throw new SurfaceFault(FaultCode.ValidationFailed, "ChildSlots returned no pointer list.");
        return FromSchema(definition, pointers, fields);
    }

    internal static IReadOnlyList<ChildPlanEntry> FromSchema(JsonObject definition, IReadOnlyList<string> pointers,
        IReadOnlySet<string>? fields = null)
    {
        var result = new List<ChildPlanEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pointer in pointers)
        {
            if (pointer is null || !JsonPointer.IsValid(pointer) || pointer.Length == 0)
                throw new SurfaceFault(FaultCode.ValidationFailed, "Invalid child slot pointer.");
            if (!seen.Add(pointer))
                throw new SurfaceFault(FaultCode.ValidationFailed, "Duplicate child slot pointer.");
            if (fields != null && !fields.Contains(pointer))
                throw new SurfaceFault(FaultCode.ValidationFailed, "Child slot does not target a declared child field.");
            switch (Navigate(definition, pointer))
            {
                case JsonValue atom when atom.TryGetValue<string>(out var id):
                    result.Add(new ChildPlanEntry(pointer, id));
                    break;
                case JsonArray items:
                    foreach (var item in items)
                    {
                        if (item is not JsonValue text || !text.TryGetValue<string>(out var id))
                            throw new SurfaceFault(FaultCode.ValidationFailed, "Child list slot must contain component IDs.");
                        result.Add(new ChildPlanEntry(pointer, id));
                    }
                    break;
                case JsonObject template when template["componentId"] is JsonValue templateId
                    && templateId.TryGetValue<string>(out var rowId) && rowId.Length != 0
                    && template["path"] is JsonValue path && path.TryGetValue<string>(out var modelPath) && modelPath.Length != 0:
                    if (!JsonPointer.IsValid(modelPath.StartsWith('/') ? modelPath : "/" + modelPath))
                        throw new SurfaceFault(FaultCode.ValidationFailed, "Invalid template model path.");
                    result.Add(new ChildPlanEntry(pointer, rowId, modelPath));
                    break;
                default:
                    throw new SurfaceFault(FaultCode.ValidationFailed, "Child slot does not identify a component ID or list.");
            }
        }
        if (fields != null && !seen.SetEquals(fields))
            throw new SurfaceFault(FaultCode.ValidationFailed, "Missing child slot pointer.");
        return result;
    }

    private static JsonNode? Navigate(JsonObject definition, string pointer)
    {
        JsonNode? current = definition;
        if (pointer.Length == 0) return current;
        foreach (var segment in pointer[1..].Split('/'))
        {
            var key = JsonPointer.Unescape(segment);
            if (current is JsonObject obj)
            {
                if (!obj.TryGetPropertyValue(key, out current)) return null;
            }
            else if (current is JsonArray array && key.Length != 0 && key.All(char.IsAsciiDigit)
                && (key.Length == 1 || key[0] != '0') && int.TryParse(key, out var index) && index < array.Count)
                current = array[index];
            else return null;
        }
        return current;
    }
}
