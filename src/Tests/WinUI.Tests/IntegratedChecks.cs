// Production expression and CheckRule scenarios. Run the standalone harness with A2UI_CORPUS set.
using System.Globalization;
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Xaml.Controls;

internal static class IntegratedChecks
{
    internal static bool Run(StackPanel panel, string corpus)
    {
        bool passed = true;
        foreach (var (ordinal, digest, _, test) in IntegrationEvidence.Cases(corpus, "contract"))
        {
            if (test["steps"] == null) continue;
            try
            {
                Replay(panel, test);
                NativeEvidence.Emit(new Receipt.Composed(ordinal, digest, "passed"));
            }
            catch (Exception error)
            {
                Console.WriteLine($"COMPOSITION FAILURE: {test["name"]}: {error.Message}");
                NativeEvidence.Emit(new Receipt.Composed(ordinal, digest, "failed"));
                passed = false;
            }
        }
        foreach (var (ordinal, digest, _, test) in IntegrationEvidence.Cases(corpus, "mounted"))
        {
            if ((string?)test["action"] != "validate") continue;
            try
            {
                Replay(panel, test);
                NativeEvidence.Emit(new Receipt.Whole(ordinal, digest, "passed"));
            }
            catch (InvalidOperationException error)
            {
                Console.WriteLine($"CHECK FAILURE: {test["name"]}: {error.Message}");
                NativeEvidence.Emit(new Receipt.Whole(ordinal, digest, "failed"));
                passed = false;
            }
        }
        return passed;
    }

    private static void Replay(StackPanel panel, JsonObject test)
    {
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new() { Locale = CultureInfo.GetCultureInfo("en-US"), TimeZone = TimeZoneInfo.Utc });
        if (test["catalogs"]?[0] is JsonObject extra)
        {
            var id = (string)extra["catalogId"]!;
            router.Catalog!.AddSchema(A2UI.WinUI.Protocol.CatalogSchema.Read(extra));
            if (extra["components"]?["Text"] != null)
                router.Catalog.Register(id, "Text", A2UI.WinUI.Rendering.Renderers.Text.Factory);
        }
        VersionedSurface? surface = null;
        router.VersionedCreated += s => { surface = s; panel.Children.Add(s.Root); };
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        var errors = new List<string>();
        router.VersionedError += errors.Add;
        MountedComponent? root = null;
        try
        {
            foreach (var step in test["steps"]!.AsArray())
            {
                foreach (var message in step!["payload"]!.AsArray())
                {
                    var copy = message!.DeepClone();
                    ExpandBasicAlias(copy);
                    router.Push(copy.ToJsonString());
                }
                panel.UpdateLayout();
                root ??= surface?.Tree;
                if (errors.Count != 0 || root == null || surface!.Tree != root || root.View.XamlRoot != panel.XamlRoot)
                    throw new InvalidOperationException("Mount or update failed: " + string.Join(',', errors));
                var expected = (step["expect"] ?? test["expect"])!["surfaces"]![surface.Id]!;
                if (expected["components"] is { } components)
                {
                    var actual = Walk(root).Where(n => n.View is TextBlock)
                        .ToDictionary(n => n.DefinitionId + (n.Scope.Index is int i ? $"_{i}" : ""));
                    if (actual.Count != components.AsObject().Count) throw new InvalidOperationException("Text occurrence count");
                    foreach (var (id, spec) in components.AsObject())
                    {
                        if (!actual.TryGetValue(id, out var node) || node.View.XamlRoot != panel.XamlRoot ||
                            ((TextBlock)node.View).Text != (string?)spec!["text"] ||
                            spec["component"] != null && (string?)spec["component"] != (string?)surface.Definitions[node.DefinitionId]["component"])
                            throw new InvalidOperationException("Incorrect text occurrence " + id);
                    }
                    continue;
                }
                var fields = root.Children.Count == 0 ? new[] { root } : root.Children.ToArray();
                if (fields.Length != expected["isValid"]!.AsObject().Count) throw new InvalidOperationException("Field count");
                foreach (var field in fields) VerifyField(field, expected);
            }
        }
        finally
        {
            router.ResetAll();
            if (panel.Children.Count != 0 || surface?.Data.SubscriptionCount > 0)
                throw new InvalidOperationException("Unreleased check owner");
        }
    }

    private static IEnumerable<MountedComponent> Walk(MountedComponent node) =>
        new[] { node }.Concat(node.Children.SelectMany(Walk));

    private static void ExpandBasicAlias(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            if ((string?)obj["catalogId"] == "basic") obj["catalogId"] = NativeCatalog.Basic;
            foreach (var (_, value) in obj) ExpandBasicAlias(value);
        }
        else if (node is JsonArray array) foreach (var item in array) ExpandBasicAlias(item);
    }

    private static void VerifyField(MountedComponent field, JsonNode expected)
    {
        var id = field.DefinitionId;
        var state = field.Checks;
        if (field.View is not TextBox || state.Pending || state.IsValid != (bool)expected["isValid"]![id]!)
            throw new InvalidOperationException("Invalid field state: " + id);
        var messages = new JsonArray(state.Errors.Select(e => JsonValue.Create(e.Message)).ToArray());
        var results = new JsonArray(state.Results.Where(r => !r.Valid).Select(r => r.Details.DeepClone()).ToArray());
        if (!JsonNode.DeepEquals(messages, expected["validationErrors"]![id]) ||
            !JsonNode.DeepEquals(results, expected["validationResults"]![id]))
            throw new InvalidOperationException($"{id}: expected {expected["validationResults"]![id]!.ToJsonString()}, observed {results.ToJsonString()}");
        if (expected["validationResult"]?[id] is JsonObject first)
            foreach (var (key, value) in first)
                if (!JsonNode.DeepEquals(value, results[0]![key])) throw new InvalidOperationException("First result: " + key);
    }
}
