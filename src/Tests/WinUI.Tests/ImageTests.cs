// Isolated 1.0 Image card proof. Run only through the Phase 2 wrapper with A2UI_CARD=Image.
// Subject: the real ImageAdapter factory. Column, Video, AudioPlayer and Icon are named
// test substitutes, never the subject. The media resolver is backed by a deterministic
// stub server, so this run uses no network, no desktop input and no real media. The
// pinned mixed case media_components_bind_url_and_name is isolated to its Image subject;
// the whole case stays unsupported until Phase 3.
using System.Net;
using System.Text.Json.Nodes;
using A2UI.WinUI;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using A2UI.WinUI.Rendering.Renderers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;
using XamlImage = Microsoft.UI.Xaml.Controls.Image;

internal static class ImageTests
{
    private const string SurfaceId = "adapter_surface";
    private const string HeroId = "hero_img";
    private static int s_checks;

    [CardTest("Image")]
    internal static async Task RunAsync(StackPanel panel)
    {
        var fixture = JsonNode.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "Image", "media_components_bind_url_and_name.json")))!;
        Check(fixture["case"]!.GetValue<string>() == "media_components_bind_url_and_name", "fixture identity");

        var red = await PngAsync(200, 40, 40);
        var blue = await PngAsync(40, 80, 200);
        var green = await PngAsync(40, 160, 60);
        var teal = await PngAsync(20, 140, 180);
        using var server = new StubServer
        {
            Colors =
            {
                ["https://example.com/banner-v1.png"] = red,
                ["https://example.com/banner-v2.png"] = blue,
                ["https://example.com/slow.png"] = green,
                ["https://example.com/slow2.png"] = green,
                ["https://example.com/fast.png"] = teal,
                ["https://example.com/map.png"] = await PngAsync(40, 80, 200, 64, 16),
                ["https://example.com/tiny.png"] = await PngAsync(40, 80, 200, 8, 8),
            },
            Fallback = await PngAsync(120, 60, 160),
        };
        var diagnostics = new List<(A2UILogLevel Level, string Message)>();
        using var media = new MediaResolver((level, message) => diagnostics.Add((level, message)), server);
        media.AllowHost("example.com");
        using var router = CardHarness.Create(panel, "Image", ImageAdapter.Factory,
            new Dictionary<string, ComponentFactory>
            {
                ["Column"] = ColumnSubstitute(),
                ["Video"] = LeafSubstitute("Video"),
                ["AudioPlayer"] = LeafSubstitute("AudioPlayer"),
                ["Icon"] = LeafSubstitute("Icon"),
            },
            media: media);
        VersionedSurface? current = null;
        var errors = new List<string>();
        router.VersionedCreated += surface => { current = surface; panel.Children.Add(surface.Root); };
        router.SurfaceDeleted += (_, id) =>
        {
            if (current?.Id == id) { panel.Children.Remove(current.Root); current = null; }
        };
        router.VersionedError += errors.Add;
        string? images = Environment.GetEnvironmentVariable("A2UI_TEST_IMAGES");

        string Update(string url) => new JsonObject
        {
            ["version"] = "1.0",
            ["updateDataModel"] = new JsonObject
            {
                ["surfaceId"] = SurfaceId,
                ["path"] = "/media/imageUrl",
                ["value"] = url,
            },
        }.ToJsonString();
        string Redefine(string? url, string? variant, string? fit)
        {
            var definition = new JsonObject
            {
                ["id"] = HeroId,
                ["component"] = "Image",
                ["url"] = url == null ? new JsonObject { ["@path"] = "/media/imageUrl" } : JsonValue.Create(url),
            };
            if (variant != null) definition["variant"] = variant;
            if (fit != null) definition["fit"] = fit;
            return new JsonObject
            {
                ["version"] = "1.0",
                ["updateComponents"] = new JsonObject { ["surfaceId"] = SurfaceId, ["components"] = new JsonArray(definition) },
            }.ToJsonString();
        }
        async Task<MountedComponent> RedefineAsync(string url, string? variant, string? fit)
        {
            router.PushFixture(Redefine(url, variant, fit));
            Check(errors.Count == 0, "redefinition accepted");
            var mount = current!.Tree!.Children[0];
            Check(mount.View is XamlImage or Border or Viewbox, "image or wrapped image");
            return mount;
        }
        static XamlImage Inner(MountedComponent mount) => mount.View as XamlImage
            ?? ((Border)mount.View).Child as XamlImage
            ?? throw new InvalidOperationException("missing image view");

        Console.WriteLine("CASE: media_components_bind_url_and_name isolated to Image; shared reactive-source and media-policy, whole case deferred to Phase 3");

        // Phase 1: the pinned createSurface resolves the bound url through the single
        // resolver, applies the schema defaults and exposes description as the name.
        router.PushFixture(fixture["createSurface"]!.ToJsonString());
        Check(errors.Count == 0 && current is { Id: SurfaceId }, "create");
        var column = (StackPanel)((Border)current!.Root).Child;
        Check(column.Children.Count == 4, "pinned child count");
        Check(current!.Tree!.Children.Select(child => child.DefinitionId).SequenceEqual(
            [HeroId, "intro_video", "podcast_audio", "status_icon"]), "declared child order");
        var hero = current.Tree.Children[0];
        var image = (XamlImage)hero.View;
        Check(current.Tree.Children[1].View is Border && current.Tree.Children[2].View is Border &&
            current.Tree.Children[3].View is Border, "named substitutes mounted");
        await WaitUntilAsync(() => image.Source is BitmapImage loaded && loaded.PixelWidth == 64, "bound url resolved");
        Check(server.Requests.SequenceEqual(["https://example.com/banner-v1.png"]), "single resolver request");
        Check(AutomationProperties.GetName(image) == "Hero banner", "description is the accessible name");
        Check(image.Stretch == Stretch.Fill, "default fit is fill");
        Check(image.Height == 160 && double.IsNaN(image.Width), "default variant is mediumFeature");
        Check(current.Data.SubscriptionCount >= 1, "live url subscription");
        Console.WriteLine($"ENVIRONMENT: theme={Application.Current.RequestedTheme} scale={panel.XamlRoot?.RasterizationScale:0.###} native={image.GetType().FullName}");
        Console.WriteLine($"AUTOMATION: expected name='Hero banner' observed='{AutomationProperties.GetName(image)}'");
        Console.WriteLine($"MODEL: expected url='https://example.com/banner-v1.png' observed='{current.Data.Read("/media/imageUrl")}'");
        Console.WriteLine($"EVENTS: expected requests=1 observed={server.Requests.Count} subscriptions={current.Data.SubscriptionCount}");
        Console.WriteLine("INTERACTION: Image has no gesture surface; reactive changes arrive through updateDataModel");

        // Fixed viewport so both captures compare the same window onto the control.
        // Yield so the size change completes a full layout pass before the first capture.
        image.Width = 128;
        image.Height = 96;
        panel.UpdateLayout();
        await Task.Delay(50);
        panel.UpdateLayout();
        await CaptureAsync("before.png", image, images);

        // Phase 2: the pinned updateDataModel swaps the source in the same instance.
        var firstSource = image.Source;
        router.Push(fixture["updateDataModel"]!.ToJsonString());
        Check(errors.Count == 0, "update accepted");
        Check((string?)current.Data.Read("/media/imageUrl") == "https://example.com/banner-v2.png", "model updated");
        Check(ReferenceEquals(hero.View, image), "native instance reused");
        await WaitUntilAsync(() => !ReferenceEquals(firstSource, image.Source) && image.Source is not null, "rebound source");
        Check(server.Requests.Count == 2 && server.Requests[1] == "https://example.com/banner-v2.png", "second request for updated url");
        Console.WriteLine($"MODEL/EVENTS: expected url='banner-v2.png' requests=2 observed='{server.Requests[^1]}' requests={server.Requests.Count}");
        await CaptureAsync("after.png", image, images);

        // Phase 3: a slow load must not overwrite a newer URL result (stale fence).
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Gate = gate;
        router.PushFixture(Update("https://example.com/slow.png"));
        await WaitUntilAsync(() => server.Requests.Contains("https://example.com/slow.png"), "slow load started");
        var slowToken = server.Tokens[^1];
        var beforeSwap = image.Source;
        router.PushFixture(Update("https://example.com/fast.png"));
        await WaitUntilAsync(() => !ReferenceEquals(beforeSwap, image.Source) && image.Source is not null, "fast load won");
        Check(slowToken.IsCancellationRequested && gate.Task.IsCanceled, "stale load cancelled and fenced");
        // The 1.0 mount seam exposes no diagnostic logger, so BindSource logs nothing;
        // cancellation is proven by the request token and the released gate instead.
        server.Gate = null;
        Console.WriteLine($"EVENTS: expected stale load cancelled then fast kept observed=cancelled={slowToken.IsCancellationRequested} fenced={gate.Task.IsCanceled}");

        // Phase 4: a literal-to-literal description patch keeps the occurrence and rebinds the name.
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"adapter_surface","components":[{"id":"hero_img","component":"Image","url":{"@path":"/media/imageUrl"},"description":"Renamed banner"}]}}""");
        Check(errors.Count == 0, "description patch accepted");
        Check(ReferenceEquals(hero.View, image) && ReferenceEquals(current.Tree.Children[0].View, image), "literal patch kept the instance");
        Check(AutomationProperties.GetName(image) == "Renamed banner", "reactive description");
        Console.WriteLine($"AUTOMATION: expected name='Renamed banner' observed='{AutomationProperties.GetName(image)}'");

        // Phase 5: policy safety. A blocked host and a non-https scheme render nothing
        // without reaching the server; an empty bound url clears the same instance.
        var requestCount = server.Requests.Count;
        router.PushFixture(Update("https://blocked.example/replacement.png"));
        Check(image.Source == null && ReferenceEquals(hero.View, image), "blocked bound replacement clears stale pixels");
        router.PushFixture(Redefine("https://blocked.example/x.png", null, null));
        await WaitUntilAsync(() => diagnostics.Count(d => d.Message.Contains("Image blocked")) >= 2, "both blocked hosts warned");
        Check(((XamlImage)current.Tree.Children[0].View).Source is null, "blocked source renders nothing");
        router.PushFixture(Redefine("ftp://example.com/x.png", null, null));
        await WaitUntilAsync(() => diagnostics.Count(d => d.Message.Contains("Image blocked")) >= 3, "non-https scheme warned");
        Check(server.Requests.Count == requestCount, "blocked urls never reached the server");
        router.PushFixture(Redefine(null, null, null));
        var bound = (XamlImage)current.Tree.Children[0].View;
        Check(bound.Source == null && server.Requests.Count == requestCount, "blocked binding remains denied on remount");
        router.PushFixture(Update("https://example.com/fast.png"));
        await WaitUntilAsync(() => bound.Source is not null, "bound url reloaded");
        router.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"adapter_surface","path":"/media/imageUrl","value":""}}""");
        await WaitUntilAsync(() => bound.Source is null, "cleared url removed the bitmap");
        Check(ReferenceEquals(current.Tree.Children[0].View, bound), "clear kept the instance");
        Console.WriteLine("SAFETY: blocked host and ftp scheme refused without a request; empty url cleared the same instance");

        // Phase 6: variant and fit mapping on fresh occurrences.
        var icon = Inner(await RedefineAsync("https://example.com/fast.png", "icon", null));
        Check(icon.Width == 24 && icon.Height == 24, "variant icon is 24x24");
        var avatar = await RedefineAsync("https://example.com/fast.png", "avatar", null);
        Check(avatar.View is Border { CornerRadius.TopLeft: 20 } border && border.Child is XamlImage face &&
            face.Width == 40 && face.Height == 40, "avatar rounds the 40px image");
        var cover = Inner(await RedefineAsync("https://example.com/fast.png", "mediumFeature", "cover"));
        Check(cover.Height == 160 && cover.Stretch == Stretch.UniformToFill, "mediumFeature with cover");
        var contain = Inner(await RedefineAsync("https://example.com/fast.png", "largeFeature", "contain"));
        Check(contain.Height == 240 && contain.Stretch == Stretch.Uniform, "largeFeature with contain");
        var header = Inner(await RedefineAsync("https://example.com/fast.png", "header", "fill"));
        Check(header.Stretch == Stretch.Fill && header.HorizontalAlignment == HorizontalAlignment.Stretch, "explicit header fill");
        var headerContain = Inner(await RedefineAsync("https://example.com/map.png", "header", "contain"));
        headerContain.Width = headerContain.Height = 48;
        await CheckBoundsAsync(headerContain, 48, 12);
        var none = Inner(await RedefineAsync("https://example.com/fast.png", null, "none"));
        Check(none.Height == 160 && none.Stretch == Stretch.None, "missing variant defaults to mediumFeature; fit none");
        var small = await RedefineAsync("https://example.com/tiny.png", "icon", "scaleDown");
        await CheckBoundsAsync(small.View, 8, 8);
        var large = await RedefineAsync("https://example.com/map.png", "icon", "scaleDown");
        await CheckBoundsAsync(large.View, 24, 6);
        Console.WriteLine("VARIANTS: icon 24x24, avatar rounded 40, explicit header fit and scaleDown bounds passed");

        // Phase 7: teardown. A pending load is cancelled on delete, subscriptions end
        // and a late model write or late response cannot touch the detached view.
        var finalGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        router.PushFixture(Redefine(null, null, null)); // phase 6 left a literal url; rebind to the model path
        server.Gate = finalGate;
        router.PushFixture(Update("https://example.com/slow2.png"));
        await WaitUntilAsync(() => server.Requests.Contains("https://example.com/slow2.png"), "pending load before delete");
        var pendingToken = server.Tokens[^1];
        var requestsBeforeDelete = server.Requests.Count;
        var original = current!;
        router.Push("""{"version":"1.0","deleteSurface":{"surfaceId":"adapter_surface"}}""");
        Check(current == null && panel.Children.Count == 0, "delete detached the surface");
        Check(pendingToken.IsCancellationRequested, "pending load cancelled on detach");
        Check(original.Data.SubscriptionCount == 0, "subscriptions released");
        Check(!original.Data.Write("/media/imageUrl", "stale"), "detached write refused");
        Check(server.Requests.Count == requestsBeforeDelete, "no request after delete");
        Check(!finalGate.TrySetResult(), "late release after delete is inert");
        router.ResetAll();
        Check(errors.Count == 0 && panel.Children.Count == 0, "clean teardown");
        Console.WriteLine($"TEARDOWN: expected clean observed=subscriptions={original.Data.SubscriptionCount} views={panel.Children.Count} errors={errors.Count} requests={server.Requests.Count}");
        Console.WriteLine($"RESULT: checks={s_checks} requests={server.Requests.Count} diagnostics={diagnostics.Count}");
    }

    private static ComponentFactory ColumnSubstitute() => new(_ => true,
        definition => definition["children"]!.AsArray().Select(node => (string)node!),
        (_, mount) =>
        {
            var stack = new StackPanel();
            foreach (var child in mount.Children) stack.Children.Add(child.View);
            return stack;
        });

    private static ComponentFactory LeafSubstitute(string name) => new(_ => true, _ => [],
        (_, _) => new Border { Child = new TextBlock { Text = name } });

    private static async Task CheckBoundsAsync(FrameworkElement frame, int width, int height)
    {
        var image = frame is Viewbox box ? (XamlImage)box.Child : (XamlImage)frame;
        await WaitUntilAsync(() => image.Source is BitmapImage { PixelWidth: > 0 }, "decoded image");
        frame.UpdateLayout();
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(frame);
        var pixels = (await bitmap.GetPixelsAsync()).ToArray();
        var opaque = Enumerable.Range(0, pixels.Length / 4).Where(i => pixels[4 * i + 3] >= 128).ToArray();
        Check(opaque.Length > 0, "image has visible pixels");
        var columns = opaque.Select(i => i % bitmap.PixelWidth);
        var rows = opaque.Select(i => i / bitmap.PixelWidth);
        double scale = frame.XamlRoot.RasterizationScale;
        int w = columns.Max() - columns.Min() + 1, h = rows.Max() - rows.Min() + 1;
        Check(Math.Abs(w - width * scale) <= 1 && Math.Abs(h - height * scale) <= 1,
            $"image bounds {w}x{h} pixels, expected {width}x{height} at {scale}");
    }

    internal static async Task<byte[]> PngAsync(byte r, byte g, byte b, uint width = 64, uint height = 48)
    {
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, width, height, 96, 96, pixels);
        await encoder.FlushAsync();
        stream.Seek(0);
        var reader = new DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync((uint)stream.Size);
        var result = new byte[stream.Size];
        reader.ReadBytes(result);
        return result;
    }

    private static async Task CaptureAsync(string name, FrameworkElement element, string? directory)
    {
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        Console.WriteLine($"CAPTURE: {name} viewport={element.ActualWidth}x{element.ActualHeight} pixels={bitmap.PixelWidth}x{bitmap.PixelHeight}");
        if (directory == null) return;
        var file = Path.Combine(directory, name);
        using var stream = File.Create(file).AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
        await encoder.FlushAsync();
        Console.WriteLine($"CAPTURE: saved {file}");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string description)
    {
        for (int attempt = 0; attempt < 200 && !condition(); attempt++)
            await Task.Delay(25);
        if (!condition()) throw new InvalidOperationException("Timed out waiting for " + description);
    }

    private static void Check(bool condition, string operation)
    {
        s_checks++;
        if (!condition) throw new InvalidOperationException(operation);
    }

    internal sealed class StubServer : HttpMessageHandler
    {
        internal Dictionary<string, byte[]> Colors { get; } = new(StringComparer.Ordinal);
        internal byte[] Fallback { get; set; } = Array.Empty<byte>();
        internal TaskCompletionSource? Gate { get; set; }
        internal readonly List<string> Requests = [];
        internal readonly List<CancellationToken> Tokens = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            Requests.Add(url);
            Tokens.Add(cancellationToken);
            if (Gate is { } gate && url.Contains("/slow", StringComparison.Ordinal))
            {
                using var cancellation = cancellationToken.Register(() => gate.TrySetCanceled());
                await gate.Task;
                cancellationToken.ThrowIfCancellationRequested();
            }
            var colors = Colors.TryGetValue(url, out var bytes) ? bytes : Fallback;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(colors),
            };
        }
    }
}