using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

internal sealed class RendererLimitTests
{
    private sealed class Peer : IVersionOnePeer
    {
        internal List<JsonObject> Errors { get; } = [];
        public bool TrySend(JsonObject envelope, JsonObject? metadata)
        {
            if (envelope["error"] is JsonObject error) Errors.Add(error);
            return true;
        }
    }

    internal static void Run(StackPanel panel)
    {
        StaticCase(panel, 3, 2, 1);
        StaticCase(panel, 5, 4, 0);
        TruncationSurvivesRemount(panel);
        TemplateRecovery(panel);
        PlanRecovery(panel);
        PartialBasicSlots(panel);
        StaticRecovery(panel);
        SwapRows(panel);
        NestedSwapRecovery(panel);
        ClipHostLists(panel);
    }

    private static void StaticCase(StackPanel panel, int maxNodes, int expectedChildren, int expectedErrors)
    {
        var peer = new Peer();
        var limits = new RendererLimits { MaxExpandedNodes = 100, MaxNodes = maxNodes };
        using var router = A2UIRouter.Create(panel.DispatcherQueue, limits: limits);
        VersionedSurface? surface = null;
        router.VersionedCreated += view => surface = view;
        router.EnableVersionOne(new() { Peer = peer, AllowDisclosure = (_, _) => true });
        var components = new JsonArray(
            Definition("root", "Column", new JsonObject { ["children"] = new JsonArray("a", "b", "c", "d") }),
            Definition("a", "Text", new JsonObject { ["text"] = "a" }),
            Definition("b", "Text", new JsonObject { ["text"] = "b" }),
            Definition("c", "Text", new JsonObject { ["text"] = "c" }),
            Definition("d", "Text", new JsonObject { ["text"] = "d" }));
        router.Push(Message("createSurface", new JsonObject
        {
            ["surfaceId"] = "s", ["catalogId"] = BasicCatalog.V1.Id, ["components"] = components,
        }));
        Check(surface != null, "surface was not created");
        Check(surface!.Definitions.Count == 5, "definitions were rejected instead of truncated");
        Check(surface.Tree!.Children.Count == expectedChildren, "resolver did not stop at maxNodes");
        Check(peer.Errors.Count(error => (string?)error["code"] == "MAX_NODES_EXCEEDED") == expectedErrors,
            "unexpected resolver limit error count");
    }

    private static void TruncationSurvivesRemount(StackPanel panel)
    {
        using var router = A2UIRouter.Create(panel.DispatcherQueue, limits: new RendererLimits { MaxNodes = 2 });
        VersionedSurface? surface = null;
        router.VersionedCreated += view => surface = view;
        var peer = new Peer();
        router.EnableVersionOne(new() { Peer = peer, AllowDisclosure = (_, _) => true });
        router.Push(Message("createSurface", new JsonObject
        {
            ["surfaceId"] = "s", ["catalogId"] = BasicCatalog.V1.Id,
            ["components"] = JsonNode.Parse("""
                [{"component":"Column","id":"root","children":["a","b"]},
                 {"component":"Text","id":"a","text":"A"},
                 {"component":"Text","id":"b","text":"B"}]
                """)
        }));
        Check(CountLimitErrors(peer) == 1, "initial truncation not reported");

        void Remount(string first, string? second, int reports)
        {
            var previous = surface!.Tree;
            var children = new JsonArray(first);
            if (second != null) children.Add(second);
            router.Push(Message("updateComponents", new JsonObject
            {
                ["surfaceId"] = "s",
                ["components"] = new JsonArray(Definition("root", "Column", new JsonObject { ["children"] = children }))
            }));
            Check(surface.Tree != previous && surface.Tree!.Children.Single().DefinitionId == first,
                "expected a replacement tree with the requested first child");
            Check(CountLimitErrors(peer) == reports, "incorrect truncation episode count after remount");
        }

        Remount("b", "a", 1);
        Remount("a", null, 1);
        Remount("a", "b", 2);
    }

