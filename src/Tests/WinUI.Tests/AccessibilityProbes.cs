// AccessibilityProbes.Run mounts the pinned scenarios and checks shared native properties only.
// Layout and input probes use sibling factories except for the production Button,
// whose native accessible name is part of this contract.
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

internal static class AccessibilityProbes
{
    internal static void Run(StackPanel panel, string corpus)
    {
        var cases = JsonNode.Parse(File.ReadAllBytes(Path.Combine(corpus, "accessibility.json")))!.AsArray();
        foreach (var scenario in cases.OfType<JsonObject>())
        {
            var sibling = new ComponentFactory(_ => true, Children, (_, owner) =>
            {
                var group = new StackPanel();
                foreach (var child in owner.Children) group.Children.Add(child.View);
                return group;
            });
            string[] names = ["Card", "Column", "Button", "Icon", "TextField", "CheckBox", "ChoicePicker"];
            var factories = names.ToDictionary(name => name, _ => sibling);
            factories["Button"] = A2UI.WinUI.Rendering.Renderers.ButtonAdapter.Factory;
            using var router = CardHarness.Create(panel, "Text", A2UI.WinUI.Rendering.Renderers.Text.Factory, factories);
            VersionedSurface? surface = null;
            router.VersionedCreated += s => { surface = s; panel.Children.Add(s.Root); };
            router.SurfaceDeleted += (_, _) => panel.Children.Clear();
            var errors = new List<string>();
            router.VersionedError += errors.Add;
            void Check(bool ok, string field)
            {
                if (!ok) throw new InvalidOperationException($"{scenario["name"]}: {field} {string.Join(',', errors)}");
            }
            var steps = scenario["steps"] as JsonArray ?? new JsonArray(scenario.DeepClone());
            MountedComponent? initial = null;
            foreach (var step in steps.OfType<JsonObject>())
            {
                foreach (var message in step["messages"]!.AsArray()) router.PushFixture(message!.ToJsonString());
                panel.UpdateLayout();
                Check(errors.Count == 0 && surface?.Tree != null, "mount");
                initial ??= surface!.Tree!;
                Check(surface!.Tree == initial, "stable root");
                var nodes = Visit(initial).ToDictionary(n => n.DefinitionId);
                foreach (var (id, expected) in step["assertions"]!["accessibilityTree"]!.AsObject())
                {
                    var node = nodes[id];
                    var view = node.View;
                    Check(view.XamlRoot != null && view.XamlRoot == panel.XamlRoot, id);
                    if (expected!["label"] is { } label)
                        Check(AutomationProperties.GetName(view) == (string)label!, "label");
                    if (expected["description"] is { } help) Check(AutomationProperties.GetHelpText(view) == (string)help!, "description");
                    if (expected["live"] is { } live) Check(AutomationProperties.GetLiveSetting(view).ToString().ToLowerInvariant() == (string)live!, "live");
                    if (expected["hidden"] is { } hidden) Check(AutomationProperties.GetAccessibilityView(view) ==
                        ((bool)hidden ? AccessibilityView.Raw : AccessibilityView.Content), "hidden");
                }
            }
            router.ResetAll();
            Check(panel.Children.Count == 0 && surface!.Data.SubscriptionCount == 0, "teardown");
            NativeEvidence.Emit(new Receipt.Accessibility((string)scenario["name"]!));
        }
        NativeEvidence.Emit(new Receipt.Check("accessibility"));
    }

    private static IEnumerable<string> Children(JsonObject definition)
    {
        if (definition["child"] is { } child) yield return (string)child!;
        if (definition["children"] is JsonArray children)
            foreach (var item in children) yield return (string)item!;
    }

    private static IEnumerable<MountedComponent> Visit(MountedComponent node)
    {
        yield return node;
        foreach (var child in node.Children.SelectMany(Visit)) yield return child;
    }
}
