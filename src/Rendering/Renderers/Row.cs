// Basic 1.0 Row factory: horizontal child slots, true main-axis distribution, per-child
// cross-axis alignment and star columns for positive weights. Structural containers add
// no spacing of their own; leaf controls own their margins. Usage:
//   catalog.Register(id, "Row", Row.Factory); then push createSurface with component Row.
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace A2UI.WinUI.Rendering.Renderers;

/// <summary>
/// Lays out referenced child slots horizontally. justify packs or distributes the run
/// along the main axis, align positions every child across the cross axis, and each
/// positive weight becomes a star share of the space left after automatic sizing.
/// The 0.8 RowRenderer approximated distribution by aligning its StackPanel itself;
/// that conflation is deliberately not reused here.
/// </summary>
internal static class Row
{
    private static readonly HashSet<string> JustifyValues = new(StringComparer.Ordinal)
        { "center", "end", "spaceAround", "spaceBetween", "spaceEvenly", "start", "stretch" };
    private static readonly HashSet<string> AlignValues = new(StringComparer.Ordinal)
        { "start", "center", "end", "stretch" };

    internal static readonly ComponentFactory Factory = new(Validate, Children, Create, ChildTemplate.FromChildren);

    private static string? Text(JsonObject definition, string key) =>
        definition[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool Identifier(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0;

    /// <summary>Rejects shapes a factory-only catalog's schema cannot catch. Basic wires
    /// are already checked by BasicSchema before this runs.</summary>
    private static bool Validate(JsonObject definition) =>
        (definition["justify"] is null || JustifyValues.Contains(Text(definition, "justify") ?? string.Empty)) &&
        (definition["align"] is null || AlignValues.Contains(Text(definition, "align") ?? string.Empty)) &&
        definition["children"] switch
        {
            JsonArray ids => ids.All(Identifier),
            JsonObject template => template.Count == 2 && Identifier(template["componentId"]) &&
                Identifier(template["path"]),
            _ => false,
        };

    private static IEnumerable<string> Children(JsonObject definition) =>
        definition["children"] is JsonArray ids ? ids.Select(id => id!.GetValue<string>()) : [];

    private static FrameworkElement Create(JsonObject definition, MountedComponent mount)
    {
        var justify = Text(definition, "justify") ?? "start";
        var cross = Text(definition, "align") switch
        {
            "start" => VerticalAlignment.Top,
            "center" => VerticalAlignment.Center,
            "end" => VerticalAlignment.Bottom,
            _ => VerticalAlignment.Stretch,
        };
        var grid = new Grid();
        int[] columns = [];

        // justify=stretch fills the main axis: an unweighted child takes an equal share
        // while a weighted child keeps its own star. Stretch here is not spacing.
        GridLength SlotWidth(int index)
        {
            var length = mount.Children[index].SlotLength;
            return justify == "stretch" && length.GridUnitType != GridUnitType.Star
                ? new GridLength(1, GridUnitType.Star)
                : length;
        }

        void Layout()
        {
            grid.ColumnDefinitions.Clear();
            grid.Children.Clear();
            columns = new int[mount.Children.Count];
            int column = 0;
            void Spacer(double weight)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star) });
                column++;
            }
            if (justify is "end" or "center" or "spaceEvenly") Spacer(1);
            if (justify == "spaceAround") Spacer(0.5);
            bool hasChild = false;
            for (int i = 0; i < mount.Children.Count; i++)
            {
                var child = mount.Children[i];
                if (child.View.Visibility == Visibility.Collapsed &&
                    (!child.Pending || justify is "spaceBetween" or "spaceAround" or "spaceEvenly")) continue;
                if (hasChild && justify is "spaceBetween" or "spaceAround" or "spaceEvenly") Spacer(1);
                hasChild = true;
                columns[i] = column;
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = child.Omitted ? new GridLength(0) : SlotWidth(i) });
                child.View.VerticalAlignment = cross;
                Grid.SetColumn(child.View, column);
                grid.Children.Add(child.View);
                column++;
            }
            if (justify == "spaceAround") Spacer(0.5);
            if (justify is "center" or "spaceEvenly") Spacer(1);
        }

        // Template children grow through the shared slot events; static lists cannot change.
        mount.ChildrenChanged += Layout;
        mount.SlotFilled += index => grid.ColumnDefinitions[columns[index]].Width = SlotWidth(index);
        Layout();
        return grid;
    }
}