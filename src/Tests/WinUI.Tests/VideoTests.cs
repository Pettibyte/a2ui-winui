// Video card proof. Isolated native run with A2UI_CARD=Video; named test siblings stand in
// for the pinned case's Image, AudioPlayer, Icon and Column. The subject is always the real
// Video factory. Poster bytes come from private fixtures under Fixtures/Video.
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json.Nodes;
using A2UI.WinUI;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using A2UI.WinUI.Rendering.Renderers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

internal static class VideoTests
{
    private static readonly (byte R, byte G, byte B) RedPixel = (255, 0, 0);
    private static readonly (byte R, byte G, byte B) GreenPixel = (0, 255, 0);

    /// <summary>Defers poster fetches until the test completes them, so ordering is deterministic.</summary>
    private sealed class PosterHandler : HttpMessageHandler
    {
        private readonly List<TaskCompletionSource<HttpResponseMessage>> _pending = [];
        internal List<CancellationToken> Tokens { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            Tokens.Add(cancellation);
            _pending.Add(response);
            cancellation.Register(() => response.TrySetCanceled());
            return response.Task;
        }

        internal void Complete(int index, byte[] png)
        {
            var content = new ByteArrayContent(png);
            content.Headers.ContentType = MediaTypeHeaderValue.Parse("image/png");
            _pending[index].SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    [CardTest("Video")]
    internal static async Task RunAsync(StackPanel panel)
    {
        var diagnostics = new List<string>();
        var handler = new PosterHandler();
        using var media = new MediaResolver((_, message) => diagnostics.Add(message), handler);
        media.AllowHost("media.example");
        using var router = CardHarness.Create(panel, "Video", Video.Factory, new Dictionary<string, ComponentFactory>
        {
            ["Column"] = new(d => d["children"] is JsonArray,
                d => d["children"]!.AsArray().Select(c => c!.GetValue<string>()),
                (_, mount) =>
                {
                    var stack = new StackPanel();
                    foreach (var child in mount.Children) stack.Children.Add(child.View);
                    return stack;
                }),
            ["Image"] = Sibling, ["AudioPlayer"] = Sibling, ["Icon"] = Sibling,
        }, null, media);
        var errors = new List<string>();
        router.VersionedError += errors.Add;
        var surfaces = new Dictionary<string, VersionedSurface>(StringComparer.Ordinal);
        router.VersionedCreated += surface => { surfaces[surface.Id] = surface; panel.Children.Add(surface.Root); };
        router.SurfaceDeleted += (_, id) =>
        {
            if (surfaces.Remove(id, out var surface)) panel.Children.Remove(surface.Root);
        };
        Console.WriteLine($"ENV: theme={Application.Current.RequestedTheme} scale={panel.XamlRoot?.RasterizationScale} " +
            $"native={typeof(MediaPlayerElement).FullName} interaction=updateDataModel (Video is read-only)");

        // Pinned composition: the real Video mounts between the named sibling substitutes,
        // in the pinned order, and binds /media/videoUrl through the media policy.
        router.PushFixture(Fixture("adapter_surface.jsonl"));
        panel.UpdateLayout();
        Check(surfaces.TryGetValue("adapter_surface", out var adapter) && errors.Count == 0, "adapter surface created");
        var column = (StackPanel)((Border)adapter!.Root).Child!;
        Check(column.Children.Count == 4 && column.Children[0] is FrameworkElement { Tag: "Image" } &&
            column.Children[2] is FrameworkElement { Tag: "AudioPlayer" } &&
            column.Children[3] is FrameworkElement { Tag: "Icon" },
            "named siblings keep the pinned order");
        var videoView = (Grid)column.Children[1];
        var player = (MediaPlayerElement)videoView.Children[0];
        Check(videoView.Children.Count == 2 && player is { MinHeight: 180, AreTransportControlsEnabled: true },
            "real native player with transport controls");
        Check(adapter.Data.SubscriptionCount == 1, "one live url subscription");
        Check(player.Source != null, "allowlisted https url resolves through the media policy");
        Check((string?)adapter.Data.Read("/media/videoUrl") == "https://media.example/intro.mp4", "bound url model");

        // Source replacement and deny-by-default, one deterministic step at a time.
        var steps = FixtureSteps("adapter_updates.jsonl");
        var expected = new[] { "https://media.example/intro-v2.mp4", "https://blocked.example/evil.mp4", "https://media.example/intro.mp4" };
        var previous = player.Source;
        for (var i = 0; i < steps.Length; i++)
        {
            router.PushFixture(steps[i]);
            Check((string?)adapter.Data.Read("/media/videoUrl") == expected[i], $"step {i} model");
            if (i == 1) Check(player.Source == null, "step 1 blocked url leaves the player empty");
            else
            {
                Check(player.Source != null && !ReferenceEquals(player.Source, previous), $"step {i} attaches a fresh source");
                previous = player.Source;
            }
            Console.WriteLine($"UPDATE {i}: expected={expected[i]} observed-source={(player.Source == null ? "none" : "attached")}");
        }
        router.Push("""{"version":"1.0","deleteSurface":{"surfaceId":"adapter_surface"}}""");
        Check(!surfaces.ContainsKey("adapter_surface") && adapter.Data.SubscriptionCount == 0 && player.Source == null,
            "adapter teardown detaches the view, subscriptions and source");

        // Poster focus: the poster loads through the image policy, hides once the player
        // has a source, returns when the source clears, and fences stale loads. The two
        // captures share one layout state (poster shown over empty playback) so the only
        // visible change is the reactive poster itself.
        router.PushFixture(Fixture("poster_surface.jsonl"));
        panel.UpdateLayout();
        Check(surfaces.TryGetValue("poster_surface", out var clip) && errors.Count == 0, "poster surface created");
        var posterView = (Grid)((Border)clip!.Root).Child!;
        var posterPlayer = (MediaPlayerElement)posterView.Children[0];
        var posterImage = (Image)posterView.Children[1];
        Check(AutomationProperties.GetName(posterView) == "Intro clip", "explicit automation name");
        Check(clip.Data.SubscriptionCount == 2, "url and poster subscriptions");
        Check(posterPlayer.Source == null && posterImage.Visibility == Visibility.Collapsed,
            "blocked initial url keeps the player empty and the poster unloaded");
        handler.Complete(0, FixtureBytes("poster-red.png"));
        await WaitForAsync(() => posterImage.Source != null, "poster load applies");
        panel.UpdateLayout();
        Check(posterImage.Visibility == Visibility.Visible && await CenterPixelAsync(panel, posterView) == RedPixel,
            "poster shows while playback is empty");
        Console.WriteLine($"AUTOMATION: view='{AutomationProperties.GetName(posterView)}' player='{AutomationProperties.GetName(posterPlayer)}'");
        await CaptureAsync(posterView, "before.png", "red poster over empty playback");

        var posterSteps = FixtureSteps("poster_updates.jsonl");
        router.PushFixture(posterSteps[2]);
        Check(posterImage.Visibility == Visibility.Collapsed, "a pending poster clears the old image");
        handler.Complete(1, FixtureBytes("poster-green.png"));
        await WaitForAsync(() => posterImage.Source != null, "poster replacement load applies");
        panel.UpdateLayout();
        Check((string?)clip.Data.Read("/media/posterUrl") == "https://media.example/poster-green.png" &&
            posterImage.Visibility == Visibility.Visible && await CenterPixelAsync(panel, posterView) == GreenPixel,
            "the reactive poster replacement is visible");
        await CaptureAsync(posterView, "after.png", "green poster over empty playback");

        router.PushFixture(posterSteps[0]);
        Check((string?)clip.Data.Read("/media/videoUrl") == "https://media.example/clip.mp4" &&
            posterPlayer.Source != null && posterImage.Visibility == Visibility.Collapsed,
            "poster step 0: source attaches and the poster hides");

        router.PushFixture(posterSteps[1]);
        panel.UpdateLayout();
        Check((string?)clip.Data.Read("/media/videoUrl") == "https://blocked.example/clip.mp4" &&
            posterPlayer.Source == null && posterImage.Visibility == Visibility.Visible &&
            await CenterPixelAsync(panel, posterView) == GreenPixel, "poster step 1: cleared source returns the poster");

        router.PushFixture(posterSteps[3]);
        router.PushFixture(posterSteps[4]);
        Check(handler.Tokens.Count == 4 && handler.Tokens[2].IsCancellationRequested && !handler.Tokens[3].IsCancellationRequested,
            "poster step 4: the superseded request is cancelled");
        handler.Complete(3, FixtureBytes("poster-green.png"));
        await WaitForAsync(() => posterImage.Source != null, "poster step 4 load applies");
        panel.UpdateLayout();
        Check(posterImage.Visibility == Visibility.Visible && await CenterPixelAsync(panel, posterView) == GreenPixel,
            "poster step 4: the latest request wins");

        router.PushFixture(posterSteps[5]);
        Check((string?)clip.Data.Read("/media/posterUrl") == "https://blocked.example/p.png" &&
            posterImage.Visibility == Visibility.Collapsed, "poster step 5: a blocked poster never shows");

        router.Push("""{"version":"1.0","deleteSurface":{"surfaceId":"poster_surface"}}""");
        Check(!surfaces.ContainsKey("poster_surface") && clip.Data.SubscriptionCount == 0 && posterPlayer.Source == null,
            "poster teardown stops playback and releases subscriptions");
        router.ResetAll();
        Check(panel.Children.Count == 0 && errors.Count == 0, "clean teardown without surface errors");
        Check(diagnostics.Any(m => m.Contains("Media blocked")) && diagnostics.Any(m => m.Contains("Image blocked")),
            "policy denials are logged");
        Console.WriteLine("PASS: Video binding, replacement, poster policy, stale fence, automation and teardown");
    }

    private static readonly ComponentFactory Sibling = new(_ => true, _ => [],
        (definition, _) => new Border { Tag = definition["component"]!.GetValue<string>() });

    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Video", name)).Trim();

    private static string[] FixtureSteps(string name) =>
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Video", name))
            .Where(line => line.Length > 0).ToArray();

    private static byte[] FixtureBytes(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Video", name));

    private static async Task WaitForAsync(Func<bool> condition, string what)
    {
        for (var attempt = 0; attempt < 500 && !condition(); attempt++) await Task.Delay(10);
        Check(condition(), what);
    }

    private static async Task<(byte R, byte G, byte B)> CenterPixelAsync(StackPanel panel, FrameworkElement element)
    {
        panel.UpdateLayout();
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        var data = (await bitmap.GetPixelsAsync()).ToArray();
        Check(bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0 && data.Length >= 4,
            $"poster render {bitmap.PixelWidth}x{bitmap.PixelHeight} pixels={data.Length}");
        var center = ((int)(bitmap.PixelHeight / 2) * (int)bitmap.PixelWidth + (int)(bitmap.PixelWidth / 2)) * 4;
        return (data[center + 2], data[center + 1], data[center]);
    }

    private static async Task CaptureAsync(FrameworkElement element, string name, string state)
    {
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        Check(bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0, name);
        if (Environment.GetEnvironmentVariable("A2UI_TEST_IMAGES") is { Length: > 0 } directory)
        {
            var file = Path.Combine(directory, name);
            using var stream = File.Create(file).AsRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
            await encoder.FlushAsync();
            Console.WriteLine($"CAPTURE: {name} {bitmap.PixelWidth}x{bitmap.PixelHeight} state={state}");
        }
    }

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }
}