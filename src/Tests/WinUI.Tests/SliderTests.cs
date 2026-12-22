// Isolated 1.0 Slider card checks. Run with A2UI_CARD=Slider from the Standalone folder.
// The subject is the real SliderAdapter on a native Slider. Column is a named test
// substitute for the pinned ordered-child scenario; Text is the production factory.
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;
using A2UI.WinUI.Rendering.Renderers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;

internal static class SliderTests
{
    private const string Catalog = "https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json";

    // Ordered-child stand-in for the pinned Column scenario. Static ordered children only.
    private static readonly ComponentFactory ColumnSubstitute = new(_ => true,
        def => def["children"]!.AsArray().Select(node => node!.GetValue<string>()),
        (_, mount) =>
        {
            var stack = new StackPanel();
            void Reconcile()
            {
                while (stack.Children.Count > mount.Children.Count) stack.Children.RemoveAt(stack.Children.Count - 1);
                while (stack.Children.Count < mount.Children.Count) stack.Children.Add(mount.Children[stack.Children.Count].View);
            }
            mount.ChildrenChanged += Reconcile;
            Reconcile();
            return stack;
        });

    [CardTest("Slider")]
    internal static async Task RunAsync(StackPanel panel)
    {
        var cases = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Slider", "cases.json")))!;
        await BoundAsync(panel, cases["bound"]!);
        Variants(panel, cases["variants"]!);
        Rejection(panel, cases["rejection"]!);
    }

    private static async Task BoundAsync(StackPanel panel, JsonNode bound)
    {
        var expect = bound["create"]!["expect"]!;
        using var router = CardHarness.Create(panel, "Slider", SliderAdapter.Factory,
            new Dictionary<string, ComponentFactory> { ["Column"] = ColumnSubstitute });
        var errors = new List<string>();
        VersionedSurface? created = null;
        router.VersionedError += errors.Add;
        router.VersionedCreated += surface => { created = surface; panel.Children.Add(surface.Root); };
        router.SurfaceDeleted += (_, _) => { created = null; panel.Children.Clear(); };

        router.PushFixture(bound["create"]!["message"]!.GetValue<string>());
        var surface = created ?? throw new InvalidOperationException("No surface created");
        Check(errors.Count == 0, "create errors: " + string.Join(',', errors));
        var slider = (Slider)surface.Tree!.Children[0].View;
        var summary = (TextBlock)surface.Tree.Children[1].View;
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(slider);
        Console.WriteLine($"SLIDER: theme={panel.ActualTheme} scale={panel.XamlRoot?.RasterizationScale} " +
            $"nativeType={slider.GetType().FullName} automationName='{peer?.GetName()}'");
        Check(slider.GetType().FullName == expect["nativeType"]!.GetValue<string>(), "native type");
        Check(slider.Minimum == expect["min"]!.GetValue<double>() && slider.Maximum == expect["max"]!.GetValue<double>(), "range");
        Check(slider.StepFrequency == expect["stepFrequency"]!.GetValue<double>(), "four divisions over 10..30 are frequency 5");
        Check(slider.SmallChange == 5 && peer?.GetName() == "Level", "keyboard step and inferred label");
        Check(slider.Value == expect["initialValue"]!.GetValue<double>(), "initial bound value");
        Check(summary.Text == expect["summaryInitial"]!.GetValue<string>(), "initial bound summary");

        // Fixed viewport so before.png and after.png are the same size and differ only in thumb position.
        // surface.Root is a Border with an explicit size, so its DesiredSize is deterministic.
        surface.Root.Width = 360;
        surface.Root.Height = 240;
        await CaptureAsync(surface.Root, "before.png");

        Check(slider.Focus(FocusState.Keyboard) && slider.FocusState == FocusState.Keyboard, "slider focused");
        var writes = 0;
        using var watch = surface.Data.Watch("/level", () => writes++);
        await CardKeyboard.PressAsync(slider, Windows.System.VirtualKey.Right);
        Check(surface.Data.Read("/level")!.GetValue<double>() == expect["afterOneStep"]!.GetValue<double>(), "one step moves 10 to 15");
        Check(writes == expect["writesAfterStep"]!.GetValue<int>(), "one write per step");
        Check(summary.Text == expect["summaryAfterStep"]!.GetValue<string>(), "bound summary follows the step");
        Console.WriteLine($"SLIDER: interaction=Right key while focused; expected model {expect["afterOneStep"]!.GetValue<double>()} observed {surface.Data.Read("/level")!.GetValue<double>()} writes={writes}");
        await CaptureAsync(surface.Root, "after.png");

        // Model updates refresh the view and must never echo an action or a write.
        router.PushFixture(bound["modelUpdate"]!["message"]!.GetValue<string>());
        Check(slider.Value == expect["afterModelUpdate"]!.GetValue<double>(), "model update to 30 reaches the view");
        Check(surface.Data.Read("/level")!.GetValue<double>() == expect["afterModelUpdate"]!.GetValue<double>(), "model holds 30");
        Check(writes == expect["writesAfterModelUpdate"]!.GetValue<int>(), "model update to 30 sends no action");
        Check(summary.Text == expect["summaryAfterModelUpdate"]!.GetValue<string>(), "bound summary follows the model");

        Console.WriteLine($"SLIDER: expected model=30 observed={slider.Value} writes={writes} (one edit, one model update)");
        // Out-of-range model values clamp in the view without writing back.
        router.PushFixture(bound["outOfRange"]!["message"]!.GetValue<string>());
        Check(slider.Value == expect["clampedView"]!.GetValue<double>(), "out-of-range clamps in the view");
        Check(surface.Data.Read("/level")!.GetValue<double>() == expect["outOfRangeModel"]!.GetValue<double>(), "model keeps the raw value");
        Check(writes == expect["writesAfterClamp"]!.GetValue<int>(), "clamped refresh sends no action");
        Console.WriteLine($"SLIDER: raw model {expect["outOfRangeModel"]!.GetValue<double>()} clamped to view {slider.Value}; expected writes {expect["writesAfterClamp"]!.GetValue<int>()} observed {writes}");

        router.PushFixture(bound["create"]!["delete"]!["message"]!.GetValue<string>());
        Check(created == null && panel.Children.Count == 0, "delete detaches the view");
        Check(surface.Data.SubscriptionCount == 0, "delete releases subscriptions");
        slider.Value = 20; // The owned lease detached the handler; nothing throws or writes.
        Check(writes == expect["writesAfterClamp"]!.GetValue<int>(), "no write after delete");
        Console.WriteLine("SLIDER: teardown=detached view, zero subscriptions, detached ValueChanged handler");
    }

