// Isolated Row card proof. Run with A2UI_CARD=Row on an authorized isolated desktop.
// The subject is the real Row factory; Column, Card and Button are named test
// substitutes that only mount slots. Production Text is the real sibling leaf.
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using A2UI.WinUI.Rendering.Renderers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;

internal static class RowTests
{
    private const double ViewWidth = 360;
    private const double ViewHeight = 120;

    private static readonly ComponentFactory ColumnSub = new(_ => true,
        def => def["children"] is JsonArray ids ? ids.Select(id => id!.GetValue<string>()) : [],
        (_, parent) =>
        {
            var stack = new StackPanel { Orientation = Orientation.Vertical };
            void Reconcile()
            {
                while (stack.Children.Count > parent.Children.Count) stack.Children.RemoveAt(stack.Children.Count - 1);
                while (stack.Children.Count < parent.Children.Count) stack.Children.Add(parent.Children[stack.Children.Count].View);
            }
            parent.ChildrenChanged += Reconcile;
            Reconcile();
            return stack;
        });

    private static readonly ComponentFactory CardSub = new(_ => true, SingleChild,
        (_, parent) => new Border { Child = parent.Children.SingleOrDefault()?.View });

    private static readonly ComponentFactory ButtonSub = new(_ => true, SingleChild,
        (_, parent) => new Button { Content = parent.Children.SingleOrDefault()?.View });

    private static IEnumerable<string> SingleChild(JsonObject def) =>
        def["child"] is JsonValue value && value.TryGetValue<string>(out var id) ? [id] : [];

