// Basic 1.0 TextField factory. Reuses the 0.8 native field construction (TextFieldRenderer.CreateField)
// and the per-occurrence InputGuard. No legacy RenderContext and no secret disclosure: an obscured
// field masks its display only; the bound model value still round-trips through the normal binding.
using A2UI.WinUI.Protocol;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace A2UI.WinUI.Rendering.Renderers;

/// <summary>
/// Renders a 1.0 TextField as a native TextBox (shortText, longText, number) or PasswordBox (obscured).
/// Usage: register <see cref="Factory"/> in a catalog, then mount a definition such as
/// {"component":"TextField","label":"Email","value":{"@path":"/email"},"placeholder":"user@example.com"}.
/// </summary>
internal static class TextField
{
    internal static readonly ComponentFactory Factory = new(Validate, _ => [], Create);

    // The Basic schema owns component shape checks. Keep this a narrow identity guard.
    private static bool Validate(JsonObject definition) =>
        definition["component"]?.GetValue<string>() == "TextField";

    private static FrameworkElement Create(JsonObject definition, MountedComponent mount)
    {
        var variant = definition["variant"]?.GetValue<string>() ?? "shortText";
        var field = TextFieldRenderer.CreateField(variant == "obscured", variant == "longText", variant);
        var guard = new InputGuard();

        void SetText(string text) => guard.Apply(() =>
        {
            if (field is TextBox box) box.Text = text;
            else ((PasswordBox)field).Password = text;
        });

        // The label is both the visible header and the automation name. A reactive
        // label must stay reactive; never capture a one-time name.
        mount.BindProperty("label", definition["label"], value =>
        {
            var text = MountedComponent.Display(value);
            if (field is TextBox box) box.Header = text;
            else ((PasswordBox)field).Header = text;
            if (definition[EnvelopeKeys.Accessibility]?["label"] is null)
                AutomationProperties.SetName(field, text);
        });
        if (definition.ContainsKey("placeholder"))
            mount.BindProperty("placeholder", definition["placeholder"], value =>
            {
                var text = MountedComponent.Display(value);
                if (field is TextBox box) box.PlaceholderText = text;
                else ((PasswordBox)field).PlaceholderText = text;
            });
        mount.BindProperty("value", definition["value"], value => SetText(MountedComponent.Display(value)));

        // A user edit writes once to the bound path, in the occurrence's own scope.
        // Model refreshes arrive inside the guard and never write back. PasswordBox
        // can defer PasswordChanged past the guard, so also compare the current
        // value before writing (frozen worker contract, deferred notifications).
        void Edited(string text)
        {
            if (guard.Applying) return;
            if (MountedComponent.Display(mount.ValueOf("value")) == text) return;
            mount.WriteProperty("value", JsonValue.Create(text));
        }
        // Own the edit lease so the handler detaches when the occurrence detaches.
        if (field is TextBox single)
        {
            void TextEdited(object sender, TextChangedEventArgs args) => Edited(single.Text);
            single.TextChanged += TextEdited;
            mount.Own(new RendererCleanup(() => single.TextChanged -= TextEdited));
        }
        else
        {
            var password = (PasswordBox)field;
            void PasswordEdited(object sender, object args) => Edited(password.Password);
            password.PasswordChanged += PasswordEdited;
            mount.Own(new RendererCleanup(() => password.PasswordChanged -= PasswordEdited));
        }
        return field;
    }
}