using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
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
        TemplateRecovery(panel);
        PlanRecovery(panel);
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
        var limits = new RendererLimits { MaxExpandedNodes = 100, MaxNodes = 4, MaxDynamicChildListSize = 10 };
        using var router = A2UIRouter.Create(panel.DispatcherQueue, limits: limits);
        VersionedSurface? surface = null;
        router.VersionedCreated += view => surface = view;
        router.EnableVersionOne(new()
        {
            Peer = peer, AllowDisclosure = (_, _) => true, Catalogs = [BasicCatalog.V1, PlanCatalog()],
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

        router.Push(Message("updateDataModel", new JsonObject
        {
            ["surfaceId"] = "s", ["path"] = "/items", ["value"] = Items(1),
        }));
        Check(surface?.Tree?.Children.Count == 2, "shrinking rows did not recover the static footer");
        Check(CountLimitErrors(peer) == 1, "footer recovery reported a new limit episode");
    }

    private static Catalog PlanCatalog()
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
                foreach (var slot in slots) stack.Children.Add(slot.View);
            });
            return stack;
        }, ChildSlots: _ => ["/body", "/heading"]);
        catalog.Builders["Caption"] = new VersionOneComponent((definition, _) =>
            new TextBlock { Text = definition["text"]?.GetValue<string>() ?? "" });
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
