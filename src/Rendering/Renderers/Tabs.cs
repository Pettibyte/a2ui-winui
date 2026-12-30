// Basic 1.0 Tabs factory. One native TabView per occurrence, reusing the 0.8 TabsRenderer helpers.
// Example: NativeCatalog.Register(NativeCatalog.Basic, "Tabs", Tabs.Factory), then push a
// createSurface whose root is a Tabs naming one child per title.
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;

namespace A2UI.WinUI.Rendering.Renderers;

/// <summary>
/// Renders Tabs as the field-tested 0.8 <see cref="TabsRenderer"/> TabView. Titles bind from the
/// wire tabs and fall back to the localized string when a title has no resolved value. The TabView
/// presents only the selected tab's child, so inactive children stay mounted but off the visual
/// tree, and the runtime releases a removed tab's slot when it remounts the tree. <c>weight</c> is
/// read by a parent Row or Column through <see cref="MountedComponent.SlotLength"/>.
/// </summary>
internal static class Tabs
{
    internal static readonly ComponentFactory Factory = new(Valid, Children, Create);

    // The wire schema types title as DynamicString and child as one component ID. The factory
    // adds the structural rules a TabView needs: a non-empty title list, one title and one child
    // per tab, and no extra per-tab fields.
    private static bool Valid(JsonObject definition) =>
        definition["tabs"] is JsonArray { Count: > 0 } tabs &&
        tabs.All(tab => tab is JsonObject item &&
            item["title"] is not null &&
            item["child"] is JsonValue { } child && child.TryGetValue<string>(out var id) && id.Length > 0 &&
            item.All(pair => pair.Key is "title" or "child"));

    // Declared tab order drives slot order, so a template or patch keeps the right child per tab.
    private static IEnumerable<string> Children(JsonObject definition) =>
        ((JsonArray)definition["tabs"]!).Select(tab => (string)tab!["child"]!);

    private static FrameworkElement Create(JsonObject definition, MountedComponent mount)
    {
        var tabs = TabsRenderer.CreateTabs();
        var items = (JsonArray)definition["tabs"]!;
        void AddTabs()
        {
            // Static slots recover in declaration order. Keep earlier tabs
            // and their existing title bindings and selection.
            for (var i = tabs.TabItems.Count; i < mount.Children.Count; i++)
            {
                var child = mount.Children[i];
                var item = items[child.SlotIndex]!.AsObject();
                var tab = TabsRenderer.CreateTab(string.Empty, child.View);
                mount.Bind(item["title"], value => tab.Header =
                    value is null ? RendererStrings.Get("A2UI_TabFallback") : MountedComponent.Display(value));
                tabs.TabItems.Add(tab);
            }
        }
        AddTabs();
        if (mount.Children.Count < items.Count) mount.ChildrenChanged += AddTabs;
        return tabs;
    }
}