    private static void Variants(StackPanel panel, JsonNode variants)
    {
        var cases = variants.AsArray().ToList();
        foreach (var number in new[] { "4", "4.0", "4e0" })
            cases.Add(JsonNode.Parse($$$"""
                {"name":"steps-{{{number}}}","slider":{"max":100,"value":25,"steps":{{{number}}}},"expectStepFrequency":25,"expectValue":25}
                """));
        foreach (var variant in cases)
        {
            var name = variant!["name"]!.GetValue<string>();
            using var router = CardHarness.Create(panel, "Slider", SliderAdapter.Factory,
                new Dictionary<string, ComponentFactory>());
            VersionedSurface? surface = null;
            var errors = new List<string>();
            router.VersionedError += errors.Add;
            router.VersionedCreated += current => { surface = current; panel.Children.Add(current.Root); };
            router.SurfaceDeleted += (_, _) => { surface = null; panel.Children.Clear(); };
            var definition = new JsonObject { ["id"] = "root", ["component"] = "Slider" };
            foreach (var (key, value) in variant["slider"]!.AsObject()) definition[key] = value!.DeepClone();
            router.PushFixture(new JsonObject
            {
                ["version"] = "1.0",
                ["createSurface"] = new JsonObject
                {
                    ["surfaceId"] = "variants",
                    ["catalogId"] = Catalog,
                    ["components"] = new JsonArray { definition },
                },
            }.ToJsonString());
            Check(errors.Count == 0 && surface != null, name + ": " + string.Join(',', errors));
            var mounted = surface!;
            var slider = (Slider)mounted.Tree!.View;
            Check(slider.StepFrequency == variant["expectStepFrequency"]!.GetValue<double>(), name + ": frequency");
            Check(slider.Value == variant["expectValue"]!.GetValue<double>(), name + ": value");
            if (variant["expectMinimum"] is JsonNode minimum)
                Check(slider.Minimum == minimum.GetValue<double>(), name + ": min defaults to 0");
            if (variant["expectAutomationName"] is JsonNode automation)
                Check(FrameworkElementAutomationPeer.CreatePeerForElement(slider).GetName() == automation.GetValue<string>(),
                    name + ": explicit automation name");
            if (variant["expectLiteralNoPath"]?.GetValueKind() == System.Text.Json.JsonValueKind.True)
            {
                slider.Value = 6;
                Check(mounted.Data.Read("/value") == null && errors.Count == 0, name + ": literal value has no live path");
            }
            router.Push("""{"version":"1.0","deleteSurface":{"surfaceId":"variants"}}""");
            Check(surface == null && panel.Children.Count == 0 && mounted.Data.SubscriptionCount == 0, name + ": teardown");
            Console.WriteLine($"PASS: variants/{name}");
        }
    }

