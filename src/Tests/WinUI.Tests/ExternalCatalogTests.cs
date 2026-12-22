// Public-only sample library. The same catalog must respect each router's activation policy.
using A2UI.WinUI.Hosting;
using Microsoft.UI.Xaml.Controls;
using RendererSample.Controls;

internal static class ExternalCatalogTests
{
    private static void CheckFallbacks(StackPanel panel)
    {
        var document = BasicCatalog.V1.Derive("unbound", [Catalog.Keep("Text")], []).ToJson();
        var item = Catalog.FromJson(document).Components["Text"];
        var catalog = Catalog.Compose("mixed", [BasicComponents.Column, item]);
        var shared = new TextBlock { Text = "Unavailable" };
        var failures = new List<string>();
        int calls = 0;
        var partial = new List<string> { catalog.Id };
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new()
        {
            Catalogs = [], PartialCatalogIds = partial, Fallbacks = new()
            {
                Error = _ => ++calls == 3 ? throw new Exception("private") : shared
            }
        });
        partial.Clear();
        router.AddCatalog(catalog);
        router.Session!.EvaluationFailed += (code, _) => failures.Add(code);
        router.VersionOneCreated += surface => panel.Children.Add(surface.Root);
        router.Push("""{"version":"1.0","createSurface":{"surfaceId":"s","catalogId":"mixed","components":[{"id":"root","component":"Column","children":["x","x","y"]},{"id":"x","component":"Text","text":"a"},{"id":"y","component":"Text","text":"b"}]}}""");
        if (calls != 3 || failures.Count(c => c == "MissingImplementation") != 3 ||
            failures.Count(c => c == "FALLBACK_FAILED") != 2 || shared.Parent is not Grid { Children.Count: 1 })
            throw new InvalidOperationException("Fallback occurrence diagnostics or view isolation: " + string.Join(",", failures));
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"s","components":[{"id":"y","component":"Text","text":"changed"}]}}""");
        if (failures.Count(c => c == "MissingImplementation") != 3) throw new InvalidOperationException("Repeated diagnostic");
        panel.Children.Clear();
        router.ResetAll();
    }

    internal static async Task RunAsync(StackPanel panel)
    {
        CheckFallbacks(panel);
        const string create = """
            {"version":"1.0","createSurface":{"surfaceId":"demo","catalogId":"rows",
             "dataModel":{"rows":[{"name":"Ada"},{"name":"Lin"}]},
             "components":[{"id":"root","component":"Rows","body":{"componentId":"row","path":"/rows"}},
              {"id":"row","component":"RowButton","value":{"@path":"name"},
               "label":{"@call":"rowLabel","args":{"name":{"@path":"name"},"index":{"@call":"@index"}}},
               "action":{"functionCall":{"@call":"confirm"}}}]}}
            """;
        var mounted = new List<RowButton>();
        var catalog = RowButton.CreateCatalog(mounted.Add);
        using var denied = Create(false);
        using var allowed = Create(true);
        var original = allowed.Catalogs;
        var schemaOnly = new Catalog("inspection", functions: [new("inspect", new() { ["returnType"] = "string" })]);
        allowed.AddCatalog(schemaOnly);
        try { allowed.AddCatalog(schemaOnly); throw new InvalidOperationException("Duplicate registration succeeded"); }
        catch (ArgumentException) { }
        if (original.Count != 1 || !allowed.Catalogs.SequenceEqual([catalog, schemaOnly]) ||
            allowed.GetRendererCapabilities()["1.0"]!["supportedCatalogIds"]!.AsArray().Any(n => (string?)n == "inspection"))
            throw new InvalidOperationException("Inventory snapshot changed or unavailable function advertised");
        try
        {
            if (mounted.Count != 4 || mounted[0].Content as string != "0: Ada" ||
                mounted[1].Content as string != "1: Lin") throw new InvalidOperationException("External row labels");
            if (await mounted[1].ConfirmAsync() || !await mounted[3].ConfirmAsync())
                throw new InvalidOperationException("Activation crossed routers");
            if (!mounted[1].Rename("Bea") || mounted[1].Content as string != "1: Bea" ||
                mounted[0].Content as string != "0: Ada" || mounted[3].Content as string != "1: Lin")
                throw new InvalidOperationException("External row write");
            denied.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"demo","path":"/rows","value":[{"name":"Ada"}]}}""");
            if (mounted[1].Rename("stale") || !mounted[1].Retired || mounted[3].Retired)
                throw new InvalidOperationException("Retired occurrence retained authority");
            var links = BasicCatalog.V1.Derive("links", [], [Catalog.Keep("openUrl"), Catalog.Keep("formatString")]);
            bool active = false;
            Uri? opened = null;
            using var derived = A2UIRouter.Create(panel.DispatcherQueue);
            derived.EnableVersionOne(new()
            {
                Catalogs = [catalog, links], HasUserActivation = view => active && view == mounted[^1],
                OpenUrl = uri => { opened = uri; return true; }
            });
            derived.VersionOneCreated += surface => panel.Children.Add(surface.Root);
            var definition = System.Text.Json.Nodes.JsonNode.Parse(create)!;
            var row = definition["createSurface"]!["components"]![1]!;
            row["label"] = System.Text.Json.Nodes.JsonNode.Parse("""
                {"catalogId":"links","@call":"formatString","args":{"value":"${@index()}: ${name}"}}
                """);
            row["action"] = System.Text.Json.Nodes.JsonNode.Parse("""
                {"functionCall":{"catalogId":"links","@call":"openUrl","args":{"url":"https://example.org/"}}}
                """);
            derived.Push(definition.ToJsonString());
            if (mounted.Count != 6 || mounted[^1].Content as string != "1: Lin" ||
                await mounted[^1].ConfirmAsync() || opened != null)
                throw new InvalidOperationException("Derived template or activation");
            active = true;
            if (!await mounted[^1].ConfirmAsync() || opened?.AbsoluteUri != "https://example.org/")
                throw new InvalidOperationException("Derived navigation approval");
            Console.WriteLine("External catalog: scoped labels, activation, isolation and retirement passed");
        }
        finally { panel.Children.Clear(); }

        A2UIRouter Create(bool authorize)
        {
            var router = A2UIRouter.Create(panel.DispatcherQueue);
            router.EnableVersionOne(new() { Catalogs = [catalog], HasUserActivation = view => authorize && view is RowButton });
            router.VersionOneCreated += surface => panel.Children.Add(surface.Root);
            router.Push(System.Text.Json.Nodes.JsonNode.Parse(create)!.ToJsonString());
            return router;
        }
    }
}
