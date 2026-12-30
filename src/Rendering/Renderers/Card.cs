// Basic 1.0 Card factory. One themed Border per occurrence, hosting the runtime's single child slot.
// Example: NativeCatalog.Register(NativeCatalog.Basic, "Card", Card.Factory), then push a
// createSurface whose root component is a Card naming exactly one child.
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;

namespace A2UI.WinUI.Rendering.Renderers;

/// <summary>
/// Renders one Card as the field-tested 0.8 <see cref="CardRenderer"/> Border with native default
/// padding, corner radius and resource brushes. A Card holds one child occurrence and no state of
/// its own, so it declares no property bindings: <c>child</c> is structural and <c>weight</c> is
/// read by the parent Row or Column through <see cref="MountedComponent.SlotLength"/>.
/// </summary>
internal static class Card
{
    internal static readonly ComponentFactory Factory = new(Valid, Children, Create);

    // The wire schema already types child as one component ID string. The factory adds only the
    // rule that a Card needs a real reference, so an empty ID cannot leave a permanent slot hole.
    // An unknown but non-empty ID stays a pending slot instead of a validation failure.
    private static bool Valid(JsonObject definition) =>
        definition["child"] is JsonValue { } child && child.TryGetValue<string>(out var id) && id.Length > 0;

    private static IEnumerable<string> Children(JsonObject definition) => [definition["child"]!.GetValue<string>()];

    private static FrameworkElement Create(JsonObject definition, MountedComponent mount)
    {
        var host = CardRenderer.CreateBorder();
        // The slot host already owns its child view. A definition that has not arrived yet
        // contributes an empty host that updateComponents fills in place, so attaching the child
        // again here would give one element two parents.
        host.Child = mount.Children.SingleOrDefault()?.View;
        if (host.Child == null)
            mount.ChildrenChanged += () => host.Child = mount.Children.SingleOrDefault()?.View;
        return host;
    }
}
