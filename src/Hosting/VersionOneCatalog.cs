// Internal adapter for document validation and mounting. Public authoring uses Catalog.
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;

namespace A2UI.WinUI.Hosting;

/// <summary>One host-owned catalog document and exactly one native factory per declared component.
/// The document is copied deeply and snapshotted with ordinal, case-sensitive keys at registration.</summary>
internal sealed record VersionOneCatalog(JsonObject Schema, IReadOnlyDictionary<string, VersionOneComponent> Components);

/// <summary>One native component implementation. Create runs on the UI thread. The two definition callbacks must be
/// pure, bounded and independent of UI or mutable state. <paramref name="ChildSlots"/> returns JSON
/// Pointers into the definition, never model paths or child IDs. <paramref name="Validate"/> can reject
/// additional invalid combinations but never relaxes schema checks.</summary>
internal sealed record VersionOneComponent(
    Func<JsonObject, IComponentContext, FrameworkElement> Create,
    Func<JsonObject, IReadOnlyList<string>>? ChildSlots = null,
    Func<JsonObject, bool>? Validate = null, bool AutomaticSlots = false);

/// <summary>Limited context for one mounted occurrence. The renderer owns subscriptions, model
/// mutation, policy, message construction and teardown; the factory only arranges views.</summary>
internal interface IComponentContext
{
    /// <summary>The owning surface identifier.</summary>
    string SurfaceId { get; }
    /// <summary>The mounted occurrence's component definition ID.</summary>
    string ComponentId { get; }
    int? Index { get; }
    ComponentData Read(string path);
    void ObserveData(string path, Action<ComponentData> apply);
    void ObserveDiagnostics(Action<RendererDiagnostic> apply);
    Task<ComponentActionResult> CallAgentAsync(string name, JsonObject arguments, CancellationToken cancellation, string? catalogId);
    ComponentDefinition? FindComponent(string id);
    JsonObject? Metadata(bool surface);
    bool SetMetadata(JsonObject? metadata, bool surface);
    bool EditExtension(string name, JsonNode? value, bool surface, bool remove);
    void ObserveMetadata(Action<JsonObject?> apply, bool surface);
    bool TryGetExtension(string name, bool surface, out JsonNode? value);
    /// <summary>Cancelled when this occurrence is invalidated, replaced or disposed. Use for asynchronous work.</summary>
    CancellationToken Lifetime { get; }
    /// <summary>Supplies an initial ordered snapshot and replacements on late fills, sizing changes or repeat updates.</summary>
    void ObserveChildren(Action<IReadOnlyList<ChildView>> apply);
    /// <summary>Delivers the initial resolved value and subsequent changes on the UI thread as detached values.</summary>
    void Bind(JsonNode? expression, Action<JsonNode?> apply, bool boolean = false);
    Action<T> Protect<T>(Action<T> apply);
    void ObserveValue(string name, JsonNode? expression, Action<JsonNode?, bool> apply);
    IReadOnlyList<(string Name, bool Boolean)> DynamicProperties { get; }
    /// <summary>Writes through a direct @path binding in the current occurrence. Returns false without mutation
    /// for invalid, computed, inactive or stale writes.</summary>
    bool TryWrite(JsonObject binding, JsonNode? value);
    /// <summary>Supplies initial and changed check state, reported as pending and valid. Pending is not a pass.</summary>
    void ObserveChecks(Action<bool, bool> apply); // pending, valid
    /// <summary>Resolves the authored event or function action at interaction time through the session.
    /// False means rejected, failed or cancelled.</summary>
    Task<bool> InvokeAsync(JsonObject action, JsonObject? metadata = null);
    Task<ComponentActionResult> InvokeWithResultAsync(JsonObject action, JsonObject? metadata);
    bool TryDispatchEvent(string name, JsonObject? context, JsonObject? metadata = null, string? userMessage = null);
    /// <summary>Registers native event removal or other cleanup with the occurrence. Cleanup runs once on the UI thread.</summary>
    void OnDispose(Action cleanup);
}

/// <summary>One arranged child slot. <paramref name="Slot"/> is the source pointer, repeated for list items.
/// A pending child occupies its position with an inert view. Each occurrence owns a distinct view.</summary>
public sealed record ChildView(string Slot, string ComponentId, FrameworkElement View, bool Pending, GridLength SlotLength)
{
    internal bool Omitted { get; init; }
}