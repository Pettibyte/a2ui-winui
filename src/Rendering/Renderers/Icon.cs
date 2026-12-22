// Basic 1.0 Icon factory. The card test registers it through CardHarness; production registration waits for integration.
using A2UI.WinUI.Protocol;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace A2UI.WinUI.Rendering.Renderers;

/// <summary>
/// Renders one Basic 1.0 Icon using the 0.8 glyph map or native path geometry.
/// Register through NativeCatalog.Register before mounting; the surface binds "name"
/// reactively and applies "@accessibility" to the returned view.
/// </summary>
internal static class IconAdapter
{
    // 1.0 enum names absent from the 0.8 map, verified against the installed Segoe Fluent Icons font.
    // Additional Segoe Fluent media glyphs used by the 1.0 Basic catalog.
    private static readonly IReadOnlyDictionary<string, string> Additions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["fastForward"] = "\uEB9D",
        ["rewind"] = "\uEB9E",
        ["play"] = "\uE768",
        ["pause"] = "\uE769",
        ["stop"] = "\uE71A",
        ["skipPrevious"] = "\uE892",
        ["skipNext"] = "\uE893",
        ["volumeDown"] = "\uE993",
        ["volumeUp"] = "\uE995",
        ["volumeMute"] = "\uE74F",
        ["volumeOff"] = "\uE992",
    };

    internal static readonly ComponentFactory Factory = new(Validate, _ => [], Create);

    // The pinned Basic schema enforces the full component shape. The factory only
    // re-asserts the two inputs it renders, so a detached catalog cannot mount a stub.
    private static bool Validate(JsonObject definition) =>
        definition["component"]?.GetValue<string>() == "Icon" && definition.ContainsKey("name");

    private static FrameworkElement Create(JsonObject definition, MountedComponent mount)
    {
        var icon = IconRenderer.CreateIcon();
        // Keep the bare FontIcon for named literals. A binding can change representation
        // without remounting, so its stable host owns the accessibility properties.
        Border? host = definition["name"] is JsonObject ? new Border() : null;
        FrameworkElement view = host ?? (FrameworkElement)icon;
        if (host != null) AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        if (definition[EnvelopeKeys.Accessibility]?["label"] is null)
            AutomationProperties.SetAccessibilityView(view, AccessibilityView.Raw);

        mount.BindProperty("name", definition["name"], value =>
        {
            if (host != null && value is JsonObject { Count: 1 } obj &&
                GeometryFor(Display(obj["svgPath"])) is { } geometry)
            {
                var path = new PathIcon { Data = geometry, Width = icon.FontSize, Height = icon.FontSize };
                AutomationProperties.SetAccessibilityView(path, AccessibilityView.Raw);
                host.Child = path;
                return;
            }
            icon.Glyph = Glyph(Display(value));
            if (host != null && host.Child != icon) host.Child = icon;
        });
        return view;
    }

    private static string Glyph(string? name) =>
        name is not null && Additions.TryGetValue(name, out var glyph) ? glyph : IconRenderer.MapName(name);

    // No XML, URI or loader. Bound the numeric operands before handing the path
    // grammar to WinUI. F1 selects SVG's default nonzero winding rule.
    private static readonly Regex Number = new(@"[+-]?(?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE][+-]?[0-9]+)?",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    private static Geometry? GeometryFor(string? data)
    {
        if (data is not { Length: > 0 and <= SvgGeometryBudget.MaxAttributeChars } ||
            data.AsSpan().TrimStart() is not ['M' or 'm', ..] ||
            data.AsSpan().ContainsAnyExcept("MmZzLlHhVvCcSsQqTtAaEe0123456789+-. ,\t\r\n")) return null;

        const int coordinateLimit = 1_000_000;
        int operands = 0;
        foreach (var match in Number.EnumerateMatches(data))
        {
            if (++operands > SvgGeometryBudget.MaxElements ||
                !double.TryParse(data.AsSpan(match.Index, match.Length), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var number) || Math.Abs(number) > coordinateLimit)
                return null;
        }
        try
        {
            if (XamlBindingHelper.ConvertValue(typeof(Geometry), "F1 " + data) is not PathGeometry shape) return null;
            var bounds = shape.Bounds;
            if (!(bounds.Width > 0 && bounds.Height > 0 && bounds.Width <= coordinateLimit &&
                bounds.Height <= coordinateLimit)) return null;
            // A single straight segment has no fill even when its bounding box is nonempty.
            return shape.Figures.Count == 1 && shape.Figures[0].Segments.Count == 1 &&
                shape.Figures[0].Segments[0] is LineSegment ? null : shape;
        }
        catch (ArgumentException) { return null; }
    }

    private static string? Display(JsonNode? value) =>
        value is JsonValue text && text.TryGetValue<string>(out var name) ? name : null;
}