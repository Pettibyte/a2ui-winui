// Test-only public driver, also compiled against the rehearsed package.
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using Microsoft.UI.Xaml.Controls;

internal sealed class PartialCatalogTests : IVersionOnePeer
{
    private int _sent;
    public bool TrySend(JsonObject envelope, JsonObject? metadata) { if (!envelope.ContainsKey("error")) _sent++; return true; }

    internal static void Run(StackPanel panel)
    {
        static JsonNode Load(string file) => JsonNode.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "CopilotKit", file)))!;
        var catalog = Catalog.FromJson(Load("standard-catalog.json").AsObject())
            .WithComponent("Column", node =>
            {
                var column = new StackPanel();
                node.ObserveChildren(children =>
                {
                    column.Children.Clear();
                    foreach (var item in children.List("children")) column.Children.Add(item.View);
                });
                return column;
            }).WithComponent("Text", node =>
            {
                var text = new TextBlock();
                node.Props.Observe("text", value => text.Text = value?.ToString() ?? "");
                return text;
            });
        foreach (var mode in Enum.GetValues<AgentRoutingMode>())
        foreach (var visible in new[] { false, true })
        {
            var peer = new PartialCatalogTests();
            using var router = A2UIRouter.Create(panel.DispatcherQueue);
            try { router.EnableVersionOne(new() { Catalogs = [catalog] }); throw new Exception("Incomplete catalog accepted"); }
            catch (ArgumentException) { }
            var errors = new List<ErrorInfo>();
            router.EnableVersionOne(new()
            {
                Catalogs = [catalog], PartialCatalogIds = [catalog.Id], AllowUnknownComponents = true,
                Peer = peer, AgentRouting = mode, AllowDisclosure = (_, _) => true,
                Fallbacks = visible ? new()
                {
                    Error = info => { errors.Add(info); return new TextBlock { Text = info.Reason.ToString() }; },
                    Pending = _ => new TextBlock { Text = "pending" }
                } : null
            });
            var caps = router.GetRendererCapabilities(true)["1.0"]!;
            if (router.Catalogs.Single().Components.Count != 69 || caps["supportedCatalogIds"]!.AsArray().Count != 0 ||
                caps["inlineCatalogs"]!.AsArray().Count != 0) throw new Exception("Partial capability");
            Border? root = null;
            router.VersionOneCreated += s => panel.Children.Add(root = (Border)s.Root);
            foreach (var message in Load("mixed.json").AsArray()) router.Push(message!.ToJsonString());
            void Expect(params string[] expected)
            {
                var views = ((StackPanel)root!.Child).Children.OfType<TextBlock>().Select(t => t.Text);
                if (!views.SequenceEqual(expected)) throw new Exception("Unexpected partial layout: " + string.Join(",", views));
            }
            void Update(string json) => router.Push(new JsonObject
            {
                ["version"] = "1.0", ["updateComponents"] = new JsonObject
                { ["surfaceId"] = "mixed", ["components"] = JsonNode.Parse(json) }
            }.ToJsonString());
            Expect(visible ? ["Before", "MissingImplementation", "After"] : ["Before", "After"]);
            if (visible && errors.Single().ParentType != "Column") throw new Exception("Wrong parent");
            Update("""[{"id":"root","component":"Column","children":["before","late","after"]}]""");
            Expect(visible ? ["Before", "pending", "After"] : ["Before", "After"]);
            Update("""[{"id":"late","component":"Map"}]""");
            Expect(visible ? ["Before", "MissingImplementation", "After"] : ["Before", "After"]);
            var retained = root!.Child;
            var prior = errors.Count;
            Update("""[{"id":"late","component":"Map","height":false}]""");
            if (retained != root.Child || prior != errors.Count) throw new Exception("Malformed replacement presented");
            Update("""[{"id":"late","component":"Absent"}]""");
            Expect(visible ? ["Before", "UnknownType", "After"] : ["Before", "After"]);
            Update("""[{"id":"late","component":"Text","text":"Ready"}]""");
            Expect("Before", "Ready", "After");
            Update("""[{"id":"before","component":"Text","text":"Updated"}]""");
            Expect("Updated", "Ready", "After");
            Update("""[{"id":"root","component":"Map","height":{"@call":"calc","args":{"expression":"1"}}}]""");
            if (visible ? root!.Child is not TextBlock { Text: "MissingImplementation" } : root!.Child != null)
                throw new Exception("Unavailable root");
            if (peer._sent != 0) throw new Exception("Unavailable content sent data");
            router.ResetAll();
            panel.Children.Clear();
        }
        Console.WriteLine("Partial catalog: registration, inventory, mixed, pending, unknown, replacement, root passed");
    }
}