    private static void StaticRecovery(StackPanel panel)
    {
        using var router = A2UIRouter.Create(panel.DispatcherQueue, limits: new RendererLimits { MaxNodes = 4 });
        VersionedSurface? surface = null;
        router.VersionedCreated += view => surface = view;
        var peer = new Peer();
        router.EnableVersionOne(new() { Peer = peer, AllowDisclosure = (_, _) => true });
        router.Push(Message("createSurface", new JsonObject
        {
            ["surfaceId"] = "s", ["catalogId"] = BasicCatalog.V1.Id,
            ["dataModel"] = new JsonObject { ["rows"] = Items(2) },
            ["components"] = JsonNode.Parse("""
                [{"component":"Column","id":"root","children":["list","footer"]},
                 {"component":"List","id":"list","children":{"componentId":"text","path":"/rows"}},
                 {"component":"Text","id":"text","text":"row"},
                 {"component":"Text","id":"footer","text":"old"}]
                """),
        }));
        var root = surface!.Tree!;
        var list = root.Children.Single();
        Check(CountLimitErrors(peer) == 1 && list.Children.Count == 2, "expected omitted static footer");
        router.Push(Message("updateComponents", new JsonObject
        {
            ["surfaceId"] = "s",
            ["components"] = new JsonArray(Definition("footer", "Text", new JsonObject { ["text"] = "new" })),
        }));
        Check(surface.Data.Write("/rows", Items(0)) && root.Children.Count == 2 && root.Children[0] == list &&
            root.Children[1].View is TextBlock { Text: "new" } footer && ((Grid)root.View).Children[1] == footer,
            "static sibling did not recover with latest definition");
    }

    private static void PartialBasicSlots(StackPanel panel)
    {
        foreach (var (limit, body) in new[]
        {
            (1, """{"component":"Card","id":"root","child":"text"}"""),
            (1, """{"component":"Modal","id":"root","trigger":"text","content":"text"}"""),
            (2, """{"component":"Modal","id":"root","trigger":"text","content":"text"}"""),
            (2, """{"component":"Tabs","id":"root","tabs":[{"title":"First","child":"text"},{"title":"Second","child":"text"}]}"""),
        })
        {
            using var router = A2UIRouter.Create(panel.DispatcherQueue, limits: new RendererLimits { MaxNodes = limit });
            VersionedSurface? surface = null;
            router.VersionedCreated += view => surface = view;
            var peer = new Peer();
            router.EnableVersionOne(new() { Peer = peer, AllowDisclosure = (_, _) => true });
            router.Push(Message("createSurface", new JsonObject
            {
                ["surfaceId"] = "s", ["catalogId"] = BasicCatalog.V1.Id,
                ["components"] = new JsonArray(JsonNode.Parse(body), Definition("text", "Text", new JsonObject { ["text"] = "row" })),
            }));
            Check(surface?.Tree?.Children.Count == limit - 1 && CountLimitErrors(peer) == 1,
                $"invalid partial render {body}");
            Check(surface!.Tree!.View is TabView tabs
                ? tabs.TabItems.Count == 1 && tabs.TabItems[0] is TabViewItem { Header: "First" }
                : surface.Tree.View is Border { Child: null }, $"unsafe partial control {body}");
        }
    }

    private static void SwapRows(StackPanel panel)
    {
        var limits = new RendererLimits { MaxNodes = 5, MaxDynamicChildListSize = 2 };
        using var router = A2UIRouter.Create(panel.DispatcherQueue, limits: limits);
        VersionedSurface? surface = null;
        router.VersionedCreated += view => surface = view;
        var peer = new Peer();
        router.EnableVersionOne(new() { Peer = peer, AllowDisclosure = (_, _) => true });
        router.Push(Message("createSurface", new JsonObject
        {
            ["surfaceId"] = "s", ["catalogId"] = BasicCatalog.V1.Id,
            ["dataModel"] = new JsonObject { ["b"] = Items(3) },
            ["components"] = JsonNode.Parse("""
                [{"component":"Column","id":"root","children":["a","b","text"]},
                 {"component":"List","id":"a","children":{"componentId":"text","path":"/a"}},
                 {"component":"List","id":"b","children":{"componentId":"text","path":"/b"}},
                 {"component":"Text","id":"text","text":"row"}]
                """),
        }));
        var lists = surface!.Tree!.Children;
        Check(lists.Count == 2 && lists[1].Children.Count == 2, "clip static and template lists independently");
        foreach (var key in new[] { "a", "b" })
        {
            Check(surface.Data.Write("/", new JsonObject { [key] = Items(3) }) &&
                lists[0].Children.Count == (key == "a" ? 2 : 0) && lists[1].Children.Count == (key == "b" ? 2 : 0),
                "sibling shrink did not free capacity in the same update");
        }
        Check(CountLimitErrors(peer) == 0, "list clipping or watcher order caused false truncation");
    }