    [CardTest("Row")]
    internal static async Task RunAsync(StackPanel panel)
    {
        var scale = panel.XamlRoot is { } root
            ? root.RasterizationScale.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
            : "n/a";
        Console.WriteLine("ROW ENV: theme=" + Application.Current.RequestedTheme + " scale=" + scale);

        using var router = CardHarness.Create(panel, "Row", Row.Factory,
            new Dictionary<string, ComponentFactory> { ["Column"] = ColumnSub, ["Card"] = CardSub, ["Button"] = ButtonSub });
        var errors = new List<string>();
        router.VersionedError += errors.Add;
        VersionedSurface? current = null;
        router.VersionedCreated += surface => { current = surface; panel.Children.Add(surface.Root); };
        router.SurfaceDeleted += (_, id) =>
        {
            if (current?.Id == id) { panel.Children.Remove(current.Root); current = null; }
        };

        var messages = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Row", "messages.json")))!;

        void PushScenario(string scenario)
        {
            foreach (var message in messages[scenario]!.AsArray())
                router.PushFixture(message!.ToJsonString());
            panel.UpdateLayout();
        }

        async Task<VersionedSurface> MountAsync(string scenario)
        {
            errors.Clear();
            PushScenario(scenario);
            Check(current != null, scenario + ": surface created");
            return current!;
        }

        async Task UnmountAsync(VersionedSurface surface)
        {
            router.PushFixture(new JsonObject
            {
                ["version"] = "1.0",
                ["deleteSurface"] = new JsonObject { ["surfaceId"] = surface.Id },
            }.ToJsonString());
            Check(current == null && panel.Children.Count == 0, surface.Id + ": delete detaches the view");
        }

        // tree_hierarchy_declared_order, shared obligation ordered-child-slots. The
        // pinned Button action is intentionally not dispatched: that is a Button and
        // session obligation, not a Row behavior.
        var order = await MountAsync("order");
        Check(errors.Count == 0, "order: unexpected " + string.Join(',', errors));
        var column = (StackPanel)order.Tree!.View;
        Check(column.Orientation == Orientation.Vertical && column.Children.Count == 2, "order: two declared slots");
        Check(((Border)column.Children[0]).Child is TextBlock { Text: "Welcome to A2UI" }, "order: card holds title");
        var row = (Grid)column.Children[1];
        Check(row.Children.Count == 2 && row.Children[0] is Button { Content: TextBlock { Text: "Get Started" } } &&
            row.Children[1] is TextBlock { Text: "Learn More" }, "order: row keeps declared order");
        Console.WriteLine("ROW PASS order: expected Column>[Card>Text, Row>[Button>Text, Text]]; observed the same order; native=" + row.GetType().Name);
        await UnmountAsync(order);

        // Default justify=start packs left and never contributes spacing of its own.
        var js = await MountAsync("justify_start");
        var start = (Grid)js.Tree!.View;
        start.Width = ViewWidth;
        start.Height = ViewHeight;
        panel.UpdateLayout();
        Check(start.ColumnDefinitions.Select(d => d.Width.GridUnitType).SequenceEqual(
            [GridUnitType.Auto, GridUnitType.Auto, GridUnitType.Auto]), "start units");
        Check(Widths(start) < ViewWidth - 20, "start packs left");
        Check(AutomationProperties.GetName(start) == "Row surface", "row automation name");
        Console.WriteLine("ROW AUTOMATION: Row surface on " + start.GetType().Name);
        await UnmountAsync(js);

        // The distinguishing before/after change at one fixed viewport: justify=stretch
        // fills the main axis in equal shares, then spaceBetween packs the run with
        // equal gaps. Both states use star columns so the capture spans the viewport.
        var cap = await MountAsync("capture");
        Check(errors.Count == 0, "capture: unexpected " + string.Join(',', errors));
        var fill = (Grid)cap.Tree!.View;
        fill.Width = ViewWidth;
        fill.Height = ViewHeight;
        panel.UpdateLayout();
        Check(fill.ColumnDefinitions.Select(d => d.Width.GridUnitType).SequenceEqual(
            [GridUnitType.Star, GridUnitType.Star, GridUnitType.Star]), "stretch fills");
        await CaptureAsync(fill, "before");

        PushScenario("capture_spaceBetween");
        var spread = (Grid)cap.Tree!.View;
        Check(!ReferenceEquals(spread, fill), "justify update remounts");
        spread.Width = ViewWidth;
        spread.Height = ViewHeight;
        panel.UpdateLayout();
        Check(spread.ColumnDefinitions.Select(d => d.Width.GridUnitType).SequenceEqual(
            [GridUnitType.Auto, GridUnitType.Star, GridUnitType.Auto, GridUnitType.Star, GridUnitType.Auto]), "spaceBetween units");
        var gap = spread.ColumnDefinitions[1].ActualWidth;
        Check(Math.Abs(spread.ColumnDefinitions[3].ActualWidth - gap) <= 1.5, "spaceBetween gaps equal");
        Check(Math.Abs(Widths(spread) - ViewWidth) <= 2, "spaceBetween fills width");
        await CaptureAsync(spread, "after");
        spread.Width = 480;
        panel.UpdateLayout();
        Check(spread.ColumnDefinitions[1].ActualWidth > gap + 10, "spaceBetween widens at 480");
        await UnmountAsync(cap);

        foreach (var (scenario, units, check) in new (string, GridUnitType[], Action<Grid, double>)[]
        {
            ("justify_center",
                [GridUnitType.Star, GridUnitType.Auto, GridUnitType.Auto, GridUnitType.Auto, GridUnitType.Star],
                (grid, width) => Check(Math.Abs(grid.ColumnDefinitions[0].ActualWidth - grid.ColumnDefinitions[4].ActualWidth) <= 1.5 &&
                    Math.Abs(Widths(grid) - width) <= 2, "center margins equal")),
            ("justify_end",
                [GridUnitType.Star, GridUnitType.Auto, GridUnitType.Auto, GridUnitType.Auto],
                (grid, width) => Check(grid.ColumnDefinitions[0].ActualWidth > 40 &&
                    Math.Abs(Widths(grid) - width) <= 2, "end packs right")),
            ("justify_spaceAround",
                [GridUnitType.Star, GridUnitType.Auto, GridUnitType.Star, GridUnitType.Auto, GridUnitType.Star, GridUnitType.Auto, GridUnitType.Star],
                (grid, width) => Check(grid.ColumnDefinitions[0].Width.Value == 0.5 && grid.ColumnDefinitions[6].Width.Value == 0.5 &&
                    Math.Abs(grid.ColumnDefinitions[0].ActualWidth * 2 - grid.ColumnDefinitions[2].ActualWidth) <= 2 &&
                    Math.Abs(grid.ColumnDefinitions[0].ActualWidth * 2 - grid.ColumnDefinitions[4].ActualWidth) <= 2 &&
                    Math.Abs(Widths(grid) - width) <= 2, "spaceAround half edges")),
            ("justify_spaceEvenly",
                [GridUnitType.Star, GridUnitType.Auto, GridUnitType.Star, GridUnitType.Auto, GridUnitType.Star, GridUnitType.Auto, GridUnitType.Star],
                (grid, width) => Check(new[] { 0, 2, 4, 6 }.All(i => Math.Abs(grid.ColumnDefinitions[i].ActualWidth - grid.ColumnDefinitions[0].ActualWidth) <= 1.5) &&
                    Math.Abs(Widths(grid) - width) <= 2, "spaceEvenly equal gaps")),
            ("justify_stretch",
                [GridUnitType.Star, GridUnitType.Star, GridUnitType.Star],
                (grid, width) => Check(grid.ColumnDefinitions.All(d => Math.Abs(d.ActualWidth - width / 3) <= 1.5), "stretch equal shares")),
        })
        {
            var surface = await MountAsync(scenario);
            Check(errors.Count == 0, scenario + ": unexpected " + string.Join(',', errors));
            var grid = (Grid)surface.Tree!.View;
            grid.Width = ViewWidth;
            panel.UpdateLayout();
            Check(grid.ColumnDefinitions.Select(d => d.Width.GridUnitType).SequenceEqual(units),
                scenario + " units: observed " + string.Join(',', grid.ColumnDefinitions.Select(d => d.Width.GridUnitType)));
            check(grid, ViewWidth);
            grid.Width = 480;
            panel.UpdateLayout();
            check(grid, 480);
            await UnmountAsync(surface);
        }
        Console.WriteLine("ROW PASS justify: start, center, end, spaceBetween, spaceAround, spaceEvenly, stretch at 360 and 480");

        foreach (var scenario in new[] { "align_start", "align_center", "align_end", "align_stretch" })
        {
            var surface = await MountAsync(scenario);
            Check(errors.Count == 0, scenario + ": unexpected " + string.Join(',', errors));
            var grid = (Grid)surface.Tree!.View;
            grid.Height = ViewHeight;
            var tall = (TextBlock)grid.Children[0];
            var shortText = (TextBlock)grid.Children[1];
            panel.UpdateLayout();
            double tallHeight = tall.ActualHeight;
            double shortHeight = shortText.ActualHeight;
            Check(tallHeight > shortHeight && shortHeight > 0, scenario + ": fixture heights differ");
            double yTall = OffsetY(tall, grid);
            double yShort = OffsetY(shortText, grid);
            switch (scenario)
            {
                case "align_start":
                    Check(Math.Abs(yTall) <= 1 && Math.Abs(yShort) <= 1, scenario + ": top aligned");
                    break;
                case "align_center":
                    Check(Math.Abs(yTall - (ViewHeight - tallHeight) / 2) <= 2 &&
                        Math.Abs(yShort - (ViewHeight - shortHeight) / 2) <= 2, scenario + ": centered");
                    break;
                case "align_end":
                    Check(Math.Abs(yTall - (ViewHeight - tallHeight)) <= 2 &&
                        Math.Abs(yShort - (ViewHeight - shortHeight)) <= 2, scenario + ": bottom aligned");
                    break;
                default:
                    Console.WriteLine("ROW ALIGN stretch: heights=" + tallHeight + "/" + shortHeight +
                        " valign=" + tall.VerticalAlignment + "/" + shortText.VerticalAlignment);
                    Check(tall.VerticalAlignment == VerticalAlignment.Stretch &&
                        shortText.VerticalAlignment == VerticalAlignment.Stretch, "stretch applies fill");
                    break;
            }
            await UnmountAsync(surface);
        }
        Console.WriteLine("ROW PASS align: start, center, end, stretch at height 120");

        var weights = await MountAsync("weights");
        Check(errors.Count == 0, "weights: unexpected " + string.Join(',', errors));
        var wgrid = (Grid)weights.Tree!.View;
        Check(wgrid.ColumnDefinitions.Select(d => d.Width.GridUnitType).SequenceEqual(
            [GridUnitType.Star, GridUnitType.Star, GridUnitType.Auto]), "weights units");
        wgrid.Width = 240;
        panel.UpdateLayout();
        double a = wgrid.ColumnDefinitions[0].ActualWidth;
        double b = wgrid.ColumnDefinitions[1].ActualWidth;
        double nat = wgrid.ColumnDefinitions[2].ActualWidth;
        Check(Math.Abs(b - 3 * a) <= 3 && nat > 0 && Math.Abs(a + b + nat - 240) <= 2, "weights 240");
        wgrid.Width = 360;
        panel.UpdateLayout();
        Check(wgrid.ColumnDefinitions[0].ActualWidth > a &&
            Math.Abs(wgrid.ColumnDefinitions[1].ActualWidth - 3 * wgrid.ColumnDefinitions[0].ActualWidth) <= 3 &&
            Math.Abs(wgrid.ColumnDefinitions[2].ActualWidth - nat) <= 1 &&
            Math.Abs(Widths(wgrid) - 360) <= 2, "weights 360");
        await UnmountAsync(weights);
        Console.WriteLine("ROW PASS weights: 1:3 star split after natural sizing at 240 and 360");

        var late = await MountAsync("late");
        Check(errors.Count == 0, "late: unexpected " + string.Join(',', errors));
        var lgrid = (Grid)late.Tree!.View;
        Check(lgrid.Children.Count == 2 && lgrid.Children[0] is Border { Child: null } &&
            lgrid.Children[1] is TextBlock { Text: "Keep" }, "late placeholder holds position");
        var placeholder = lgrid.Children[0];
        PushScenario("late_fill");
        Check(ReferenceEquals(late.Tree!.View, lgrid), "late fill keeps the tree");
        Check(ReferenceEquals(lgrid.Children[0], placeholder) && ((Border)placeholder).Child is TextBlock { Text: "Late" },
            "late fill keeps the slot");
        Check(lgrid.ColumnDefinitions[0].Width.GridUnitType == GridUnitType.Star, "late weight becomes a star");
        lgrid.Width = ViewWidth;
        panel.UpdateLayout();
        Check(lgrid.ColumnDefinitions[0].ActualWidth > 100 && Math.Abs(Widths(lgrid) - ViewWidth) <= 2, "late star share");
        await UnmountAsync(late);
        Console.WriteLine("ROW PASS late slot: placeholder replaced in place, weight applied");

        var template = await MountAsync("template");
        Check(errors.Count == 0, "template: unexpected " + string.Join(',', errors));
        var tgrid = (Grid)template.Tree!.View;
        var data = template.Data;
        Check(Texts(tgrid).SequenceEqual(["One", "Two"]), "template initial occurrences");
        Check(data.Write("/items", JsonNode.Parse("""[{"name":"One"},{"name":"Two"},{"name":"Three"}]""")), "template grow");
        Check(Texts(tgrid).SequenceEqual(["One", "Two", "Three"]), "template grew in order");
        Check(data.Write("/items", JsonNode.Parse("""[{"name":"One"},{"name":"Two"}]""")), "template shrink");
        Check(Texts(tgrid).SequenceEqual(["One", "Two"]), "template shrank in order");
        Console.WriteLine("ROW MODEL: template expected [One,Two] -> [One,Two,Three] -> [One,Two]; observed the same");
        await UnmountAsync(template);
        Check(data.SubscriptionCount == 0, "template subscriptions released");

        var bad = await MountAsync("invalid");
        Check(bad.Tree == null && errors.SequenceEqual(["VALIDATION_FAILED", "VALIDATION_FAILED", "VALIDATION_FAILED"]),
            "invalid rows never mount");
        errors.Clear();
        await UnmountAsync(bad);

        Check(Row.Factory.Validate(JsonNode.Parse("""{"component":"Row","children":["a"]}""")!.AsObject()), "grammar static");
        Check(Row.Factory.Validate(JsonNode.Parse("""{"component":"Row","children":{"componentId":"c","path":"/l"}}""")!.AsObject()), "grammar template");
        Check(!Row.Factory.Validate(JsonNode.Parse("""{"component":"Row"}""")!.AsObject()), "grammar missing children");
        Check(!Row.Factory.Validate(JsonNode.Parse("""{"component":"Row","children":42}""")!.AsObject()), "grammar array kind");
        Check(!Row.Factory.Validate(JsonNode.Parse("""{"component":"Row","children":["a",5]}""")!.AsObject()), "grammar id kind");
        Check(!Row.Factory.Validate(JsonNode.Parse("""{"component":"Row","children":{"componentId":"c"}}""")!.AsObject()), "grammar template path");
        Check(!Row.Factory.Validate(JsonNode.Parse("""{"component":"Row","children":{"componentId":"c","path":"/l","extra":1}}""")!.AsObject()), "grammar template extra");
        Check(!Row.Factory.Validate(JsonNode.Parse("""{"component":"Row","children":["a"],"justify":"sideways"}""")!.AsObject()), "grammar justify");
        Check(!Row.Factory.Validate(JsonNode.Parse("""{"component":"Row","children":["a"],"align":"middle"}""")!.AsObject()), "grammar align");

        Check(panel.Children.Count == 0 && errors.Count == 0, "teardown");
        Console.WriteLine("ROW EVENTS: Row is layout-only; it emits no actions and writes no model");
        Console.WriteLine("ROW TEARDOWN: views=0 errors=0 subscriptions=0");
    }

    private static double Widths(Grid grid) => grid.ColumnDefinitions.Sum(d => d.ActualWidth);

    private static double OffsetY(FrameworkElement element, FrameworkElement anchor) =>
        element.TransformToVisual(anchor).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;

    private static string[] Texts(Grid grid) => grid.Children.Select(child => child switch
    {
        TextBlock text => text.Text,
        Border { Child: TextBlock text } => text.Text,
        _ => "",
    }).ToArray();

    private static async Task CaptureAsync(FrameworkElement element, string name)
    {
        if (Environment.GetEnvironmentVariable("A2UI_TEST_IMAGES") is not { Length: > 0 } directory) return;
        Console.WriteLine("ROW CAPTURE " + name + ": viewport=" + element.ActualWidth + "x" + element.ActualHeight);
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        Check(bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0, "capture " + name);
        using var stream = File.Create(Path.Combine(directory, name + ".png")).AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
        await encoder.FlushAsync();
        Console.WriteLine("ROW CAPTURE: " + name + ".png " + bitmap.PixelWidth + "x" + bitmap.PixelHeight);
    }

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }
}