// Isolated AudioPlayer card checks. Program runs these only with A2UI_CARD=AudioPlayer.
// Synthetic, in-process inputs only: no network, no real user input, no desktop capture.
using System.Runtime.InteropServices.WindowsRuntime;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

internal static class AudioPlayerTests
{
    private const string SurfaceId = "audio_card";
    private const string PinnedUrl = "https://example.com/podcast-ep1.mp3";
    private const string UpdatedUrl = "https://example.com/podcast-ep2.mp3";
    private const string ReactiveCaption = "Reactive caption";

    [CardTest("AudioPlayer")]
    internal static async Task RunAsync(StackPanel panel)
    {
        var lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "AudioPlayer", "audio_card.jsonl"));
        Check(lines.Length == 5 && lines.All(line => line.StartsWith("{\"version\":\"1.0\",", StringComparison.Ordinal)),
            "fixture shape");
        using var media = new MediaResolver();
        media.AllowHost("example.com");
        using var router = CardHarness.Create(panel, "AudioPlayer",
            A2UI.WinUI.Rendering.Renderers.AudioPlayer.Factory, new Dictionary<string, ComponentFactory>(), media: media);
        var errors = new List<string>();
        VersionedSurface? current = null;
        router.VersionedError += errors.Add;
        router.VersionedCreated += surface => { current = surface; panel.Children.Add(surface.Root); };
        router.SurfaceDeleted += (_, id) =>
        {
            if (current?.Id == id) { panel.Children.Remove(current.Root); current = null; }
        };

        router.PushFixture(lines[0]);
        var first = current ?? throw new InvalidOperationException("No surface");
        var model = first.Data;
        Check(errors.Count == 0 && first.Id == SurfaceId, "create");
        var mount = first.Tree!;
        var stack = (StackPanel)mount.View;
        var caption = (TextBlock)stack.Children[0];
        var player = (MediaPlayerElement)stack.Children[1];
        Check(caption.Text == "Episode 1" && caption.Style != null, "literal caption styled");
        Check(player.MinHeight == 50 && player.AreTransportControlsEnabled && player.Source != null, "native player");
        Check(mount.ResolvePlayback(PinnedUrl) == new Uri(PinnedUrl), "bound url resolves");
        Check(model.Read("/media/audioUrl")!.GetValue<string>() == PinnedUrl, "bound model value");
        Check(model.SubscriptionCount == 1, "one url subscription");
        Check(string.IsNullOrEmpty(AutomationProperties.GetName(mount.View)), "no name before accessibility");
        Console.WriteLine($"AUDIOPLAYER CONTEXT: theme={Application.Current.RequestedTheme} scale={panel.XamlRoot?.RasterizationScale} " +
            $"native={player.GetType().FullName} minHeight={player.MinHeight} controls={player.AreTransportControlsEnabled}");


        router.PushFixture(lines[1]);
        Check(errors.Count == 0 && model.Read("/media/audioUrl")!.GetValue<string>() == UpdatedUrl &&
            mount.ResolvePlayback(UpdatedUrl) == new Uri(UpdatedUrl) && player.Source != null, "reactive url update");
        foreach (var blocked in new[] { "http://example.com/x.mp3", "https://blocked.example/x.mp3", "file:///C:/x.mp3", "not-a-url" })
        {
            Check(model.Write("/media/audioUrl", blocked), "write admitted: " + blocked);
            Check(player.Source == null, "policy blocks source: " + blocked);
        }
        Check(model.Write("/media/audioUrl", PinnedUrl) && player.Source != null, "allowed url restored");

        var replaced = player;
        router.PushFixture(lines[2]);
        Check(errors.Count == 0 && !ReferenceEquals(first.Tree!.View, stack), "definition replacement remounts");
        stack = (StackPanel)first.Tree!.View;
        Check(stack.Children.Count == 1 && stack.Children[0] is MediaPlayerElement, "empty bound caption stays absent");
        player = (MediaPlayerElement)stack.Children[0];
        Check(replaced.Source == null, "replaced mount releases playback");
        Check(AutomationProperties.GetName(first.Tree!.View) == "Podcast player", "explicit automation name");
        Check(model.SubscriptionCount == 2, "url and caption subscriptions");

        // A native player can open a URI even without Play(). Capture the caption change on
        // an idle player, not an attempted stream from the synthetic allowlisted host.
        Check(model.Write("/media/audioUrl", "") && player.Source == null, "clear source for caption proof");
        Check(model.Write("/media/caption", "Episode 1") && stack.Children[0] is TextBlock { Text: "Episode 1" },
            "bound caption appears on an initially empty mount");
        await CaptureAsync(panel, "before.png");
        router.PushFixture(lines[3]);
        Check(errors.Count == 0 && stack.Children.Count == 2 && ((TextBlock)stack.Children[0]).Text == ReactiveCaption,
            "reactive caption appears");
        await CaptureAsync(panel, "after.png");

        Check(model.Write("/media/audioUrl", UpdatedUrl) && player.Source != null, "live source before deletion");
        router.PushFixture(lines[4]);
        Check(current == null && panel.Children.Count == 0, "surface deleted");
        Check(player.Source == null && mount.ResolvePlayback(PinnedUrl) == null, "no playback after deletion");
        Check(model.SubscriptionCount == 0 && !model.Write("/media/audioUrl", UpdatedUrl), "stale write fenced");
        Check(errors.Count == 0, "no router errors");
        Console.WriteLine("AUDIPLAYER INTERACTION: none; no Play command; caption captures use an empty source; transport controls present");
        Console.WriteLine("AUDIOPLAYER TEARDOWN: deleted, source released, subscriptions 0, stale write refused");
        Console.WriteLine("SHARED: reactive-source media-policy isolation AudioPlayer");
    }

    private static async Task CaptureAsync(StackPanel panel, string file)
    {
        if (Environment.GetEnvironmentVariable("A2UI_TEST_IMAGES") is not { Length: > 0 } directory)
            throw new InvalidOperationException("A2UI_TEST_IMAGES missing");
        panel.Width = 640;
        panel.Height = 360;
        panel.UpdateLayout();
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(panel);
        Check(bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0, "rendered viewport");
        using var stream = File.Create(Path.Combine(directory, file)).AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
        await encoder.FlushAsync();
        Console.WriteLine("AUDIOPLAYER CAPTURE: " + file);
    }

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }
}