    private static void NestedSwapRecovery(StackPanel panel)
    {
        foreach (bool reverse in new[] { false, true })
        {
            using var router = A2UIRouter.Create(panel.DispatcherQueue,
                limits: new RendererLimits { MaxExpandedNodes = 100, MaxNodes = 8, MaxDynamicChildListSize = 10 });
            VersionedSurface? surface = null;
            router.VersionedCreated += view =>
            {
                surface = view;
                panel.Children.Add(view.Root);
            };
            var peer = new Peer();
            router.EnableVersionOne(new() { Peer = peer, AllowDisclosure = (_, _) => true });
            var branchChildren = reverse ? new JsonArray("right", "left") : new JsonArray("left", "right");
            router.Push(Message("createSurface", new JsonObject
            {
                ["surfaceId"] = "s", ["catalogId"] = BasicCatalog.V1.Id,
                ["dataModel"] = Model(reverse, 2, 2, "old"),
                ["components"] = new JsonArray(
                    Definition("root", "Column", new JsonObject { ["children"] = new JsonArray("branch", "footer") }),
                    Definition("branch", "Column", new JsonObject { ["children"] = branchChildren }),
                    Definition("left", "List", new JsonObject
                        { ["children"] = new JsonObject { ["componentId"] = "text", ["path"] = "/left" } }),
                    Definition("right", "List", new JsonObject
                        { ["children"] = new JsonObject { ["componentId"] = "text", ["path"] = "/right" } }),
                    Definition("text", "TextField", new JsonObject
                        { ["label"] = "row", ["value"] = new JsonObject { ["@path"] = "v" } }),
                    Definition("footer", "TextField", new JsonObject
                        { ["label"] = "footer", ["value"] = new JsonObject { ["@path"] = "/footer" } })),
            }));
            var root = surface!.Tree!;
            var branch = root.Children.Single(child => child.DefinitionId == "branch");
            var left = branch.Children.Single(child => child.DefinitionId == "left");
            var right = branch.Children.Single(child => child.DefinitionId == "right");
            Check(root.Children.Count == 1 && left.Children.Count == 2 && right.Children.Count == 2 &&
                Occurrences(root) == 8 && CountLimitErrors(peer) == 1, "nested initial truncation");
            var subscriptions = surface.Data.SubscriptionCount;

            // The footer is absent when this definition arrives. Recovery must use
            // the replacement rather than the definition captured by the first mount.
            router.Push(Message("updateComponents", new JsonObject
            {
                ["surfaceId"] = "s",
                ["components"] = new JsonArray(Definition("footer", "TextField", new JsonObject
                    { ["label"] = "recovered", ["value"] = new JsonObject { ["@path"] = "/footer" } })),
            }));

            // Release two left rows while adding one right row in the same write.
            // The footer must be admitted without a second model write.
            Check(surface.Data.Write("/", Model(reverse, 0, 3, "new")), "first nested swap rejected");
            var footer = root.Children.Single(child => child.DefinitionId == "footer");
            var footerBox = (TextBox)footer.View;
            Check(left.Children.Count == 0 && right.Children.Count == 3 && root.Children.Count == 2 &&
                Occurrences(root) == 8 && footerBox.Text == "new" && Equals(footerBox.Header, "recovered") &&
                surface.Data.SubscriptionCount == subscriptions, "first nested swap did not recover atomically");

            panel.UpdateLayout();
            Check(footerBox.Focus(FocusState.Keyboard), "could not focus recovered footer");
            Check(surface.Data.Write("/", Model(reverse, 3, 0, "final")), "reverse nested swap rejected");
            Check(ReferenceEquals(footer, root.Children.Single(child => child.DefinitionId == "footer")) &&
                ReferenceEquals(footerBox, footer.View) && left.Children.Count == 3 && right.Children.Count == 0 &&
                Occurrences(root) == 8 && footerBox.Text == "final" &&
                footerBox.FocusState != FocusState.Unfocused && surface.Data.SubscriptionCount == subscriptions,
                "reverse nested swap lost a retained footer or its focus");

            // Removing branch retires both list parents and all of their watches.
            router.Push(Message("updateComponents", new JsonObject
            {
                ["surfaceId"] = "s",
                ["components"] = new JsonArray(
                    Definition("root", "Column", new JsonObject { ["children"] = new JsonArray() })),
            }));
            Check(branch.Disposed && left.Disposed && right.Disposed && surface.Tree!.Children.Count == 0 &&
                surface.Data.SubscriptionCount == 0, "parent retirement left live descendants");
            Check(surface.Data.Write("/", Model(reverse, 2, 2, "stale")) &&
                surface.Tree!.Children.Count == 0 && surface.Data.SubscriptionCount == 0,
                "retired parent recovered from a stale watcher");
            router.ResetAll();
            panel.Children.Clear();
        }
    }

