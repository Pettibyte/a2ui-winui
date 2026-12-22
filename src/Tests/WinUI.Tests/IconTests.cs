// Isolated Icon card proof. Run with A2UI_CARD=Icon through the Phase 2 wrapper only.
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

internal static class IconTests
{
    [CardTest("Icon")]
    internal static async Task RunAsync(StackPanel panel)
    {
        var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Icon", "cases.json")))!;
        using var router = CardHarness.Create(panel, "Icon", IconAdapter.Factory,
            new Dictionary<string, ComponentFactory> { ["Column"] = ColumnSubstitute() });
        var surfaces = new Dictionary<string, VersionedSurface>();
        router.VersionedCreated += surface => { surfaces.Add(surface.Id, surface); panel.Children.Add(surface.Root); };
        router.SurfaceDeleted += (_, id) => { if (surfaces.Remove(id, out var surface)) panel.Children.Remove(surface.Root); };
        var errors = new List<string>();
        router.VersionedError += errors.Add;

        // Pinned accessibility case: a hidden root removes the icon subtree from assistive tech.
        Push(router, fixture["hiddenSubtree"]!["messages"]!);
        var a11y = surfaces["a11y_surface"];
        var a11yIcon = Icon(a11y);
        Check(AutomationProperties.GetAccessibilityView(((Border)a11y.Root).Child) == AccessibilityView.Raw, "hidden root");
        Expect(fixture, a11yIcon, "star");
        Check(AutomationProperties.GetAccessibilityView(a11yIcon) == AccessibilityView.Raw && AutomationProperties.GetName(a11yIcon) == "",
            "unlabeled icon is not announced");
        Console.WriteLine($"PASS: {fixture["hiddenSubtree"]!["case"]} root=Raw icon={Code(a11yIcon)} name=''");
        Console.WriteLine($"ENV: theme={panel.ActualTheme} scale={panel.XamlRoot?.RasterizationScale} native={a11yIcon.GetType().Name} interaction=none");
        Teardown(router, a11y);

        // Pinned adapter case, isolated to its Icon child: a literal name resolves and ignores unrelated edits.
        Push(router, fixture["mediaIcon"]!["messages"]!);
        var media = surfaces["adapter_surface"];
        var mediaIcon = Icon(media);
        Expect(fixture, mediaIcon, "check");
        router.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"adapter_surface","path":"/media/imageUrl","value":"https://example.com/banner-v2.png"}}""");
        Expect(fixture, mediaIcon, "check");
        Check(ReferenceEquals(mediaIcon, Icon(media)), "same native instance");
        Console.WriteLine($"PASS: {fixture["mediaIcon"]!["case"]} icon=check unchanged after unrelated model edit");
        Teardown(router, media);

        // Bound glyph changes, safe unknown fallback and visible before/after proof.
        Push(router, fixture["boundGlyph"]!["messages"]!);
        var glyph = surfaces["glyph"];
        var icon = Icon(glyph);
        Expect(fixture, icon, "fallback");
        // Fixed capture viewport on the mounted icon so before/after differ only in glyph.
        icon.Width = icon.Height = 96;
        await CaptureAsync(icon, "glyph-before");
        var bound = icon;
        foreach (var name in fixture["updates"]!.AsArray())
        {
            var expected = name!.GetValue<string>();
            router.PushFixture(Update("glyph", expected));
            Expect(fixture, Icon(glyph), expected);
            Check(ReferenceEquals(bound, Icon(glyph)), "model update reuses the native instance");
            Console.WriteLine($"OBSERVED: /icon={expected} glyph={Code(Icon(glyph))} events=none");
        }
        await CaptureAsync(icon, "glyph-after");
        router.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"glyph","path":"/icon","value":{"svgPath":"M0 0H16L8 16Z"}}}""");
        Check(Descendants<PathIcon>(glyph.Root).Single().Data is PathGeometry, "bound object switches to geometry");
        router.PushFixture(Update("glyph", "check"));
        Check(ReferenceEquals(icon, Icon(glyph)), "return to the same FontIcon");
        Expect(fixture, icon, "check");
        router.PushFixture(Update("glyph", "notAnIconName"));
        Expect(fixture, Icon(glyph), "fallback");
        router.PushFixture(Update("glyph", "   "));
        Expect(fixture, Icon(glyph), "fallback");
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"glyph","components":[{"id":"glyph_icon","component":"Icon","name":{"svgPath":"M0 0 L8 8 Z"}}]}}""");
        Expect(fixture, Icon(glyph), "fallback");
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"glyph","components":[{"id":"glyph_icon","component":"Icon","name":{"svgPath":"M0 0H16L8 16Z"}}]}}""");
        Check(Descendants<PathIcon>(glyph.Root).Count() == 1, "literal triangle must render a PathIcon");
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"glyph","components":[{"id":"glyph_icon","component":"Icon","name":{"svgPath":{"@path":"/icon"}},"@accessibility":{"label":"Direction"}}]}}""");
        var host = (Border)glyph.Tree!.Children.Single().View;
        host.Width = host.Height = 96;
        foreach (var invalid in new[] { "", "<svg/>", "M0 0\" onclick=\"x", "M0 0 L", "M0 0 C5", "M0 0L1e300 3Z",
                     "M0 0H16L8 16Z" + new string(' ', 65536), "M0 0" + string.Concat(Enumerable.Repeat("L1 2", 5000)) })
        {
            Check(glyph.Data.Write("/icon", invalid), "invalid path update");
            Expect(fixture, Icon(glyph), "fallback");
        }
        router.PushFixture(Update("glyph", "M0 0A8 8 0 0 0 16 0Z"));
        Check(host.Child is PathIcon { Data: PathGeometry }, "native arc after invalid inputs");
        router.PushFixture(Update("glyph", "M0 0H16L8 16Z"));
        var triangle = Descendants<PathIcon>(host).Single();
        Check(FrameworkElementAutomationPeer.CreatePeerForElement(host).GetName() == "Direction" &&
            AutomationProperties.GetAccessibilityView(triangle) == AccessibilityView.Raw, "one accessible vector label");
        await CaptureAsync(host, "before");
        router.PushFixture(Update("glyph", "M0 8L8 0 16 8 8 16Z"));
        Check(!ReferenceEquals(triangle, Descendants<PathIcon>(host).Single()), "reactive diamond replaces triangle");
        await CaptureAsync(host, "after");
        Console.WriteLine($"ICON: native=PathIcon name={AutomationProperties.GetName(host)} theme={host.ActualTheme} scale={host.XamlRoot.RasterizationScale} expected triangle to diamond, observed geometry replaced; events=none");
        Teardown(router, glyph);

        // Reactive accessibility: bound label and hidden stay live on the mounted icon.
        Push(router, fixture["labeledIcon"]!["messages"]!);
        var labeled = surfaces["labeled"];
        var labelIcon = Icon(labeled);
        Check(AutomationProperties.GetAccessibilityView(labelIcon) == AccessibilityView.Content, "labeled icon is announced");
        Check(FrameworkElementAutomationPeer.CreatePeerForElement(labelIcon).GetName() == "Status", "UIA name from binding");
        router.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"labeled","path":"/label","value":"Alert"}}""");
        Check(FrameworkElementAutomationPeer.CreatePeerForElement(labelIcon).GetName() == "Alert", "reactive name");
        router.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"labeled","path":"/hide","value":true}}""");
        Check(AutomationProperties.GetAccessibilityView(labelIcon) == AccessibilityView.Raw, "reactive hidden");
        router.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"labeled","path":"/hide","value":false}}""");
        Check(AutomationProperties.GetAccessibilityView(labelIcon) == AccessibilityView.Content, "hidden restored");
        Console.WriteLine("PASS: reactive accessibility label and hidden");
        Teardown(router, labeled);

        // Factory contract and single registration for the subject.
        var valid = JsonNode.Parse("""{"component":"Icon","name":"check"}""")!.AsObject();
        Check(IconAdapter.Factory.Validate(valid), "valid definition");
        Check(!IconAdapter.Factory.Validate(JsonNode.Parse("""{"component":"Icon"}""")!.AsObject()), "missing name rejected");
        Check(!IconAdapter.Factory.Validate(JsonNode.Parse("""{"component":"Text","name":"check"}""")!.AsObject()), "wrong component rejected");
        Check(!IconAdapter.Factory.Children(valid).Any(), "Icon declares no children");
        Check(router.Catalog!.Resolve(valid, CardHarness.FixtureId) == IconAdapter.Factory, "registered factory");

        Check(errors.Count == 0 && panel.Children.Count == 0, "unexpected errors or remaining views");
        Console.WriteLine($"TEARDOWN: surfaces=0 views=0 subscriptions=0 errors=0 total={surfaces.Count}");
    }

    // Test-only named sibling for the pinned Column shape; the subject stays the real Icon factory.
    private static ComponentFactory ColumnSubstitute() => new(
        definition => definition["children"] is JsonArray,
        definition => definition["children"]!.AsArray().Select(child => child!.GetValue<string>()).ToArray(),
        (_, mount) =>
        {
            var column = new StackPanel { Orientation = Orientation.Vertical };
            foreach (var child in mount.Children) column.Children.Add(child.View);
            return column;
        });

    private static void Push(A2UIRouter router, JsonNode messages)
    {
        foreach (var message in messages!.AsArray()) router.PushFixture(message!.GetValue<string>());
    }

    private static string Update(string surface, string value) =>
        "{\"version\":\"1.0\",\"updateDataModel\":{\"surfaceId\":\"" + surface + "\",\"path\":\"/icon\",\"value\":" +
        JsonValue.Create(value)!.ToJsonString() + "}}";

    private static void Teardown(A2UIRouter router, VersionedSurface surface)
    {
        router.Push("{\"version\":\"1.0\",\"deleteSurface\":{\"surfaceId\":\"" + surface.Id + "\"}}");
        Check(surface.Data.SubscriptionCount == 0 && ((Border)surface.Root).Child == null, surface.Id + " cleanup");
        Console.WriteLine($"TEARDOWN: {surface.Id} subscriptions=0 views=0");
    }

    private static FontIcon Icon(VersionedSurface surface) => Descendants<FontIcon>(surface.Root).Single();

    private static IEnumerable<T> Descendants<T>(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Expect(JsonNode fixture, FontIcon icon, string name)
    {
        var expected = fixture["glyphs"]![name]!.GetValue<string>();
        Check(Code(icon) == expected, $"{name} expected {expected} observed {Code(icon)}");
    }

    private static string Code(FontIcon icon) =>
        icon.Glyph.Length == 1 ? ((int)icon.Glyph[0]).ToString("X4") : icon.Glyph;

    private static async Task CaptureAsync(FrameworkElement view, string name)
    {
        if (Environment.GetEnvironmentVariable("A2UI_TEST_IMAGES") is not { Length: > 0 } directory) return;
        view.UpdateLayout();
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(view);
        Check(bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0, "capture size");
        using var stream = File.Create(Path.Combine(directory, name + ".png")).AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
        await encoder.FlushAsync();
        Console.WriteLine($"IMAGE: {name}.png {bitmap.PixelWidth}x{bitmap.PixelHeight}");
    }

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }
}