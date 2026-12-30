// Basic 1.0 Modal factory. The trigger child mounts inline; the content child is
// owned but attached only while its ContentDialog is open. Closing returns focus
// to the trigger; detachment hides the dialog. Usage: CardHarness registers Factory.
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace A2UI.WinUI.Rendering.Renderers;

/// <summary>Modal entry point: trigger child visible, content child shown on activation.</summary>
internal static class Modal
{
    internal static readonly ComponentFactory Factory = new(Validate, Children, Create);

    private static bool Validate(JsonObject def) => Id(def["trigger"]) && Id(def["content"]);

    private static bool Id(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var id) && id.Length > 0;

    // Ordered slots: trigger first, then content, matching the pinned declaration.
    private static IEnumerable<string> Children(JsonObject def) =>
        [def["trigger"]!.GetValue<string>(), def["content"]!.GetValue<string>()];

    private static FrameworkElement Create(JsonObject def, MountedComponent mount)
    {
        if (mount.Children.Count == 2) return Attach(mount);

        // Keep an incomplete trigger (possibly an actionable Button) off
        // the visual tree until both slots have been admitted.
        var host = new Border();
        mount.ChildrenChanged += () =>
        {
            if (mount.Children.Count == 2 && host.Child == null) host.Child = Attach(mount);
        };
        return host;
    }

    private static FrameworkElement Attach(MountedComponent mount)
    {
        var trigger = mount.Children[0];
        // An interactive trigger consumes its own click. Wrap other views in a focusable target.
        var entry = trigger.View as ButtonBase ?? ModalRenderer.CreateTrigger(trigger.View);
        var content = mount.Children[1];
        ContentDialog? dialog = null;
        var detached = false;
        async void Open(object sender, RoutedEventArgs args)
        {
            // One dialog per occurrence. A trigger outside any XAML root cannot show.
            if (detached || dialog != null || entry.XamlRoot is not { } root) return;
            var opened = ModalRenderer.CreateDialog(root, null, content.View, RendererStrings.Get("A2UI_ModalClose"));
            dialog = opened;
            try { await opened.ShowAsync(); }
            catch { /* The host already shows another dialog; the trigger stays usable. */ }
            finally
            {
                opened.Content = null;
                dialog = null;
                if (!detached) entry.Focus(FocusState.Programmatic);
            }
        }
        entry.Click += Open;
        mount.Own(new RendererCleanup(() =>
        {
            detached = true;
            entry.Click -= Open;
            if (dialog != null)
            {
                try { dialog.Hide(); }
                catch { /* Already closed; teardown continues. */ }
            }
        }));
        return entry;
    }
}