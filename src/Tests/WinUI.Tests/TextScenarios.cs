// Pinned expression and @index scenarios. Only Text is a product view; container stubs expose child slots.
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Xaml.Controls;
using TextRenderer = A2UI.WinUI.Rendering.Renderers.Text;

internal static class TextScenarios
{
    internal static ComponentFactory Container { get; } = new(_ => true,
        def => def["children"]!.AsArray().Select(n => (string)n!), (_, owner) =>
        {
            var stack = new StackPanel();
            foreach (var child in owner.Children) stack.Children.Add(child.View);
            return stack;
        }, ChildTemplate.FromChildren);

    internal static ComponentFactory CheckOwner { get; } = new(_ => true, _ => [], (_, _) => new Border());

    internal static void Run(StackPanel panel, string corpus)
    {
        foreach (var row in JsonNode.Parse(File.ReadAllText(Path.Combine(corpus, "text.json")))!.AsArray())
        {
            var test = row!["case"]!;
            var key = $"{row["suite"]} {test["name"]}";
            void Check(bool valid) { if (!valid) throw new InvalidOperationException(key); }
            using var router = A2UIRouter.Create(panel.DispatcherQueue);
            router.EnableVersionOne(new());
            var catalog = router.Catalog!;
            catalog.Functions.RegisterBuiltin("basic", "formatString");
            var text = new Dictionary<string, TextBlock>();
            catalog.Register("basic", "Text", TextRenderer.Factory with
            {
                Create = (definition, owner) =>
                {
                    var view = (TextBlock)TextRenderer.Factory.Create(definition, owner);
                    var suffix = owner.Scope.Index is int index ? $"_{index}" : "";
                    text.Add(owner.DefinitionId + suffix, view);
                    return view;
                },
            });
            foreach (var type in new[] { "Column", "Row", "List" })
                catalog.Register("basic", type, Container);
            // The probe supplies a view only. The production occurrence owns all checks.
            if ((string?)row["suite"] == "core/validation_result.yaml")
                catalog.Register("basic", "TextField", CheckOwner);
            var errors = new List<SurfaceFault>();
            router.Rejected += errors.Add;
            VersionedSurface? mounted = null;
            router.VersionedCreated += surface => { mounted = surface; panel.Children.Add(surface.Root); };
            router.SurfaceDeleted += (_, _) => panel.Children.Clear();
            foreach (var step in test["steps"]!.AsArray())
            {
                foreach (var message in step!["payload"]!.AsArray()) router.Push(message!.ToJsonString());
                if (step["expectError"] is { } expected)
                {
                    var fault = errors.Single();
                    Check(fault.Category == (string?)expected["category"] && fault.Message.Contains((string)expected["message"]!, StringComparison.Ordinal));
                    Check(mounted == null && panel.Children.Count == 0);
                }
                else Check(errors.Count == 0);
            }
            if (test["expect"]?["surfaces"] is JsonObject surfaces)
            {
                panel.UpdateLayout();
                Check(mounted != null && surfaces.Single().Key == mounted.Id);
                if (surfaces.Single().Value!["isValid"] != null)
                {
                    var root = mounted!.Tree!;
                    var checks = root.Checks;
                    var result = surfaces.Single().Value!;
                    Check(root.DefinitionId == "root" && root.View.XamlRoot == panel.XamlRoot && !checks.Pending);
                    Check(checks.IsValid == (bool)result["isValid"]!["root"]!);
                    Check(JsonNode.DeepEquals(result["validationErrors"]!["root"],
                        new JsonArray(checks.Errors.Select(e => JsonValue.Create(e.Message)).ToArray())));
                    if (result["validationResults"] != null)
                        Check(JsonNode.DeepEquals(result["validationResults"]!["root"],
                            new JsonArray(checks.Results.Select(r => r.Details.DeepClone()).ToArray())));
                }
                else
                {
                    var expected = surfaces.Single().Value!["components"]!.AsObject();
                    Check(expected.Count == text.Count && text.Values.Distinct().Count() == text.Count);
                    foreach (var (id, component) in expected)
                    {
                        var view = text[id];
                        Check(view.XamlRoot == panel.XamlRoot && view.Text == (string?)component!["text"]);
                        if (component!["component"] != null) Check((string?)component["component"] == "Text");
                    }
                }
            }
            router.ResetAll();
            Check(panel.Children.Count == 0 && (mounted == null || mounted.Data.SubscriptionCount == 0));
            NativeEvidence.Emit(new Receipt.Passed((string)row["suite"]!, (string)test["name"]!));
        }
    }
}
