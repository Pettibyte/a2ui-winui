// Native 1.0 reference checks. Program runs these after the 0.8 form.
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;

internal static class TextTests
{
    private const string Greeting = """{"version":"1.0","createSurface":{"surfaceId":"greeting","catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","dataModel":{"name":"Ada"},"components":[{"id":"root","component":"Text","text":{"@path":"/name"}}]}}""";
    private const string Delete = """{"version":"1.0","deleteSurface":{"surfaceId":"greeting"}}""";
    private const string LegacyDelete = """{"deleteSurface":{"surfaceId":"greeting"}}""";
    private const string LegacyData = """{"dataModelUpdate":{"surfaceId":"greeting","contents":[{"key":"name","valueString":"legacy"}]}}""";

    internal static async Task RunAsync(StackPanel panel)
    {
        if (Environment.GetEnvironmentVariable("A2UI_CORPUS") is { Length: > 0 } corpus)
            ReplayExamples(panel, corpus);
        await ReferenceAsync(panel);
        await MediaPolicyAsync(panel);
    }

    [CardTest("Text")]
    internal static async Task ReferenceAsync(StackPanel panel)
    {
        using var router = CardHarness.Create(panel, "Text", A2UI.WinUI.Rendering.Renderers.Text.Factory,
            new Dictionary<string, ComponentFactory>
            {
                ["Card"] = new(d => d["child"] is JsonValue, d => [d["child"]!.GetValue<string>()],
                    (_, mount) => new Border { Child = mount.Children.Single().View }),
            });
        var catalog = router.Catalog!;
        var errors = new List<string>();
        VersionedSurface? current = null;
        router.VersionedError += errors.Add;
        router.VersionedCreated += surface => { current = surface; panel.Children.Add(surface.Root); };
        router.SurfaceDeleted += (_, id) =>
        {
            if (current?.Id == id) { panel.Children.Remove(current.Root); current = null; }
        };
        router.Push(LegacyData + "\n" + Greeting + "\n" + Delete);
        Check(current == null && router.DataModel.Read("greeting", "/name")!.GetValue<string>() == "legacy", "legacy reservation");
        router.Push(LegacyDelete + "\n" + Greeting);
        var original = current ?? throw new InvalidOperationException("No greeting surface");
        var root = (Border)original.Root;
        var text = (TextBlock)root.Child;
        await CheckRenderedAsync(text, "Ada");
        router.Push(Greeting + "\n" + LegacyDelete + "\n" + LegacyData);
        Check(errors.SequenceEqual(Enumerable.Repeat("INTEGRITY_ERROR", 5)) && text.Text == "Ada", "cross-version protection");
        errors.Clear();
        router.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"greeting","path":"/name","value":"Lin"}}""");
        Check(ReferenceEquals(root.Child, text), "native instance reused");
        await CheckRenderedAsync(text, "Lin");
        router.Push(Delete);
        Check(current == null && panel.Children.Count == 0 && root.Child == null && original.Data.SubscriptionCount == 0, "delete");
        router.Push(Greeting);
        Check(!original.Data.Write("/name", "stale") && ((TextBlock)((Border)current!.Root).Child).Text == "Ada", "generation fence");
        router.ResetAll();

        var smoke = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "smoke.json")))!;
        var fixture = smoke["core/adapter_conformance.yaml"]!.AsArray().Single()!;
        Check(fixture["name"]!.GetValue<string>() == "single_message_v10_surface_render", "adapter fixture identity");
        var step = fixture["steps"]!.AsArray().Single()!;
        router.Push(step["messages"]!.AsArray().Single()!.ToJsonString());
        var card = (Border)((Border)current!.Root).Child;
        await CheckRenderedAsync((TextBlock)card.Child, step["expectViewTree"]!["children"]![0]!["text"]!.GetValue<string>());
        Check(JsonNode.DeepEquals(current.Data.Read("/"), step["expectDataModel"]), "adapter data");
        Check(catalog.Resolve(current.Definitions.Values.Single(d => (string?)d["component"] == "Text"), NativeCatalog.Basic)
            == A2UI.WinUI.Rendering.Renderers.Text.Factory, "production Text required");
        Console.WriteLine("SHARED: inline-text real=Text substitutes=Card");
        router.ResetAll();

        router.Push(Greeting);
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"greeting","components":[{"id":"root","component":"Text","variant":"caption","text":{"@path":"/name"},"@accessibility":{"label":"Greeting"}}]}}""");
        var caption = (TextBlock)((Border)current!.Root).Child;
        Check(AutomationProperties.GetName(caption) == "Greeting" && caption.FontSize < text.FontSize, "caption and explicit name");
        foreach (var item in smoke["adapter/markdown_subset.yaml"]!.AsArray())
        {
            var name = item!["name"]!.GetValue<string>();
            Check(current.Data.Write("/name", item["markdown"]), name);
            var runs = caption.Inlines.Cast<Run>().ToArray(); // No active HTML, images or hyperlinks.
            var visible = caption.Text.Replace("• ", "").Replace('\n', ' ');
            Check(visible == item["expectVisibleText"]!.GetValue<string>(), name + ": " + visible);
            foreach (var feature in item["expectPresent"]!.AsArray())
                Check(feature!.GetValue<string>() switch
                {
                    "emphasis" => runs.Any(run => run.FontStyle == Windows.UI.Text.FontStyle.Italic),
                    "heading" or "strong" => runs.Any(run => run.FontWeight.Weight >= 700),
                    "list_item" => caption.Text.Contains("• "),
                    "code" => runs.Any(run => run.FontFamily.Source == "Consolas"),
                    _ => false,
                }, name);
            Console.WriteLine("PASS: adapter/markdown_subset.yaml " + name);
        }
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"greeting","components":[{"component":"Text","id":"root","text":{"@call":"formatString","args":{"value":{"@path":"/pattern"}}}}]}}""");
        Check(errors.SequenceEqual(["VALIDATION_FAILED"]) && current.Data.SubscriptionCount == 1, "failed staging cleanup");
        errors.Clear();
        current.Data.Write("/pattern", "Hello ${/first}");
        current.Data.Write("/first", "Ada");
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"greeting","components":[{"component":"Text","id":"root","text":{"@call":"formatString","args":{"value":{"@path":"/pattern"}}}}]}}""");
        var formatted = (TextBlock)((Border)current.Root).Child;
        await CheckRenderedAsync(formatted, "Hello Ada");
        current.Data.Write("/pattern", "${/second}!");
        current.Data.Write("/first", "stale");
        current.Data.Write("/second", "Lin");
        await CheckRenderedAsync(formatted, "Lin!");
        Check(current.Data.SubscriptionCount == 2, "obsolete dependency detached");
        router.ResetAll();
        Check(errors.Count == 0 && panel.Children.Count == 0, "unexpected errors or remaining views");
    }

    [CardTest("MediaPolicy")]
    internal static async Task MediaPolicyAsync(StackPanel panel)
    {
        const string url = "https://media.example/clip";
        using var allowed = new MediaResolver();
        allowed.AllowHost("media.example");
        allowed.AllowHost("127.0.0.1");
        foreach (var policy in new MediaResolver?[] { null, allowed })
        {
            using var router = CardHarness.Create(panel, "Text", A2UI.WinUI.Rendering.Renderers.Text.Factory,
                new Dictionary<string, ComponentFactory>(), new() { OpenUrl = _ => true }, policy);
            VersionedSurface? surface = null;
            router.VersionedCreated += s => surface = s;
            router.Push(Greeting);
            var mount = surface!.Tree!;
            Check(mount.ResolvePlayback(url) == (policy == null ? null : new Uri(url)), "media host policy");
            Check(mount.ResolvePlayback("https://127.0.0.1/clip") == null &&
                mount.ResolvePlayback("http://media.example/clip") == null &&
                mount.ResolvePlayback("https://user@media.example/clip") == null, "unsafe playback");
            Check(await mount.LoadImageAsync("https://blocked.example/image", CancellationToken.None) == null, "blocked image");
            const string pixel = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
            Check(await mount.LoadImageAsync(pixel, CancellationToken.None) is BitmapImage { PixelWidth: 1 }, "local image");
            Check(mount.ResolvePlayback(pixel) == null, "image data cannot authorize playback");
            router.Push(Delete);
            Check(mount.ResolvePlayback(url) == null, "detached media");
        }
        Console.WriteLine("SHARED: media-policy");
    }

    private static void ReplayExamples(StackPanel panel, string corpus)
    {
        var files = Directory.GetFiles(Path.Combine(corpus, "catalogs/basic/v1/examples"), "*.json", SearchOption.AllDirectories);
        Check(files.Length == 43, "Basic example discovery");
        foreach (var file in files.Order(StringComparer.Ordinal))
        {
            using var router = A2UIRouter.Create(panel.DispatcherQueue);
            // The pinned gallery requests model sync. Consent only for this
            // synthetic, in-process recording peer, never the production host.
            router.EnableVersionOne(new()
            {
                Peer = new SessionTests(), AllowDisclosure = (_, _) => true, AllowModelSync = _ => true,
            });
            var errors = new List<string>();
            router.VersionedError += errors.Add;
            VersionedSurface? current = null;
            router.VersionedCreated += view => { current = view; panel.Children.Add(view.Root); };
            router.SurfaceDeleted += (_, _) => panel.Children.Clear();
            var messages = JsonNode.Parse(File.ReadAllText(file))!["messages"]!.AsArray();
            foreach (var line in messages)
            {
                var operation = line!.AsObject().Single(pair => pair.Key != "version");
                var body = operation.Value!;
                int before = errors.Count;
                router.Push(line.ToJsonString());
                Check(current != null && current.Id == body["surfaceId"]!.GetValue<string>(), file);
                if (operation.Key == "updateDataModel")
                {
                    var path = body["path"]?.GetValue<string>() ?? "/";
                    Check(errors.Count == before && JsonNode.DeepEquals(current!.Data.Read(path), body["value"]), file);
                }
                else if (operation.Key == "updateComponents" && errors.Count != before)
                    Check(errors.Count == before + 1 && errors.Last() == "CATALOG_NOT_FOUND", file);
                else Check(errors.Count == before, file);
            }
            panel.UpdateLayout();
            var root = (Border)current!.Root;
            var mounted = root.Child is FrameworkElement { IsLoaded: true };
            if (Path.GetFileName(file) == "scaffold-simple-text.json")
                Check(errors.Count == 0 && mounted && root.Child is TextBlock { Text: "Hello, Minimal Catalog!" },
                    "simple Text must mount, not just pass schema validation");
            Console.WriteLine($"EXAMPLE: {Path.GetFileName(file)} state=created errors={string.Join(',', errors)} mounted={mounted}");
            router.ResetAll();
            Check(root.Child == null && current.Data.SubscriptionCount == 0 && panel.Children.Count == 0, file);
        }
    }

    private static async Task CheckRenderedAsync(TextBlock text, string expected)
    {
        text.UpdateLayout();
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(text);
        Check(text.IsLoaded && text.Text == expected && bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0, expected);
        // Only export known synthetic states, never arbitrary model strings or the desktop.
        if (Environment.GetEnvironmentVariable("A2UI_TEST_IMAGES") is { Length: > 0 } directory &&
            expected is "Ada" or "Lin" or "Hello Ada" or "Lin!" or "Hello Inline v1.0")
        {
            var file = Path.Combine(directory, expected.Replace(' ', '-').TrimEnd('!') + (expected.EndsWith('!') ? "-formatted" : "") + ".png");
            using var stream = File.Create(file).AsRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
            await encoder.FlushAsync();
        }
        Console.WriteLine("PASS: mounted " + expected);
    }

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }
}
