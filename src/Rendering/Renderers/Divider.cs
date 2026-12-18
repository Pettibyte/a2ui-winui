// Basic 1.0 Divider factory. Reuses the 0.8 DividerRenderer.CreateLine line, themed brush
// and native spacing instead of a second line implementation.
//
// Usage: NativeCatalog.Register(Basic, "Divider", DividerAdapter.Factory) or
// CardHarness.Create registers the subject in a card test. Hosts never create views directly.
// Axis is a static enum, so an axis change stages a full view rebuild, not a patch. Weight is
// consumed by the framework slot sizing (MountedComponent.SlotLength), not here.
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;

namespace A2UI.WinUI.Rendering.Renderers;

internal static class DividerAdapter
{
    internal static readonly ComponentFactory Factory = new(Validate, _ => [], Create);

    // Defense in depth beyond the catalog schema: a factory-only catalog has no enum guard.
    private static bool Validate(JsonObject definition) =>
        definition["axis"] is not JsonValue axis ||
        (axis.TryGetValue<string>(out var value) && value is "horizontal" or "vertical");

    private static FrameworkElement Create(JsonObject definition, MountedComponent _) =>
        DividerRenderer.CreateLine(definition["axis"]?.GetValue<string>() ?? "horizontal");
}
