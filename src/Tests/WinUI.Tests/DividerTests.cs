// Isolated Divider card checks. Run with A2UI_CARD=Divider; the harness prints CARD ONLY: Divider.
// The subject is the production DividerAdapter factory. Column, Slider and DateTimeInput are
// named test substitutes so the pinned mixed case isolates Divider without crediting the whole
// scenario. The whole case divider_and_slider_datetime_render stays Phase 3 integration work.
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using A2UI.WinUI.Rendering.Renderers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;

internal static class DividerTests
{
    private const string Basic = CardHarness.FixtureId;

    [CardTest("Divider")]
    internal static async Task RunAsync(StackPanel panel)
    {
        // A Grid-column test Column keeps the real SlotLength contract visible per row.
        var siblings = new Dictionary<string, ComponentFactory>
        {
            ["Column"] = new(d => d["children"] is JsonArray,
                d => d["children"]!.AsArray().Select(node => node!.GetValue<string>()),
                (_, mount) =>
                {
                    var grid = new Grid();
                    for (int i = 0; i < mount.Children.Count; i++)
                    {
                        var slot = mount.Children[i];
                        grid.RowDefinitions.Add(new RowDefinition { Height = slot.SlotLength });
                        Grid.SetRow(slot.View, i);
                        grid.Children.Add(slot.View);
                    }
                    return grid;
                }),
            ["Slider"] = new(_ => true, _ => [], (_, _) => new Slider()),
            ["DateTimeInput"] = new(_ => true, _ => [], (_, _) => new DatePicker()),
        };

        // Pinned case isolation: conformance/core/adapter_conformance.yaml
        // divider_and_slider_datetime_render. The fixture is the exact pinned message; the
        // expected Divider facts below are independent of the renderer.
        var errors = new List<string>();
        VersionedSurface? current = null;
        using (var router = CardHarness.Create(panel, "Divider", DividerAdapter.Factory, siblings))
        {
            router.VersionedError += errors.Add;
            router.VersionedCreated += surface => { current = surface; panel.Children.Add(surface.Root); };
            router.SurfaceDeleted += (_, id) =>
            {
                if (current?.Id == id) { panel.Children.Remove(current.Root); current = null; }
            };
            router.PushFixture(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Divider", "pinned-divider.jsonl")).Trim());
            var surface = current ?? throw new InvalidOperationException("Pinned surface did not mount.");
            Check(errors.Count == 0, "pinned create errors: " + string.Join(',', errors));
            var root = (Grid)((Border)surface.Root).Child;
            Check(root.Children.Count == 3 && root.Children[1] is Slider && root.Children[2] is DatePicker,
                "ordered-child-slots");
            var line = (Microsoft.UI.Xaml.Shapes.Rectangle)root.Children[0];
            Check(ReferenceEquals(surface.Tree!.Children[0].View, line) && line.Width == 1 &&
                line.VerticalAlignment == VerticalAlignment.Stretch && line.HorizontalAlignment == HorizontalAlignment.Center,
                "pinned Divider renders axis vertical");
            Check(root.RowDefinitions[0].Height.IsAuto && surface.Tree.Children[0].SlotLength.IsAuto,
                "unweighted Divider keeps natural sizing");
            var divider = surface.Definitions.Values.Single(d => (string?)d["component"] == "Divider");
            Check(router.Catalog!.Resolve(divider, Basic) == DividerAdapter.Factory, "production Divider factory");
            Check(surface.Data.SubscriptionCount == 0, "Divider adds no model subscriptions");
            router.Push("""{"version":"1.0","deleteSurface":{"surfaceId":"adapter_surface"}}""");
            Check(current == null && panel.Children.Count == 0 && surface.Data.SubscriptionCount == 0, "pinned teardown");
        }

        // Both axes, visible pixels, the themed brush, automation name, rejection safety and
        // the axis-change rebuild at one fixed viewport for before.png and after.png.
        errors = [];
        current = null;
        var images = Environment.GetEnvironmentVariable("A2UI_TEST_IMAGES")!;
        Check(!string.IsNullOrEmpty(images), "A2UI_TEST_IMAGES must select the evidence directory");
        using (var router = CardHarness.Create(panel, "Divider", DividerAdapter.Factory, siblings))
        {
            router.VersionedError += errors.Add;
            router.VersionedCreated += surface => { current = surface; panel.Children.Add(surface.Root); };
            router.SurfaceDeleted += (_, id) =>
            {
                if (current?.Id == id) { panel.Children.Remove(current.Root); current = null; }
            };
            router.PushFixture("""{"version":"1.0","createSurface":{"surfaceId":"lines","catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","components":[{"id":"root","component":"Divider","@accessibility":{"label":"Section break"}}]}}""");
            var lines = current ?? throw new InvalidOperationException("Divider surface did not mount.");
            var host = (Border)lines.Root;
            host.Width = 320;
            host.Height = 160;
            panel.UpdateLayout();
            var horizontal = (Microsoft.UI.Xaml.Shapes.Rectangle)((Border)lines.Root).Child;
            Check(horizontal.Height == 1 && horizontal.HorizontalAlignment == HorizontalAlignment.Stretch &&
                horizontal.VerticalAlignment == VerticalAlignment.Center, "default axis is horizontal");
            var themed = Application.Current.Resources.TryGetValue("DividerStrokeColorDefaultBrush", out var value)
                ? value as Brush : null;
            Check(themed != null && ReferenceEquals(horizontal.Fill, themed), "themed resource brush");
            Check(AutomationProperties.GetName(horizontal) == "Section break", "explicit automation name");
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(horizontal);
            var (beforeRow, beforeColumn, width, height) =
                await CaptureAsync(host, Path.Combine(images, "before.png"));
            Check(width > 0 && beforeRow >= width * 9 / 10 && beforeColumn <= 2,
                $"horizontal divider visible across the width: row={beforeRow} column={beforeColumn}");

            // The distinguishing change: axis vertical replaces the mounted view.
            router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"lines","components":[{"id":"root","component":"Divider","axis":"vertical"}]}}""");
            Check(errors.Count == 0, "axis update accepted");
            var vertical = (Microsoft.UI.Xaml.Shapes.Rectangle)host.Child;
            Check(!ReferenceEquals(vertical, horizontal) && vertical.Width == 1 &&
                vertical.VerticalAlignment == VerticalAlignment.Stretch &&
                vertical.HorizontalAlignment == HorizontalAlignment.Center &&
                ReferenceEquals(vertical.Fill, themed), "axis change rebuilds the themed line");
            var (afterRow, afterColumn, afterWidth, afterHeight) =
                await CaptureAsync(host, Path.Combine(images, "after.png"));
            Check(width == afterWidth && height == afterHeight, "before and after share one fixed viewport");
            Check(afterColumn >= afterHeight * 9 / 10 && afterRow <= 2,
                $"vertical divider visible across the height: row={afterRow} column={afterColumn}");

            // Invalid axis and weight stay rejected without touching the mounted line.
            foreach (var component in new[]
                     {
                         """{"id":"root","component":"Divider","axis":"diagonal"}""",
                         """{"id":"root","component":"Divider","axis":5}""",
                         """{"id":"root","component":"Divider","weight":"two"}""",
                     })
                router.PushFixture($"{{\"version\":\"1.0\",\"createSurface\":{{\"surfaceId\":\"rejected\",\"catalogId\":\"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json\",\"components\":[{component}]}}}}");
            Check(errors.Count == 3 && errors.All(code => code == "VALIDATION_FAILED"),
                "invalid Divider definitions rejected: " + string.Join(',', errors));
            Check(lines.Id == current?.Id && ReferenceEquals(vertical, ((Border)current!.Root).Child),
                "rejection leaves the mounted line intact");

            router.Push("""{"version":"1.0","deleteSurface":{"surfaceId":"lines"}}""");
            Check(current == null && panel.Children.Count == 0 && lines.Data.SubscriptionCount == 0 &&
                errors.Count == 3, "divider teardown");
            Console.WriteLine($"DIVIDER: theme={panel.ActualTheme} scale={panel.XamlRoot.RasterizationScale} highContrast={new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast} " +
                $"native={horizontal.GetType().FullName} fill={horizontal.Fill.GetType().Name} " +
                $"automation='{AutomationProperties.GetName(horizontal)}' peer='{peer.GetName()}'");
            Console.WriteLine($"DIVIDER: interaction=none expected-model=none " +
                $"observed-subscriptions={lines.Data.SubscriptionCount} events=none rejections=3");
            Console.WriteLine($"DIVIDER: before=horizontal row={beforeRow} col={beforeColumn} " +
                $"after=vertical row={afterRow} col={afterColumn} viewport={width}x{height}");
            Console.WriteLine("DIVIDER: teardown=clean views=0 subscriptions=0");
        }

        // Weight rides the framework slot, not the Divider view, and survives natural sizing.
        errors = [];
        current = null;
        using (var router = CardHarness.Create(panel, "Divider", DividerAdapter.Factory, siblings))
        {
            router.VersionedError += errors.Add;
            router.VersionedCreated += surface => { current = surface; panel.Children.Add(surface.Root); };
            router.SurfaceDeleted += (_, id) =>
            {
                if (current?.Id == id) { panel.Children.Remove(current.Root); current = null; }
            };
            router.PushFixture("""{"version":"1.0","createSurface":{"surfaceId":"weighted","catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","components":[{"id":"root","component":"Column","children":["above","line","below"]},{"id":"above","component":"Text","text":"Above"},{"id":"line","component":"Divider","weight":2},{"id":"below","component":"Text","text":"Below"}]}}""");
            var surface = current ?? throw new InvalidOperationException("Weighted surface did not mount.");
            Check(errors.Count == 0, "weighted create errors: " + string.Join(',', errors));
            var grid = (Grid)((Border)surface.Root).Child;
            var slot = surface.Tree!.Children[1].SlotLength;
            Check(slot.IsStar && slot.Value == 2, "Divider weight becomes a star slot");
            Check(grid.RowDefinitions[1].Height.IsStar && grid.RowDefinitions[1].Height.Value == 2 &&
                grid.RowDefinitions[0].Height.IsAuto && grid.RowDefinitions[2].Height.IsAuto,
                "parent consumes the Divider slot length");
            router.Push("""{"version":"1.0","deleteSurface":{"surfaceId":"weighted"}}""");
            Check(current == null && panel.Children.Count == 0 && surface.Data.SubscriptionCount == 0,
                "weighted teardown");
        }
    }

    // Renders the element, counts opaque pixels per row and column, and stores the PNG.
    private static async Task<(int maxRow, int maxColumn, uint width, uint height)> CaptureAsync(
        FrameworkElement element, string file)
    {
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        int width = (int)bitmap.PixelWidth;
        int height = (int)bitmap.PixelHeight;
        var pixels = (await bitmap.GetPixelsAsync()).ToArray();
        int maxRow = 0, maxColumn = 0;
        for (int y = 0; y < height; y++)
        {
            int hits = 0;
            for (int x = 0; x < width; x++) hits += pixels[(y * width + x) * 4 + 3] != 0 ? 1 : 0;
            maxRow = Math.Max(maxRow, hits);
        }
        for (int x = 0; x < width; x++)
        {
            int hits = 0;
            for (int y = 0; y < height; y++) hits += pixels[(y * width + x) * 4 + 3] != 0 ? 1 : 0;
            maxColumn = Math.Max(maxColumn, hits);
        }
        using var stream = File.Create(file).AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
        await encoder.FlushAsync();
        return (maxRow, maxColumn, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight);
    }

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }
}
