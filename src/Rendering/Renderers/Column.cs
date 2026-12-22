// Basic 1.0 Column factory: one Grid occurrence per mounted Column definition.
// Usage: register Factory with a NativeCatalog (CardHarness.Create does this for a
// card). The framework mounts child occurrences in declared order and applies each
// weight as SlotLength before Create runs, so every row reads its child's length.
// Example: children ["a","b"] with justify "spaceEvenly" renders spacer, a, spacer,
// b, spacer rows that split the height left over after natural sizing. A StackPanel
// cannot split remaining height, so the legacy ColumnRenderer and ContainerHelpers
// are not reused here; this adapter owns the row plan instead. Structural containers
// add no spacing of their own: the implementation guide assigns spacing to item
// margins, never to internal padding or gaps.
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace A2UI.WinUI.Rendering.Renderers;

/// <summary>Renders one Column occurrence as a vertical row layout with shared sizing.</summary>
internal static class ColumnAdapter
{
    internal static readonly ComponentFactory Factory = new(Validate, Children, Create, ChildTemplate.FromChildren);

    // BasicSchema owns enum, required and ChildList checks for the Basic catalog.
    // This guard keeps a non-Basic registration from mounting a malformed child list.
    private static bool Validate(JsonObject definition) => definition["children"] switch
    {
        JsonArray ids => ids.All(node => node is JsonValue { } atom && atom.GetValueKind() == JsonValueKind.String),
        JsonObject template => template["componentId"] is JsonValue && template["path"] is JsonValue,
        _ => false,
    };

    private static IEnumerable<string> Children(JsonObject definition) =>
        definition["children"] is JsonArray ids ? ids.Select(node => node!.GetValue<string>()) : [];

    private static FrameworkElement Create(JsonObject definition, MountedComponent mount)
    {
        var justify = definition["justify"]?.GetValue<string>() ?? "start";
        var align = definition["align"]?.GetValue<string>() ?? "stretch";
        var grid = new Grid();
        int[] rows = [];
        GridLength RowHeight(MountedComponent child)
        {
            var length = child.SlotLength;
            return justify == "stretch" && length.IsAuto ? new GridLength(1, GridUnitType.Star) : length;
        }
        void AddChild(int index)
        {
            int row = grid.RowDefinitions.Count;
            rows[index] = row;
            grid.RowDefinitions.Add(new RowDefinition { Height = mount.Children[index].Omitted ? new GridLength(0) : RowHeight(mount.Children[index]) });
            var view = mount.Children[index].View;
            view.HorizontalAlignment = align switch
            {
                "start" => HorizontalAlignment.Left,
                "center" => HorizontalAlignment.Center,
                "end" => HorizontalAlignment.Right,
                _ => HorizontalAlignment.Stretch,
            };
            Grid.SetRow(view, row);
            grid.Children.Add(view);
        }
        void AddSpacer(double weight)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(weight, GridUnitType.Star) });
        }
        void Rebuild()
        {
            rows = new int[mount.Children.Count];
            grid.RowDefinitions.Clear();
            grid.Children.Clear();
            int count = mount.Children.Count;
            bool hasChild = false;
            if (justify is "end" or "center" or "spaceEvenly") AddSpacer(1);
            if (justify == "spaceAround" && count > 0) AddSpacer(0.5);
            for (int i = 0; i < count; i++)
            {
                if (mount.Children[i].View.Visibility == Visibility.Collapsed &&
                    (!mount.Children[i].Pending || justify is "spaceBetween" or "spaceAround" or "spaceEvenly")) continue;
                if (hasChild && justify is "spaceBetween" or "spaceAround" or "spaceEvenly") AddSpacer(1);
                AddChild(i);
                hasChild = true;
            }
            if (justify == "spaceAround" && count > 0) AddSpacer(0.5);
            if (justify is "center" or "spaceEvenly") AddSpacer(1);
        }
        mount.SlotFilled += index => grid.RowDefinitions[rows[index]].Height = RowHeight(mount.Children[index]);
        mount.ChildrenChanged += Rebuild;
        Rebuild();
        // No native handler or lease is owned here: the mount nulls SlotFilled and
        // ChildrenChanged when the occurrence detaches, releasing these closures.
        return grid;
    }
}