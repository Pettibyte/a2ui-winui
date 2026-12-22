// Column 1.0 card checks: the real ColumnAdapter factory, production Text children
// and one named Divider test substitute. Run with A2UI_CARD=Column. Proves declared
// order, cross-axis alignment, weighted rows, justify distribution, template slots,
// accessibility plumbing, rejection safety and teardown. No production registration.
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

internal static class ColumnTests
{
    private const string Basic = "https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json";

    // Named sibling substitute for the Divider card: a visible thin rule, no children.
    private static readonly ComponentFactory DividerSubstitute = new(_ => true, _ => [], (_, _) =>
        new Microsoft.UI.Xaml.Shapes.Rectangle { Width = 60, Height = 2, Fill = new SolidColorBrush(Microsoft.UI.Colors.SlateGray) });

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }

    [CardTest("Column")]
    internal static async Task RunAsync(StackPanel panel)
    {
        using var router = CardHarness.Create(panel, "Column", ColumnAdapter.Factory,
            new Dictionary<string, ComponentFactory> { ["Divider"] = DividerSubstitute });
        var errors = new List<string>();
        VersionedSurface? current = null;
        router.VersionedError += errors.Add;
        router.VersionedCreated += surface => { current = surface; panel.Children.Add(surface.Root); };
        router.SurfaceDeleted += (_, id) =>
        {
            if (current?.Id == id) { panel.Children.Remove(current.Root); current = null; }
        };
        void Reset()
        {
            router.ResetAll();
            errors.Clear();
            Check(current == null && panel.Children.Count == 0, "reset detached every view");
        }

        // Phase 1: pinned fixture, declared order, cross-axis alignment, screenshots.
        var fixture = JsonNode.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "Column", "column_surface.json")))!;
        Check((string?)fixture["version"] == "1.0", "fixture protocol");
        router.PushFixture(fixture.ToJsonString());
        var surface = current ?? throw new InvalidOperationException("fixture surface");
        Check(errors.Count == 0, "fixture errors");
        var grid = (Grid)surface.Tree!.View;
        panel.UpdateLayout();
        Check(grid.RowDefinitions.Count == 3 && grid.Children.Count == 3, "declared rows");
        var header = (TextBlock)grid.Children[0];
        var rule = (Microsoft.UI.Xaml.Shapes.Rectangle)grid.Children[1];
        var footer = (TextBlock)grid.Children[2];
        Check(Grid.GetRow(header) == 0 && Grid.GetRow(rule) == 1 && Grid.GetRow(footer) == 2, "declared order");
        Check(header.Text == "Header" && footer.Text == "Footer", "bound children");
        Check(header.HorizontalAlignment == HorizontalAlignment.Left &&
              rule.HorizontalAlignment == HorizontalAlignment.Left &&
              footer.HorizontalAlignment == HorizontalAlignment.Left, "align start");
        LogEnvironment(grid, "align=start justify=start");
        await CaptureAsync(panel, grid, "before", 320, 400);
        // Interaction is the shared model path; Column itself stays passive.
        Check(surface.Data.Write("/header", "Headline"), "model write");
        Check(header.Text == "Headline", "reactive child update");
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"column-card","components":[{"id":"root","component":"Column","children":["header","separator","footer"],"align":"center","justify":"spaceEvenly"}]}}""");
        Check(errors.Count == 0, "justify update accepted");
        var centered = (Grid)current!.Tree!.View;
        Check(!ReferenceEquals(centered, grid), "layout rebuilt on justify change");
        panel.UpdateLayout();
        Check(centered.RowDefinitions.Count == 7 &&
              centered.RowDefinitions[1].Height.IsAuto && centered.RowDefinitions[3].Height.IsAuto &&
              centered.RowDefinitions[5].Height.IsAuto, "spaceEvenly keeps natural child rows");
        Check(centered.RowDefinitions[0].Height.IsStar && centered.RowDefinitions[2].Height.IsStar &&
              centered.RowDefinitions[4].Height.IsStar && centered.RowDefinitions[6].Height.IsStar, "spaceEvenly adds four star spacers");
        var header2 = (TextBlock)centered.Children[0];
        var rule2 = (Microsoft.UI.Xaml.Shapes.Rectangle)centered.Children[1];
        Check(centered.Children.Count == 3 && Grid.GetRow(header2) == 1 && Grid.GetRow(rule2) == 3 &&
              Grid.GetRow((FrameworkElement)centered.Children[2]) == 5, "spacers consume rows, not visual children");
        Check(Grid.GetRow(header2) == 1 && Grid.GetRow(rule2) == 3 && header2.Text == "Headline", "order and content preserved");
        Check(header2.HorizontalAlignment == HorizontalAlignment.Center &&
              rule2.HorizontalAlignment == HorizontalAlignment.Center, "align center");
        await CaptureAsync(panel, centered, "after", 320, 400);
        Console.WriteLine("OBSERVED: interaction=model write /header Header->Headline in mounted TextBlock; align start->center; justify start->spaceEvenly; expected=4 star spacers plus 3 natural rows, observed=" +
            centered.RowDefinitions.Count + " rows");
        Reset();

        // Phase 2: weight divides the height left after natural sizing at two heights.
        router.PushFixture("""{"version":"1.0","createSurface":{"surfaceId":"weights","catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","components":[{"id":"root","component":"Column","children":["top","middle","note"]},{"id":"top","component":"Text","text":"Top","weight":1},{"id":"middle","component":"Text","text":"Middle","weight":3},{"id":"note","component":"Text","text":"Note"}]}}""");
        Check(errors.Count == 0, "weights surface");
        var weighted = (Grid)current!.Tree!.View;
        Check(weighted.RowDefinitions.Count == 3 &&
              weighted.RowDefinitions[0].Height.IsStar && weighted.RowDefinitions[0].Height.Value == 1 &&
              weighted.RowDefinitions[1].Height.IsStar && weighted.RowDefinitions[1].Height.Value == 3 &&
              weighted.RowDefinitions[2].Height.IsAuto, "slot lengths become rows");
        foreach (var height in new[] { 240, 360 })
        {
            weighted.Width = 200;
            weighted.Height = height;
            panel.UpdateLayout();
            var top = weighted.RowDefinitions[0].ActualHeight;
            var middle = weighted.RowDefinitions[1].ActualHeight;
            var note = weighted.RowDefinitions[2].ActualHeight;
            Check(top > 0 && Math.Abs(middle - 3 * top) <= 3 && note > 0 &&
                  Math.Abs(top + middle + note - height) <= 2, $"weighted rows at {height}");
        }
        Console.WriteLine("OBSERVED: weight 1:3 split the leftover height at 240 and 360 while the natural note row kept its size");
        Reset();

        // Phase 3: main-axis distribution at a fixed 300px viewport.
        router.PushFixture("""{"version":"1.0","createSurface":{"surfaceId":"justify","catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","components":[{"id":"root","component":"Column","children":["first","second"]},{"id":"first","component":"Text","text":"First"},{"id":"second","component":"Text","text":"Second"}]}}""");
        Check(errors.Count == 0, "justify surface");
        Check(((Grid)current!.Tree!.View).RowDefinitions.Count == 2, "default start has no spacers");
        async Task<double[]> RowsAsync(string justify)
        {
            var message = new JsonObject
            {
                ["version"] = "1.0",
                ["updateComponents"] = new JsonObject
                {
                    ["surfaceId"] = "justify",
                    ["components"] = new JsonArray(new JsonObject
                    {
                        ["id"] = "root",
                        ["component"] = "Column",
                        ["children"] = new JsonArray("first", "second"),
                        ["justify"] = justify,
                    }),
                },
            };
            router.PushFixture(message.ToJsonString());
            Check(errors.Count == 0, justify + " accepted");
            var layout = (Grid)current!.Tree!.View;
            layout.Width = 200;
            layout.Height = 300;
            panel.UpdateLayout();
            return layout.RowDefinitions.Select(row => row.ActualHeight).ToArray();
        }
        var evenly = await RowsAsync("spaceEvenly");
        Check(evenly.Length == 5, "spaceEvenly rows");
        var evenGap = (300 - evenly[1] - evenly[3]) / 3;
        Check(Math.Abs(evenly[0] - evenGap) <= 2 && Math.Abs(evenly[2] - evenGap) <= 2 && Math.Abs(evenly[4] - evenGap) <= 2,
            "spaceEvenly splits equally");
        var between = await RowsAsync("spaceBetween");
        Check(between.Length == 3 && Math.Abs(between[1] - (300 - between[0] - between[2])) <= 2, "spaceBetween single gap");
        var around = await RowsAsync("spaceAround");
        Check(around.Length == 5, "spaceAround rows");
        var aroundGap = 300 - around[1] - around[3];
        Check(Math.Abs(around[0] - aroundGap / 4) <= 2 && Math.Abs(around[4] - aroundGap / 4) <= 2 &&
              Math.Abs(around[2] - aroundGap / 2) <= 2, "spaceAround half edges");
        var end = await RowsAsync("end");
        Check(end.Length == 3 && Math.Abs(end[0] - (300 - end[1] - end[2])) <= 2, "end packs bottom");
        var center = await RowsAsync("center");
        Check(center.Length == 4 && Math.Abs(center[0] - center[3]) <= 2 &&
              Math.Abs(center[0] - (300 - center[1] - center[2]) / 2) <= 2, "center packs middle");
        var stretch = await RowsAsync("stretch");
        Check(stretch.Length == 2 && Math.Abs(stretch[0] - 150) <= 2 && Math.Abs(stretch[1] - 150) <= 2, "stretch fills");
        Console.WriteLine("OBSERVED: spaceEvenly spaceBetween spaceAround end center and stretch distributions measured at 300px");
        Reset();

        // Phase 4: template children, declared order, growth and release.
        router.PushFixture("""{"version":"1.0","createSurface":{"surfaceId":"rows","catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","dataModel":{"rows":[{"text":"Alpha"},{"text":"Beta"}]},"components":[{"id":"root","component":"Column","children":{"componentId":"rowText","path":"/rows"}},{"id":"rowText","component":"Text","text":{"@path":"text"}}]}}""");
        Check(errors.Count == 0, "template surface");
        var rows = (Grid)current!.Tree!.View;
        Check(rows.RowDefinitions.Count == 2, "two occurrences");
        Check(rows.Children.Cast<TextBlock>().Select(text => text.Text).SequenceEqual(["Alpha", "Beta"]), "occurrence order");
        Check(current.Data.SubscriptionCount == 3, "expansion plus two bindings");
        Check(current.Data.Write("/rows", new JsonArray(new JsonObject { ["text"] = "Only" })), "shrink");
        Check(rows.RowDefinitions.Count == 1 && rows.Children.Count == 1 &&
              ((TextBlock)rows.Children[0]).Text == "Only", "shrink reconciles");
        Check(current.Data.SubscriptionCount == 2, "removed occurrence released its subscription");
        Check(current.Data.Write("/rows/1", new JsonObject { ["text"] = "Gamma" }), "grow");
        Check(rows.RowDefinitions.Count == 2 && rows.Children.Cast<TextBlock>().Select(text => text.Text).SequenceEqual(["Only", "Gamma"]), "append order");
        Check(current.Data.SubscriptionCount == 3, "new occurrence bound");
        Console.WriteLine("OBSERVED: template occurrences 2->1->2 in declared order; subscriptions 3->2->3 across shrink and grow");
        Reset();

        // Phase 5: accessibility plumbing on the real Column view.
        router.PushFixture("""{"version":"1.0","createSurface":{"surfaceId":"a11y","catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","components":[{"id":"root","component":"Column","children":["note"],"@accessibility":{"label":"Main column","description":"Vertical layout","live":"polite"}},{"id":"note","component":"Text","text":"Status","@accessibility":{"label":"Status note"}}]}}""");
        Check(errors.Count == 0, "accessibility surface");
        var a11y = (Grid)current!.Tree!.View;
        Check(AutomationProperties.GetName(a11y) == "Main column" &&
              AutomationProperties.GetHelpText(a11y) == "Vertical layout" &&
              AutomationProperties.GetLiveSetting(a11y) == AutomationLiveSetting.Polite, "explicit attributes");
        Check(AutomationProperties.GetAccessibilityView(a11y) == AccessibilityView.Content, "visible by default");
        Check(AutomationProperties.GetName((TextBlock)a11y.Children[0]) == "Status note", "child label");
        LogEnvironment(a11y, "align=stretch justify=start automation");
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"a11y","components":[{"id":"root","component":"Column","children":["note"],"@accessibility":{"label":"Main column","description":"Vertical layout","live":"polite","hidden":true}}]}}""");
        Check(errors.Count == 0, "hidden update");
        Check(AutomationProperties.GetAccessibilityView((Grid)current!.Tree!.View) == AccessibilityView.Raw, "hidden subtree");
        Console.WriteLine("OBSERVED: automation name='Main column' help='Vertical layout' live=polite; hidden=true maps to Raw");
        Reset();

        // Phase 6: malformed child lists and cycles are rejected without changing state.
        router.PushFixture("""{"version":"1.0","createSurface":{"surfaceId":"guard","catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","components":[{"id":"root","component":"Column","children":["body"]},{"id":"body","component":"Text","text":"Body"}]}}""");
        Check(errors.Count == 0 && current!.Tree!.View is Grid, "guard surface");
        var guardView = current.Tree!.View;
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"guard","components":[{"id":"root","component":"Column","children":"oops"}]}}""");
        Check(errors.SequenceEqual(["VALIDATION_FAILED"]) && ReferenceEquals(current.Tree!.View, guardView), "malformed children rejected");
        errors.Clear();
        router.PushFixture("""{"version":"1.0","createSurface":{"surfaceId":"cycle","catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","components":[{"id":"root","component":"Column","children":["root"]}]}}""");
        Check(errors.SequenceEqual(["INTEGRITY_ERROR"]) && current!.Id == "guard" && panel.Children.Count == 1, "cycle rejected");
        Reset();

        // Phase 7: deletion releases the mounted tree and every subscription.
        router.PushFixture("""{"version":"1.0","createSurface":{"surfaceId":"final","catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","dataModel":{"body":"Body"},"components":[{"id":"root","component":"Column","children":["body"]},{"id":"body","component":"Text","text":{"@path":"/body"},"weight":2}]}}""");
        Check(errors.Count == 0, "final surface");
        var final = current!;
        var finalTree = final.Tree!;
        Check(final.Data.SubscriptionCount == 1, "final binding");
        router.Push("""{"version":"1.0","deleteSurface":{"surfaceId":"final"}}""");
        Check(current == null && panel.Children.Count == 0 && errors.Count == 0, "deleted");
        Check(final.Data.SubscriptionCount == 0 && ((Border)final.Root).Child == null, "teardown");
        Console.WriteLine("OBSERVED: deleteSurface removed the root and released all subscriptions and slot handlers");
    }

    // RenderTargetBitmap can return a stale, content-sized frame right after a resize.
    // Pump the dispatcher and re-render until the committed frame matches the fixed viewport.
    // RenderTargetBitmap keeps a stale composition for an already-rendered nested element,
    // so a resize does not commit a frame at the new viewport. Capture inside a fresh
    // fixed-size host to commit a clean frame, then restore the mounted tree.
    private static async Task CaptureAsync(StackPanel panel, FrameworkElement element, string name, double width, double height)
    {
        if (Environment.GetEnvironmentVariable("A2UI_TEST_IMAGES") is not { Length: > 0 } directory)
        {
            Console.WriteLine("SKIP: image capture without A2UI_TEST_IMAGES");
            return;
        }
        var container = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(element) as Border
            ?? throw new InvalidOperationException(name + " is not nested under a Border");
        var host = new Grid { Width = width, Height = height, Background = new SolidColorBrush(Microsoft.UI.Colors.Gray) };
        element.Width = width;
        element.Height = height;
        element.HorizontalAlignment = HorizontalAlignment.Stretch;
        element.VerticalAlignment = VerticalAlignment.Stretch;
        RenderTargetBitmap bitmap = new();
        container.Child = null;
        host.Children.Add(element);
        panel.Children.Add(host);
        try
        {
            // Force a fresh composition pass for the re-hosted element.
            element.Visibility = Visibility.Collapsed;
            panel.UpdateLayout();
            await PumpAsync(panel);
            element.Visibility = Visibility.Visible;
            panel.UpdateLayout();
            host.UpdateLayout();
            await PumpAsync(panel);
            await WaitForFrameAsync();
            bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(host);
        }
        finally
        {
            panel.Children.Remove(host);
            host.Children.Clear();
            container.Child = element;
        }
        Check(bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0, name + " rendered");
        Check(Math.Abs((double)bitmap.PixelWidth / bitmap.PixelHeight - width / height) < 0.05,
            name + $" viewport {bitmap.PixelWidth}x{bitmap.PixelHeight}");
        using var stream = File.Create(Path.Combine(directory, name + ".png")).AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
        await encoder.FlushAsync();
        Console.WriteLine($"IMAGE: {name}.png {bitmap.PixelWidth}x{bitmap.PixelHeight}");
    }

    private static Task PumpAsync(FrameworkElement element)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        element.DispatcherQueue.TryEnqueue(() => completion.TrySetResult());
        return completion.Task;
    }

    // Waits for the next composition frame (bounded), so a resized visual commits.
    internal static Task WaitForFrameAsync()
    {
        var frame = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? sender, object e)
        {
            CompositionTarget.Rendering -= Handler;
            frame.TrySetResult(true);
        }
        CompositionTarget.Rendering += Handler;
        return Task.WhenAny(frame.Task, Task.Delay(500));
    }

    private static void LogEnvironment(Grid grid, string stage)
    {
        Check(grid.XamlRoot?.RasterizationScale > 0, "mounted scale");
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(grid);
        Console.WriteLine($"ENV: stage={stage} theme={grid.ActualTheme} scale={grid.XamlRoot!.RasterizationScale} native={grid.GetType().Name} rows={grid.RowDefinitions.Count} automation={peer?.GetName() ?? string.Empty}");
    }
}