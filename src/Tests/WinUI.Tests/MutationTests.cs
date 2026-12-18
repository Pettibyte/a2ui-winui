// Run MutationTests.Run(panel) on the test window dispatcher. All factories here are probes.
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Xaml.Controls;

internal static class MutationTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static void Run(StackPanel panel)
    {
        RemovingOuterRowsSkipsInnerGrowth(panel);
        var failures = new List<Exception>();
        foreach (var mode in new[] { "growth", "slot", "property", "metadata" })
        {
            try { Replay(panel, mode); }
            catch (Exception error) { failures.Add(new InvalidOperationException(mode, error)); }
            finally { panel.Children.Clear(); }
        }
        if (failures.Count > 0) throw new AggregateException(failures);
        Console.WriteLine("PASS: template growth and repeated slot, property and metadata rollback with retry");
    }

    private static void RemovingOuterRowsSkipsInnerGrowth(StackPanel panel)
    {
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new());
        var created = 0;
        router.Catalog!.Register("test", "Repeat", new(_ => true, _ => [],
            (_, _) => new StackPanel(), ChildTemplate.FromChildren));
        router.Catalog.Register("test", "Probe", new(_ => true, _ => [], (_, _) =>
        {
            created++;
            return new Border();
        }));
        VersionedSurface? surface = null;
        router.VersionedCreated += current => surface = current;
        router.Push("""
            {"version":"1.0","createSurface":{"surfaceId":"s","catalogId":"test","dataModel":{"rows":[{},{}],"items":[]},"components":[{"component":"Repeat","id":"root","children":{"componentId":"inner","path":"/rows"}},{"component":"Repeat","id":"inner","children":{"componentId":"leaf","path":"/items"}},{"component":"Probe","id":"leaf"}]}}
            """);
        var root = surface!.Tree!;
        Check(root.Children.Count == 2 && created == 0, "initial nested rows");
        Check(surface.Data.Write("/", JsonNode.Parse("""{"rows":[],"items":[{},{}]}""")) &&
            root.Children.Count == 0 && created == 0, "removed rows prepared unreachable descendants");
        Check(surface.Data.Write("/rows", JsonNode.Parse("[{}]")) &&
            root.Children.Single().Children.Count == 2 && created == 2, "regrown rows missed absolute list");
        router.ResetAll();
        Check(surface.Data.SubscriptionCount == 0, "nested subscriptions");
    }

    private static void Replay(StackPanel panel, string mode)
    {
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new());
        var catalog = router.Catalog!;
        var reject = false;
        var calls = 0;
        void Probe(string kind)
        {
            if (reject && kind == mode && ++calls == 2) throw new FormatException("second occurrence rejected");
        }
        catalog.Register("test", "Group", new(_ => true, d => d["children"]!.AsArray().Select(c => (string)c!), (_, owner) =>
        {
            var stack = new StackPanel();
            void Sync()
            {
                stack.Children.Clear();
                foreach (var item in owner.Children) stack.Children.Add(item.View);
            }
            Sync();
            owner.ChildrenChanged += Sync;
            owner.SlotFilled += _ => Probe("slot");
            return stack;
        }, ChildTemplate.FromChildren));
        catalog.Register("test", "Probe", new(_ => true, _ => [], (def, owner) =>
        {
            var text = new TextBlock();
            owner.Bind(new JsonObject { ["@path"] = "/flag" }, _ => { });
            owner.BindProperty("value", def["value"], v => text.Text = (string?)v ?? "");
            owner.PropertyChanged += _ => Probe("property");
            owner.MetadataChanged += () => Probe("metadata");
            if ((string?)def["value"] == "bad") Probe("growth");
            return text;
        }));
        VersionedSurface? surface = null;
        router.VersionedCreated += current => { surface = current; panel.Children.Add(current.Root); };
        var errors = new List<string>();
        router.VersionedError += errors.Add;
        var children = mode == "growth" ? """{"componentId":"leaf","path":"/rows"}""" : """["leaf","leaf","leaf"]""";
        router.Push("""{"version":"1.0","createSurface":{"surfaceId":"s","catalogId":"test","dataModel":{"rows":[]}}}""");
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"s","components":[{"component":"Group","id":"root","children":CHILDREN}]}}""".Replace("CHILDREN", children));
        void Leaf(string value, int tag) => router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"s","components":[{"component":"Probe","id":"leaf","value":"VALUE","@metadata":{"extensions":{"tag":TAG}}}]}}""".Replace("VALUE", value).Replace("TAG", tag.ToString()));
        if (mode != "slot") Leaf(mode == "growth" ? "bad" : "old", 1);
        Check(errors.Count == 0 && surface?.Tree != null, "setup");
        var data = surface!.Data;
        var subscriptions = data.SubscriptionCount;
        var root = surface.Tree!;
        reject = true;
        if (mode == "growth")
        {
            var revision = data.Revision;
            var rows = JsonNode.Parse("[{}, {}, {}]");
            Check(!data.Write("/rows", rows) && calls == 2 && revision == data.Revision && data.ListCount("/rows") == 0 &&
                data.SubscriptionCount == subscriptions && root.Children.Count == 0, "failed expansion changed the model or leaked a mount");
            Leaf("new", 2);
            Check(data.Write("/rows", rows) && data.Write("/rows", rows), "retry after definition repair");
        }
        else
        {
            var old = root.Children.ToArray();
            Leaf("new", 2);
            // Two attempted changes and two notifications restoring the previous values.
            Check(calls == 4 && errors.SequenceEqual(["VALIDATION_FAILED"]) && root.Children.SequenceEqual(old) &&
                subscriptions == data.SubscriptionCount, $"calls={calls} errors={string.Join(',', errors)} same={root.Children.SequenceEqual(old)} leases={subscriptions}->{data.SubscriptionCount}");
            if (mode == "slot")
                Check(!surface.Definitions.ContainsKey("leaf") && old.All(o => o.View is Border { Child: null }), "slot rollback");
            else
                Check((string?)surface.Definitions["leaf"]["value"] == "old" && old.All(o => o.View is TextBlock { Text: "old" } &&
                    (int?)o.Metadata?["extensions"]?["tag"] == 1), "patch rollback");
            reject = false;
            Leaf("new", 2);
        }
        Check(surface.Tree == root && root.Children.Count == 3 && root.Children.All(o => o.View is TextBlock { Text: "new" } &&
            (int?)o.Metadata?["extensions"]?["tag"] == 2), "identical retry failed");
        router.ResetAll();
        Check(data.SubscriptionCount == 0, "teardown");
    }
}
