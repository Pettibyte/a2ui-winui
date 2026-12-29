// Test-only parent and input factories. No production Phase 2 control is registered here.
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using A2UI.WinUI.Rendering.Renderers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

internal static class SlotTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    // Exercise the extension contract without shipping a Basic layout factory.
    private static void Sizing(StackPanel panel)
    {
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new());
        router.Catalog!.Register("test", "Harness", new(_ => true,
            def => def["children"]!.AsArray().Select(node => (string)node!), (_, parent) =>
            {
                var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
                for (int i = 0; i < parent.Children.Count; i++)
                {
                    var slot = parent.Children[i];
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = slot.SlotLength });
                    Grid.SetColumn(slot.View, i);
                    grid.Children.Add(slot.View);
                }
                parent.SlotFilled += i => grid.ColumnDefinitions[i].Width = parent.Children[i].SlotLength;
                return grid;
            }));
        VersionedSurface? surface = null;
        router.VersionedCreated += current => { surface = current; panel.Children.Add(current.Root); };
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        router.Push("""{"version":"1.0","createSurface":{"surfaceId":"sizing","catalogId":"test","components":[{"component":"Harness","id":"root","children":["first","later","label"]},{"component":"Text","id":"first","@catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","text":"A","weight":1},{"component":"Text","id":"label","@catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","text":"Label"}]}}""");
        var grid = (Grid)surface!.Tree!.View;
        var placeholder = grid.Children[1];
        var columns = grid.ColumnDefinitions;
        Check(columns[1].Width.IsAuto && columns[2].Width.IsAuto, "natural sizing");
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"sizing","components":[{"component":"Text","id":"later","@catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","text":"B","weight":3}]}}""");
        Check(surface.Tree.View == grid && grid.Children[1] == placeholder && placeholder is Border { Child: TextBlock { Text: "B" } },
            "late slot retained its grid position");
        double previous = 0;
        foreach (var width in new[] { 240, 360 })
        {
            grid.Width = width;
            panel.UpdateLayout();
            var first = columns[0].ActualWidth;
            Check(first > previous && Math.Abs(columns[1].ActualWidth - 3 * first) <= 3 &&
                columns[2].ActualWidth > 0 && Math.Abs(first + columns[1].ActualWidth + columns[2].ActualWidth - width) <= 2,
                "weighted slots divide remaining space");
            previous = first;
        }
        router.ResetAll();
        Check(panel.Children.Count == 0, "sizing harness detached");
        NativeEvidence.Emit(new Receipt.Check("weighted-slots"));
    }

    private static void DepthRecovery(StackPanel panel)
    {
        using var router = A2UIRouter.Create(panel.DispatcherQueue,
            limits: new RendererLimits { MaxDepth = 63, MaxExpandedNodes = 100 });
        router.EnableVersionOne(new());
        router.Catalog!.Register("test", "Link", new(_ => true,
            def => def["child"] is { } child ? [(string)child!] : [],
            (_, parent) => new Border { Child = parent.Children.SingleOrDefault()?.View }));
        VersionedSurface? surface = null;
        var errors = new List<string>();
        router.VersionedCreated += current => { surface = current; panel.Children.Add(current.Root); };
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        router.VersionedError += errors.Add;
        router.Push("""{"version":"1.0","createSurface":{"surfaceId":"chain","catalogId":"test"}}""");
        void Send(int count)
        {
            var links = new JsonArray();
            for (int i = 0; i < count; i++)
            {
                var link = new JsonObject { ["component"] = "Link", ["id"] = i == 0 ? "root" : $"node{i}" };
                if (i + 1 < count) link["child"] = $"node{i + 1}";
                links.Add(link);
            }
            router.Push(new JsonObject
            {
                ["version"] = "1.0",
                ["updateComponents"] = new JsonObject { ["surfaceId"] = "chain", ["components"] = links },
            }.ToJsonString());
        }
        Send(64);
        var tree = surface!.Tree!;
        var view = (Border)tree.View;
        for (int i = 1; i < 64; i++) view = (Border)view.Child;
        Check(view.Child == null && errors.Count == 0, "64 native links");
        Send(65);
        Check(errors.SequenceEqual(["INTEGRITY_ERROR"]) && surface.Tree == tree && surface.Definitions.Count == 64 &&
            view.Child == null, "depth overflow rejected atomically");
        Send(2);
        Check(errors.Count == 1 && surface.Tree != tree && surface.Tree!.Children.Single().Children.Count == 0,
            "depth recovery");
        router.ResetAll();
        Check(panel.Children.Count == 0, "depth teardown");
        NativeEvidence.Emit(new Receipt.Check("depth"));
    }

    internal static ComponentFactory Repeater { get; } = new(def => def["children"] != null,
            def => def["children"]!.AsArray().Select(node => node!.GetValue<string>()), (_, owner) =>
            {
                var stack = new StackPanel();
                void Reconcile()
                {
                    while (stack.Children.Count > owner.Children.Count) stack.Children.RemoveAt(stack.Children.Count - 1);
                    while (stack.Children.Count < owner.Children.Count) stack.Children.Add(owner.Children[stack.Children.Count].View);
                }
                owner.ChildrenChanged += Reconcile;
                Reconcile();
                return stack;
            }, ChildTemplate.FromChildren);

    internal static void Run(StackPanel panel)
    {
        DepthRecovery(panel);
        Sizing(panel);
        using var router = A2UIRouter.Create(panel.DispatcherQueue,
            limits: new RendererLimits { MaxNodes = 10, MaxExpandedNodes = 100 });
        router.EnableVersionOne(new());
        var catalog = router.Catalog!;
        var inputs = new List<MountedComponent>();
        int edits = 0, detached = 0;
        catalog.Register("test", "Repeater", Repeater);
        catalog.Register("test", "Editor", new(_ => true, _ => [], (def, owner) =>
        {
            inputs.Add(owner);
            var box = (TextBox)TextFieldRenderer.CreateField(false, false, "shortText");
            var guard = new InputGuard();
            void Changed(TextBox sender, TextBoxTextChangingEventArgs args)
            {
                if (guard.Applying) return;
                edits++;
                Check(owner.WriteProperty("value", sender.Text), "editor write");
            }
            box.TextChanging += Changed;
            owner.Own(new RendererCleanup(() =>
            {
                box.TextChanging -= Changed;
                detached++;
            }));
            owner.BindProperty("value", def["value"], value =>
                guard.Apply(() => box.Text = MountedComponent.Display(value)));
            owner.Bind(JsonNode.Parse("""{"@call":"@index","args":{}}"""),
                value => box.Tag = MountedComponent.Display(value));
            return box;
        }, AllowedParents: new HashSet<string> { "Repeater" }));
        VersionedSurface? surface = null;
        var errors = new List<string>();
        router.VersionedCreated += current => { surface = current; panel.Children.Add(current.Root); };
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        router.VersionedError += errors.Add;
        router.Push("""{"version":"1.0","createSurface":{"surfaceId":"items","catalogId":"test","metadata":{"extensions":{"example_app":1}},"dataModel":{"rows":[]},"components":[{"id":"root","component":"Repeater","children":{"componentId":"editor","path":"/rows"}}]}}""");
        Check(surface!.Metadata!["extensions"]!["example_app"]!.GetValue<int>() == 1, "surface metadata");
        var stack = (StackPanel)((Border)surface.Root).Child;
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"items","components":[{"id":"editor","component":"Editor","value":{"@path":"name"},"@metadata":{"extensions":{"example_app":2}}}]}}""");
        var model = surface.Data;
        Check(model.Write("/rows", JsonNode.Parse("""[{"name":"Ada"},{"name":"Lin"}]""")), "late template");
        var first = (TextBox)stack.Children[0];
        var second = (TextBox)stack.Children[1];
        Check(inputs.Count == 2 && first.Text == "Ada" && second.Text == "Lin" && first != second, "separate occurrences");
        Check(inputs[0].Metadata!["extensions"]!["example_app"]!.GetValue<int>() == 2, "instance metadata");
        panel.UpdateLayout();
        Check(first.Focus(FocusState.Keyboard), "focus first input");
        first.Select(1, 2);
        Check(inputs[1].Write("name", "Sam") && second.Text == "Sam" && first.Text == "Ada", "scoped write");
        Check(edits == 0, "model refresh did not write back");
        second.Text = "Pat";
        Check(edits == 1 && (string?)model.Read("/rows/1/name") == "Pat" && first.Text == "Ada", "one scoped edit");
        Check(inputs[1].Write("name", "Sam") && edits == 1, "restore via model without feedback");
        Check(model.Write("/rows/2", new JsonObject { ["name"] = "Eve" }), "append");
        Check(stack.Children.Count == 3 && first == stack.Children[0] && first.SelectionLength == 2 &&
            first.FocusState != FocusState.Unfocused, "unrelated edit preserved focus and selection");
        Check(model.Write("/rows", JsonNode.Parse("""[{"name":"Ada"}]""") ) && stack.Children.Count == 1 &&
            !inputs[1].Write("name", "stale") && model.SubscriptionCount == 2, "remove occurrences");
        Check(model.Write("/rows", JsonNode.Parse("""[{"name":"Eve"},{"name":"Ada"},{"name":"Lin"}]""")), "insert before Ada");
        var active = inputs.TakeLast(2).ToArray();
        Check(stack.Children.Cast<TextBox>().Select(box => (box.Text, (string)box.Tag))
            .SequenceEqual([("Eve", "0"), ("Ada", "1"), ("Lin", "2")]), "indices after insert");
        Check(model.Write("/rows", JsonNode.Parse("""[{"name":"Lin"},{"name":"Eve"},{"name":"Ada"}]""")) &&
            active[0].Write("name", "Eva") && model.Read("/rows/1/name")!.GetValue<string>() == "Eva" &&
            stack.Children.Cast<TextBox>().Select(box => (box.Text, (string)box.Tag))
                .SequenceEqual([("Lin", "0"), ("Eva", "1"), ("Ada", "2")]), "write after reorder");
        Check(!inputs[1].Write("name", "stale") && second.Text == "Sam", "old slot remains detached after regrowth");
        Check(model.Write("/rows", JsonNode.Parse("""[{"name":"Lin"}]""")) &&
            active.All(mount => !mount.Write("name", "stale")) && model.SubscriptionCount == 2, "remove reordered slots");
        second.Text = "detached";
        Check(detached == inputs.Count - 1 && edits == 1 && model.Read("/rows/1") == null, "owned handlers released");
        var tooMany = new JsonArray(Enumerable.Range(0, 11).Select(_ => new JsonObject()).ToArray());
        Check(model.Write("/rows", tooMany) && stack.Children.Count == 9, "resolver truncation");
        Check(model.Write("/rows", JsonNode.Parse("""[{"name":"Ada"}]""")), "restore single row");
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"items","components":[{"id":"root","component":"Repeater","children":["root"]}]}}""");
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"items","components":[{"id":"root","component":"Editor"}]}}""");
        Check(errors.SequenceEqual(["INTEGRITY_ERROR", "UNALLOWED_PARENT"]) && stack.Children.Single() == first, "invalid changes atomic");
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"items","components":[{"id":"root","component":"Text","@catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","text":"replacement"}]}}""");
        Check(((Border)surface.Root).Child is TextBlock { Text: "replacement" } && model.SubscriptionCount == 0, "type replacement cleanup");
        router.ResetAll();
        Check(panel.Children.Count == 0, "slots detached");
        Check(detached == inputs.Count, "all editor leases released");
        NativeEvidence.Emit(new Receipt.Check("guarded-edit"));
        NativeEvidence.Emit(new Receipt.Check("template-slots"));
    }
}
