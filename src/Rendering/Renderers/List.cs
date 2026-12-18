// Basic 1.0 List adapter. Reuses the 0.8 ListRenderer.CreateList scroll host (scroll modes,
// scrollbars and cross-axis alignment) and supplies one view per occurrence. The legacy
// ChildIdTemplate caches by definition id, which would share a single view across repeated
// rows; this adapter never does.
//
// CreateList also builds a virtualizing ItemsRepeater. In the 1.0 mount model every occurrence
// owns a persistent view, and ItemsRepeater does not detach a removed view from its realized
// tree: with a one-item ItemsSource it still rendered three elements across layout, measure
// invalidation and dispatcher turns. That contract is incompatible with insert/delete/reorder,
// so this adapter keeps CreateList's ScrollViewer host and reconciles a plain StackPanel inside
// it. The inert repeater template below exists only to satisfy the reused host signature.
//
// Example: NativeCatalog registration is owned by integration. A card test registers
// List.Factory and mounts {"component":"List","children":{"componentId":"row","path":"/rows"}}.
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace A2UI.WinUI.Rendering.Renderers;

/// <summary>Renders a scrollable list from static ids or a data template, keeping occurrence views distinct.</summary>
internal static class List
{
    // Matches the legacy ListRenderer fallback spacing. The 1.0 wire carries no theme payload.
    private const double Spacing = 6.0;

    internal static readonly ComponentFactory Factory = new(_ => true, Children, Create, ChildTemplate.FromChildren);

    private static IEnumerable<string> Children(JsonObject definition) =>
        definition["children"] is JsonArray ids ? ids.Select(node => node!.GetValue<string>()) : [];

    private static FrameworkElement Create(JsonObject definition, MountedComponent mount)
    {
        var orientation = definition["direction"]?.GetValue<string>() == "horizontal"
            ? Orientation.Horizontal
            : Orientation.Vertical;
        var scrollViewer = ListRenderer.CreateList(orientation, Spacing, Array.Empty<MountedComponent>(),
            new InertTemplate(), definition["align"]?.GetValue<string>());
        var rows = new StackPanel { Orientation = orientation, Spacing = Spacing };
        scrollViewer.Content = rows;
        void Sync()
        {
            // Positional reconciliation. The mount owns the children and the panel only
            // mirrors them, so a surviving occurrence keeps its native view instance.
            while (rows.Children.Count > mount.Children.Count) rows.Children.RemoveAt(rows.Children.Count - 1);
            while (rows.Children.Count < mount.Children.Count) rows.Children.Add(mount.Children[rows.Children.Count].View);
        }
        mount.ChildrenChanged += Sync;
        mount.Own(new RendererCleanup(() =>
        {
            mount.ChildrenChanged -= Sync;
            rows.Children.Clear();
        }));
        Sync();
        return scrollViewer;
    }

    /// <summary>Placeholder for the replaced virtualizing host. It is never attached, so it never realizes.</summary>
    private sealed class InertTemplate : IElementFactory
    {
        public UIElement GetElement(ElementFactoryGetArgs args) => new ContentPresenter();

        public void RecycleElement(ElementFactoryRecycleArgs args) { }
    }
}