    private static JsonObject Model(bool reverse, int left, int right, string footer) => reverse
        ? new JsonObject { ["right"] = Items(right), ["left"] = Items(left), ["footer"] = footer }
        : new JsonObject { ["left"] = Items(left), ["right"] = Items(right), ["footer"] = footer };

    private static int Occurrences(MountedComponent mount) => 1 + mount.Children.Sum(Occurrences);

    private static void TemplateRecovery(StackPanel panel)
    {
        var peer = new Peer();
        var limits = new RendererLimits { MaxExpandedNodes = 100, MaxNodes = 3, MaxDynamicChildListSize = 10 };
        using var router = A2UIRouter.Create(panel.DispatcherQueue, limits: limits);
        VersionedSurface? surface = null;
        router.VersionedCreated += view => surface = view;
        router.EnableVersionOne(new() { Peer = peer, AllowDisclosure = (_, _) => true });
        var root = Definition("root", "Column", new JsonObject
        {
            ["children"] = new JsonObject { ["componentId"] = "item", ["path"] = "/items" },
        });
        router.Push(Message("createSurface", new JsonObject
        {
            ["surfaceId"] = "s", ["catalogId"] = BasicCatalog.V1.Id,
            ["dataModel"] = new JsonObject { ["items"] = Items(10) },
            ["components"] = new JsonArray(root, Definition("item", "Text", new JsonObject { ["text"] = "row" })),
        }));
        Check(surface?.Tree?.Children.Count == 2, "template did not stop at maxNodes");
        Check(CountLimitErrors(peer) == 1, "initial truncation was not reported once");

        router.Push(Message("updateDataModel", new JsonObject
        {
            ["surfaceId"] = "s", ["path"] = "/items", ["value"] = Items(1),
        }));
        Check(surface?.Tree?.Children.Count == 1, "template did not shrink");
        Check(CountLimitErrors(peer) == 1, "shrink reported a new truncation episode");

        router.Push(Message("updateDataModel", new JsonObject
        {
            ["surfaceId"] = "s", ["path"] = "/items", ["value"] = Items(4),
        }));
        Check(surface?.Tree?.Children.Count == 2, "template did not recover to the exact cap");
        Check(CountLimitErrors(peer) == 2, "re-overflow was not reported once");
    }

    private static void PlanRecovery(StackPanel panel)
    {
        var peer = new Peer();
        var reject = true;
        var limits = new RendererLimits { MaxExpandedNodes = 100, MaxNodes = 4, MaxDynamicChildListSize = 10 };
        using var router = A2UIRouter.Create(panel.DispatcherQueue, limits: limits);
        VersionedSurface? surface = null;
        router.VersionedCreated += view => surface = view;
        router.EnableVersionOne(new()
        {
            Peer = peer, AllowDisclosure = (_, _) => true, Catalogs = [BasicCatalog.V1, PlanCatalog(() => reject)],
        });
        var root = Definition("root", "Frame", new JsonObject
        {
            ["body"] = new JsonObject { ["componentId"] = "item", ["path"] = "/items" },
            ["heading"] = "footer",
        });
        router.Push(Message("createSurface", new JsonObject
        {
            ["surfaceId"] = "s", ["catalogId"] = "plan",
            ["dataModel"] = new JsonObject { ["items"] = Items(4) },
            ["components"] = new JsonArray(root, Definition("item", "Caption", new JsonObject { ["text"] = "row" }),
                Definition("footer", "Caption", new JsonObject { ["text"] = "footer" })),
        }));
        Check(surface?.Tree?.Children.Count == 3,
            $"plan did not stop at maxNodes: children={surface?.Tree?.Children.Count}, errors={CountLimitErrors(peer)}");
        Check(CountLimitErrors(peer) == 1, "plan truncation was not reported once");
        var mounted = surface!.Tree!.Children.ToArray();
        router.Push(Message("updateDataModel", new JsonObject
        {
            ["surfaceId"] = "s", ["path"] = "/items", ["value"] = Items(1),
        }));
        Check(surface.Data.ListCount("/items") == 4 && surface.Tree.Children.SequenceEqual(mounted) &&
            peer.Errors.Any(error => (string?)error["code"] == "VALIDATION_FAILED"),
            "failed footer recovery did not roll back");
        reject = false;

        router.Push(Message("updateDataModel", new JsonObject
        {
            ["surfaceId"] = "s", ["path"] = "/items", ["value"] = Items(1),
        }));
        Check(surface?.Tree?.Children.Count == 2, "shrinking rows did not recover the static footer");
        Check(CountLimitErrors(peer) == 1, "footer recovery reported a new limit episode");
        var footer = surface!.Tree!.Children[1];
        Check(surface.Data.Write("/items", Items(4)) && surface.Tree.Children[^1] == footer &&
            (string?)footer.View.Tag == "/heading", "template growth shifted retained footer to the wrong slot");
    }

