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
            await ReplayExamplesAsync(panel, corpus);
        await ReferenceAsync(panel);
        await UnicodeIdentifier(panel);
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
        router.PushFixture(LegacyData + "\n" + Greeting + "\n" + Delete);
        Check(current == null && router.DataModel.Read("greeting", "/name")!.GetValue<string>() == "legacy", "legacy reservation");
        router.PushFixture(LegacyDelete + "\n" + Greeting);
        var original = current ?? throw new InvalidOperationException("No greeting surface");
        var root = (Border)original.Root;
        var text = (TextBlock)root.Child;
        await CheckRenderedAsync(text, "Ada");
        router.PushFixture(Greeting + "\n" + LegacyDelete + "\n" + LegacyData);
        Check(errors.SequenceEqual(Enumerable.Repeat("INTEGRITY_ERROR", 5)) && text.Text == "Ada", "cross-version protection");
        errors.Clear();
        router.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"greeting","path":"/name","value":"Lin"}}""");
        Check(ReferenceEquals(root.Child, text), "native instance reused");
        await CheckRenderedAsync(text, "Lin");
        router.Push(Delete);
        Check(current == null && panel.Children.Count == 0 && root.Child == null && original.Data.SubscriptionCount == 0, "delete");
        router.PushFixture(Greeting);
        Check(!original.Data.Write("/name", "stale") && ((TextBlock)((Border)current!.Root).Child).Text == "Ada", "generation fence");
        router.ResetAll();

        var smoke = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "smoke.json")))!;
        var fixture = smoke["core/adapter_conformance.yaml"]!.AsArray().Single()!;
        Check(fixture["name"]!.GetValue<string>() == "single_message_v10_surface_render", "adapter fixture identity");
        var step = fixture["steps"]!.AsArray().Single()!;
        router.PushFixture(step["messages"]!.AsArray().Single()!.ToJsonString());
        var card = (Border)((Border)current!.Root).Child;
        await CheckRenderedAsync((TextBlock)card.Child, step["expectViewTree"]!["children"]![0]!["text"]!.GetValue<string>());
        Check(JsonNode.DeepEquals(current.Data.Read("/"), step["expectDataModel"]), "adapter data");
        Check(catalog.Resolve(current.Definitions.Values.Single(d => (string?)d["component"] == "Text"), CardHarness.FixtureId)
            == A2UI.WinUI.Rendering.Renderers.Text.Factory, "production Text required");
        NativeEvidence.Emit(new Receipt.Probe("inline-text", "Text", "Card"));
        router.ResetAll();

        router.PushFixture(Greeting);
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
            NativeEvidence.Emit(new Receipt.Passed("adapter/markdown_subset.yaml", name));
        }
        current.Data.Write("/name", string.Join("", Enumerable.Repeat("**x**", 1100)));
        Check(caption.Inlines.Count >= 1100, "Markdown was degraded by a renderer-only run cap");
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
        var declared = new MediaPolicy { AllowedHosts = ["media.example"] };
        foreach (var (resolver, policy, approved) in new (MediaResolver?, MediaPolicy, bool)[]
            { (null, default, false), (null, declared, true), (allowed, default, true) })
        {
            using var router = CardHarness.Create(panel, "Text", A2UI.WinUI.Rendering.Renderers.Text.Factory,
                new Dictionary<string, ComponentFactory>(), new() { OpenUrl = _ => true }, resolver, policy);
            VersionedSurface? surface = null;
            router.VersionedCreated += s => surface = s;
            router.PushFixture(Greeting);
            var mount = surface!.Tree!;
            Check(mount.ResolvePlayback(url) == (approved ? new Uri(url) : null), "media host policy");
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
        NativeEvidence.Emit(new Receipt.Probe("media-policy", "media", "none"));
    }

    private static async Task ReplayExamplesAsync(StackPanel panel, string corpus)
    {
        var files = Directory.GetFiles(Path.Combine(corpus, "catalogs/basic/v1/examples"), "*.json", SearchOption.AllDirectories);
        var pin = JsonNode.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "upstream.lock.json")))!;
        var expected = pin["sha256"]!.AsObject().Select(p => p.Key)
            .Where(p => p.StartsWith("catalogs/basic/v1/examples/", StringComparison.Ordinal)).Order(StringComparer.Ordinal);
        Check(files.Select(file => Path.GetRelativePath(corpus, file).Replace('\\', '/')).Order(StringComparer.Ordinal)
            .SequenceEqual(expected) && files.Length == pin["examples"]!.GetValue<int>(), "Basic example discovery");
        var failures = new List<Exception>();
        foreach (var file in files.Order(StringComparer.Ordinal))
        {
            try { await RenderExampleAsync(file); }
            catch (Exception ex)
            {
                Console.WriteLine($"GALLERY FAILURE: {Path.GetFileName(file)}: {ex.Message}");
                failures.Add(ex);
                panel.Children.Clear();
            }
        }
        if (failures.Count != 0) throw new AggregateException(failures);

        async Task RenderExampleAsync(string file)
        {
            using var server = new ImageTests.StubServer { Fallback = await ImageTests.PngAsync(40, 120, 180) };
            using var media = new MediaResolver(null, server);
            using var router = A2UIRouter.CreateWithResolver(panel.DispatcherQueue, media);
            // The pinned gallery requests model sync. Consent only for this
            // synthetic, in-process recording peer, never the production host.
            router.EnableVersionOne(new()
            {
                Peer = new SessionTests(), AllowDisclosure = (_, _) => true, AllowModelSync = _ => true,
            });
            var errors = new List<string>();
            router.VersionedError += errors.Add;
            router.Rejected += fault => Console.WriteLine($"GALLERY FAULT: {Path.GetFileName(file)} {fault.Code} {fault.Path} {fault.Message}");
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
                else Check(errors.Count == before, file + ": " + string.Join(',', errors));
            }
            panel.UpdateLayout();
            var root = (Border)current!.Root;
            var mounted = root.Child is FrameworkElement { IsLoaded: true };
            var tree = current.Tree ?? throw new InvalidOperationException("No rendered tree: " + file);
            Check(errors.Count == 0 && mounted && tree.View == root.Child && tree.View.XamlRoot == panel.XamlRoot, file);
            Check(current.Definitions["root"]["component"]!.GetValue<string>() switch
            {
                "Card" => tree.View is Border { Child: not null },
                "Column" or "Row" => tree.View is Grid { Children.Count: > 0 },
                "Text" => tree.View is TextBlock,
                _ => false,
            }, "unexpected gallery root: " + file);
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(tree.View);
            var pixels = (await bitmap.GetPixelsAsync()).ToArray();
            Check(bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0 &&
                Enumerable.Range(0, pixels.Length / 4).Any(i => pixels[4 * i + 3] != 0), "empty gallery frame: " + file);
            if (Environment.GetEnvironmentVariable("A2UI_TEST_IMAGES") is { Length: > 0 } directory)
                await SaveAsync(bitmap, Path.Combine(directory, Path.GetFileNameWithoutExtension(file) + ".png"));
            Console.WriteLine($"GALLERY: {Path.GetFileName(file)} {tree.View.GetType().Name} {bitmap.PixelWidth}x{bitmap.PixelHeight} theme={tree.View.ActualTheme} scale={tree.View.XamlRoot.RasterizationScale}");
            if (Path.GetFileName(file) == "scaffold-simple-text.json")
                Check(errors.Count == 0 && mounted && root.Child is TextBlock { Text: "Hello, Minimal Catalog!" },
                    "simple Text must mount, not just pass schema validation");
            NativeEvidence.Emit(new Receipt.Example(Path.GetFileName(file), "created", errors.ToArray(), mounted));
            router.ResetAll();
            Check(root.Child == null && current.Data.SubscriptionCount == 0 && panel.Children.Count == 0, file);
            var digest = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file));
            NativeEvidence.Emit(new Receipt.Rendered(Path.GetFileName(file), Convert.ToHexStringLower(digest)));
        }
    }

    [CardTest("UnicodeIdentifier")]
    internal static async Task UnicodeIdentifier(StackPanel panel)
    {
        using var router = CardHarness.Create(panel, "Text", A2UI.WinUI.Rendering.Renderers.Text.Factory,
            new Dictionary<string, ComponentFactory>
            {
                ["Card"] = new(d => d["child"] is JsonValue, d => [d["child"]!.GetValue<string>()],
                    (_, mount) => new Border { Child = mount.Children.Single().View }),
            });
        var errors = new List<string>();
        VersionedSurface? current = null;
        router.Rejected += fault => errors.Add(fault.Code);
        router.VersionedCreated += surface => { current = surface; panel.Children.Add(surface.Root); };
        router.SurfaceDeleted += (_, id) =>
        {
            if (current?.Id == id) { panel.Children.Remove(current.Root); current = null; }
        };
        router.PushFixture("""{"version":"1.0","createSurface":{"surfaceId":"unicode","catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","components":[{"id":"root","component":"Card","child":"ünïcode"},{"id":"ünïcode","component":"Text","text":"before"}]}}""");
        await Task.Yield();
        var original = current ?? throw new InvalidOperationException("No Unicode surface");
        var card = (Border)((Border)original.Root).Child;
        var text = (TextBlock)card.Child;
        Check(text.Text == "before", "Unicode component ID mounts");
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"unicode","components":[{"id":"bad-id","component":"Text","text":"after"}]}}""");
        await Task.Yield();
        Check(errors.SequenceEqual(["VALIDATION_FAILED"]) && text.Text == "before" && ReferenceEquals(card.Child, text), "invalid ID preserves the prior view");
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"unicode","components":[{"id":"ünïcode","component":"Text","text":"after"}]}}""");
        await Task.Yield();
        Check(errors.Count == 1 && text.Text == "after", "Unicode update remains usable");
        router.ResetAll();
        Check(panel.Children.Count == 0, "Unicode surface cleanup");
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
            await SaveAsync(bitmap, file);
        }
        NativeEvidence.Emit(new Receipt.Check("mounted-" + expected));
    }

    internal static async Task SaveAsync(RenderTargetBitmap bitmap, string file)
    {
        using var stream = File.Create(file).AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
        await encoder.FlushAsync();
    }

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }
}
