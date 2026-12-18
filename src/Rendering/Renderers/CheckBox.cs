// Basic 1.0 CheckBox factory. Reuses the 0.8 CheckBoxRenderer decision: construct the
// native CheckBox directly and suppress feedback with the shared InputGuard.
using System.Text.Json.Nodes;
using A2UI.WinUI.Expressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace A2UI.WinUI.Rendering.Renderers;

/// <summary>
/// Renders one toggleable CheckBox with a bound DynamicString label and DynamicBoolean value.
/// Usage: NativeCatalog.Register(Basic, "CheckBox", CheckBoxAdapter.Factory) before mounting.
/// </summary>
internal static class CheckBoxAdapter
{
    // The pinned Basic schema validates the component shape before mounting. The factory
    // only rechecks the two required properties for catalogs without a schema.
    internal static readonly ComponentFactory Factory = new(Validate, _ => [], Create);

    private static bool Validate(JsonObject definition) =>
        definition["label"] != null && definition["value"] != null;

    private static FrameworkElement Create(JsonObject definition, MountedComponent mount)
    {
        var box = new CheckBox();
        mount.BindProperty("label", definition["label"], value => box.Content = MountedComponent.Display(value));
        var guard = new InputGuard();
        mount.BindProperty("value", definition["value"],
            value => guard.Apply(() => box.IsChecked = ValidationResult.Boolean(value)), boolean: true);

        // One user toggle writes once to the originating scope. A model apply is fenced
        // by the guard; a deferred duplicate is fenced by comparing the current value.
        void Toggle(object sender, RoutedEventArgs args)
        {
            if (guard.Applying) return;
            var current = JsonValue.Create(box.IsChecked == true);
            if (JsonNode.DeepEquals(current, mount.ValueOf("value"))) return;
            mount.WriteProperty("value", current);
        }
        box.Checked += Toggle;
        box.Unchecked += Toggle;
        mount.Own(new RendererCleanup(() =>
        {
            box.Checked -= Toggle;
            box.Unchecked -= Toggle;
        }));
        return box;
    }
}