    private static void Rejection(StackPanel panel, JsonNode rejection)
    {
        using var router = CardHarness.Create(panel, "Slider", SliderAdapter.Factory,
            new Dictionary<string, ComponentFactory>());
        var errors = new List<string>();
        var faults = new List<SurfaceFault>();
        VersionedSurface? created = null;
        router.VersionedError += errors.Add;
        router.Rejected += faults.Add;
        router.VersionedCreated += surface => { created = surface; panel.Children.Add(surface.Root); };
        router.SurfaceDeleted += (_, _) => { created = null; panel.Children.Clear(); };

        router.PushFixture(rejection["inverted"]!["message"]!.GetValue<string>());
        Check(created == null && errors.SequenceEqual([rejection["inverted"]!["error"]!.GetValue<string>()]),
            "inverted range rejected by the card factory");
        router.PushFixture(rejection["missingValue"]!["message"]!.GetValue<string>());
        Check(created == null && errors.SequenceEqual(["VALIDATION_FAILED", rejection["missingValue"]!["error"]!.GetValue<string>()]),
            "missing required value rejected by the schema");
        Check(faults.Count == 2 && faults.All(fault => fault.Code == "VALIDATION_FAILED"), "rejection details");

        foreach (var number in new[] { "4.5", "2147483648" })
        {
            router.PushFixture($$$"""
                {"version":"1.0","createSurface":{"surfaceId":"invalid","catalogId":"{{{Catalog}}}","components":[{"id":"root","component":"Slider","max":100,"value":25,"steps":{{{number}}}}]}}
                """);
            Check(created == null && errors.Last() == "VALIDATION_FAILED", "invalid divisions: " + number);
        }
        Check(faults.Count == 4, "fractional and out-of-range steps both rejected");

        // The rejected IDs stay reusable: the reservation is released with the failed create.
        router.PushFixture(rejection["recovery"]!["message"]!.GetValue<string>());
        Check(created != null && errors.Count == 4, "recovery after rejection");
        var slider = (Slider)created!.Tree!.View;
        Check(slider.StepFrequency == rejection["recovery"]!["expectStepFrequency"]!.GetValue<double>() &&
            slider.Value == rejection["recovery"]!["expectValue"]!.GetValue<double>(), "recovered definition");
        router.PushFixture(rejection["delete"]!["message"]!.GetValue<string>());
        Check(created == null && panel.Children.Count == 0, "rejection teardown");
        Console.WriteLine("PASS: rejection, schema-required fields and recovery");
    }

    private static async Task CaptureAsync(FrameworkElement element, string name)
    {
        if (Environment.GetEnvironmentVariable("A2UI_TEST_IMAGES") is not { Length: > 0 } directory) return;
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        // The first composition pass can report a slightly larger stale size. Crop to the
        // element's settled bounds so every capture of this card shares one fixed viewport.
        int width = (int)element.ActualWidth;
        int height = (int)element.ActualHeight;
        Check(bitmap.PixelWidth >= width && bitmap.PixelHeight >= height,
            name + $" render {bitmap.PixelWidth}x{bitmap.PixelHeight} below viewport {width}x{height}");
        int stride = (int)bitmap.PixelWidth * 4;
        var source = (await bitmap.GetPixelsAsync()).ToArray();
        var pixels = new byte[width * height * 4];
        for (int row = 0; row < height; row++)
            Buffer.BlockCopy(source, row * stride, pixels, row * width * 4, width * 4);
        var file = Path.Combine(directory, name);
        using var stream = File.Create(file).AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)width, (uint)height, 96, 96, pixels);
        await encoder.FlushAsync();
        Console.WriteLine($"SLIDER: captured {name} {width}x{height}");
    }

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }
}
