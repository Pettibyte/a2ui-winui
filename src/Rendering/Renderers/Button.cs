// Basic 1.0 Button factory. Variant styling reuses ButtonRenderer.CreateButton;
// Click dispatches through the mount, so checks, activation and disclosure
// stay with the shared session instead of a 0.8 action sink.
using A2UI.WinUI.Protocol;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace A2UI.WinUI.Rendering.Renderers;

/// <summary>
/// Renders one Basic Button occurrence: a native button wrapping its single child view.
/// Usage: register <see cref="Factory"/> for "Button". The explicit
/// <c>@accessibility</c> label is applied by the mount after creation and replaces
/// the inferred child-text name; the inferred name tracks later child text changes.
/// </summary>
internal static class ButtonAdapter
{
    private static readonly HashSet<string> Variants = new(StringComparer.Ordinal) { "default", "primary", "borderless" };

    internal static readonly ComponentFactory Factory = new(Validate, Children, Create);

    private static bool Validate(JsonObject definition) =>
        definition["child"] is JsonValue && definition["action"] is JsonObject &&
        (definition["variant"] is null ||
            definition["variant"] is JsonValue value &&
            value.TryGetValue<string>(out var variant) && Variants.Contains(variant));

    private static IEnumerable<string> Children(JsonObject definition) => [(string)definition["child"]!];

    private static FrameworkElement Create(JsonObject definition, MountedComponent mount)
    {
        var variant = definition["variant"]?.GetValue<string>() ?? "default";
        var child = mount.Children.SingleOrDefault();
        var button = ButtonRenderer.CreateButton(child?.View, variant == "primary");
        if (variant == "borderless")
        {
            button.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            button.BorderThickness = new Thickness(0);
        }
        // Implicit label inference: visible child text names the button for
        // screen readers. An explicit @accessibility label is applied after
        // this and wins, so only infer when the definition has none. Keep the
        // inferred name in sync while the child text is bound.
        void InferLabel(MountedComponent content)
        {
            if (content.View is not TextBlock label || definition[EnvelopeKeys.Accessibility]?["label"] != null) return;
            void Sync() => AutomationProperties.SetName(button, label.Text);
            Sync();
            content.PropertyChanged += name => { if (name == "text") Sync(); };
        }
        if (child != null) InferLabel(child);
        else mount.ChildrenChanged += () =>
        {
            if (mount.Children.SingleOrDefault() is not { } recovered) return;
            button.Content = recovered.View;
            button.IsEnabled = mount.Children.Count > 0 && mount.Checks.IsValid;
            InferLabel(recovered);
        };
        void Click(object sender, RoutedEventArgs args) => _ = mount.InvokeAsync(definition["action"]!.AsObject());
        button.Click += Click;
        mount.Own(new RendererCleanup(() => button.Click -= Click));
        button.IsEnabled = mount.Children.Count > 0 && mount.Checks.IsValid;
        mount.ChecksChanged += checks => button.IsEnabled = mount.Children.Count > 0 && checks.IsValid;
        return button;
    }
}