    private static void ClipHostLists(StackPanel panel)
    {
        using var router = A2UIRouter.Create(panel.DispatcherQueue, limits: new RendererLimits { MaxDynamicChildListSize = 2 });
        VersionedSurface? surface = null;
        router.VersionedCreated += view => surface = view;
        router.EnableVersionOne(new() { Catalogs = [BasicCatalog.V1, PlanCatalog(() => false)] });
        router.Push(Message("createSurface", new JsonObject
        {
            ["surfaceId"] = "s", ["catalogId"] = "plan",
            ["components"] = JsonNode.Parse("""
                [{"id":"root","component":"Frame","body":["item","item","item"],
                  "extra":["item","item","item"],"heading":"item"},
                 {"id":"item","component":"Caption","text":"row"}]
                """),
        }));
        var children = surface!.Tree!.Children;
        Check(children.Select(child => (string?)child.View.Tag)
            .SequenceEqual(["/body", "/body", "/extra", "/extra", "/heading"]),
            "clipped host lists must preserve later list and singular slot pointers");
    }

    private static Catalog PlanCatalog(Func<bool> rejectFooter)
    {
        var catalog = Catalog.FromJson(JsonNode.Parse("""
            {
              "catalogId": "plan",
              "protocolVersion": "1.0",
              "components": {
                "Frame": {
                  "type": "object",
                  "properties": {
                    "component": { "const": "Frame" },
                    "body": { "$ref": "common_types.json#/$defs/ChildList" },
                    "extra": { "$ref": "common_types.json#/$defs/ChildList" },
                    "heading": { "$ref": "common_types.json#/$defs/Child" }
                  },
                  "required": ["component", "body", "heading"]
                },
                "Caption": {
                  "type": "object",
                  "properties": {
                    "component": { "const": "Caption" },
                    "text": { "$ref": "common_types.json#/$defs/DynamicString" }
                  },
                  "required": ["component", "text"]
                }
              }
            }
            """)!.AsObject());
        catalog.Builders["Frame"] = new VersionOneComponent((_, context) =>
        {
            var stack = new StackPanel();
            context.ObserveChildren(slots =>
            {
                stack.Children.Clear();
                foreach (var slot in slots)
                {
                    slot.View.Tag = slot.Slot;
                    stack.Children.Add(slot.View);
                }
            });
            return stack;
        }, ChildSlots: def => def.ContainsKey("extra") ? ["/body", "/extra", "/heading"] : ["/body", "/heading"]);
        catalog.Builders["Caption"] = new VersionOneComponent((definition, _) =>
            (string?)definition["id"] == "footer" && rejectFooter()
                ? throw new FormatException("reject recovery")
                : new TextBlock { Text = definition["text"]?.GetValue<string>() ?? "" });
        return catalog;
    }

    private static int CountLimitErrors(Peer peer) =>
        peer.Errors.Count(error => (string?)error["code"] == "MAX_NODES_EXCEEDED");

    private static JsonObject Definition(string id, string component, JsonObject properties)
    {
        properties["id"] = id;
        properties["component"] = component;
        return properties;
    }

    private static JsonArray Items(int count)
    {
        var result = new JsonArray();
        for (var i = 0; i < count; i++) result.Add(new JsonObject { ["v"] = $"row{i}" });
        return result;
    }

    private static string Message(string operation, JsonObject body) => new JsonObject
    {
        ["version"] = "1.0", [operation] = body,
    }.ToJsonString();

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
