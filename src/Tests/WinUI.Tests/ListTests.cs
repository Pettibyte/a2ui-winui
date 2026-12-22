// Isolated Phase 2 List card proof. Run only through A2UI_CARD=List. The subject is the real
// List factory; production Text renders rows. Named test substitutes Field and Column exercise
// scoped edits inside a List occurrence. Expected values come from Fixtures/List/card.json.
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using A2UI.WinUI.Rendering.Renderers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Display;
using Windows.Graphics.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;

internal static class ListTests
{
    private const double ViewportWidth = 360;
    private const double ViewportHeight = 260;

    [CardTest("List")]
    internal static async Task RunAsync(StackPanel panel)
    {
        var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "List", "card.json")))!;
        Check(fixture["case"]!.GetValue<string>() == "dynamic_repeater_list_insert_delete_reorder_and_index", "fixture identity");
        var catalogId = fixture["catalogId"]!.GetValue<string>();
        using var router = CardHarness.Create(panel, "List", List.Factory, new Dictionary<string, ComponentFactory>());
        Console.WriteLine("CARD HOST: subject=List substitutes=Field,Column in factory catalog 'test'");
        var errors = new List<string>();
        router.VersionedError += errors.Add;
        VersionedSurface? current = null;
        router.VersionedCreated += surface => { current = surface; panel.Children.Add(surface.Root); };
        router.SurfaceDeleted += (_, id) =>
        {
            if (current?.Id == id) { panel.Children.Remove(current.Root); current = null; }
        };

        // Phase 1: the pinned repeater scenario. Rows are production Text bound through the real
        // catalogless @index() and formatString. Insert, reorder and delete must keep the
        // surviving row's native instance.
        var repeater = fixture["repeater"]!;
        var surfaceId = repeater["surfaceId"]!.GetValue<string>();
        router.PushFixture(Create(surfaceId, catalogId, repeater["dataModel"], repeater["components"]!));
        var surface = current ?? throw new InvalidOperationException("List surface missing");
        var list = (ScrollViewer)surface.Tree!.View;
        Check(list.Content is StackPanel { Orientation: Orientation.Vertical } &&
            list.VerticalScrollMode == ScrollMode.Auto && list.HorizontalScrollMode == ScrollMode.Disabled,
            "vertical scroll host");
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(list);
        Console.WriteLine($"NATIVE: type={list.GetType().FullName} automationClass={peer.GetClassName()} automationName='{peer.GetName()}'");
        list.Width = ViewportWidth;
        list.Height = ViewportHeight;
        var rows = Realized<TextBlock>(list);
        Check(rows.Select(row => row.Text).SequenceEqual(Texts(repeater["initialRows"]!)), "initial rows");
        await CaptureAsync(list, "before");
        LogEnvironment(panel);
        var firstRow = rows[0];
        var captured = false;
        foreach (var step in repeater["steps"]!.AsArray())
        {
            var path = step!["path"]!.GetValue<string>();
            router.PushFixture(Update(surfaceId, path, step["value"]!));
            var observed = surface.Data.Read(path);
            Check(JsonNode.DeepEquals(observed, step["value"]), "model " + path);
            Console.WriteLine($"MODEL: {surfaceId} {path} expected={step["value"]!.ToJsonString()} observed={observed!.ToJsonString()}");
            var next = Realized<TextBlock>(list);
            var observedRows = next.Select(row => row.Text).ToArray();
            Check(observedRows.SequenceEqual(Texts(step["expectRows"]!)),
                "rows " + path + " observed=[" + string.Join(", ", observedRows) + "]");
            Check(ReferenceEquals(next[0], firstRow), "surviving row keeps its view");
            firstRow = next[0];
            if (!captured) { await CaptureAsync(list, "after"); captured = true; }
        }
        list.Width = double.NaN;
        list.Height = double.NaN;
        var mounted = surface.Data.SubscriptionCount;
        Check(mounted > 0, "live subscriptions while mounted");
        router.PushFixture(Delete(surfaceId));
        Check(current == null && panel.Children.Count == 0 && surface.Data.SubscriptionCount == 0, "delete teardown");
        Check(!surface.Data.Write("/items", new JsonArray()), "stale write after delete");
        Console.WriteLine($"TEARDOWN: subscriptions {mounted} -> {surface.Data.SubscriptionCount}, panel empty, stale write refused");

        // Phase 2: relative edit inside a List occurrence. Field and Column are named test
        // substitutes in a factory-only catalog; the mirror stays production Text.
        var edit = fixture["edit"]!;
        var fields = new List<MountedComponent>();
        var edits = 0;
        router.Catalog!.Register("test", "Field", new ComponentFactory(_ => true, _ => [], (def, owner) =>
        {
            fields.Add(owner);
            var box = new TextBox();
            var guard = new InputGuard();
            void Changed(TextBox sender, TextBoxTextChangingEventArgs args)
            {
                if (guard.Applying) return;
                edits++;
                Check(owner.WriteProperty("value", sender.Text), "scoped write");
            }
            box.TextChanging += Changed;
            owner.Own(new RendererCleanup(() => box.TextChanging -= Changed));
            owner.BindProperty("value", def["value"], value => guard.Apply(() => box.Text = MountedComponent.Display(value)));
            return box;
        }, AllowedParents: new HashSet<string> { "Column" }));
        router.Catalog.Register("test", "Column", SlotTests.Repeater);
        var editId = edit["surfaceId"]!.GetValue<string>();
        router.PushFixture(Create(editId, "test", edit["dataModel"], edit["components"]!));
        var editSurface = current ?? throw new InvalidOperationException("edit surface missing");
        var editList = (ScrollViewer)editSurface.Tree!.View;
        var boxes = Realized<TextBox>(editList);
        // The mount tree is authoritative for occurrences. A visual-tree TextBlock walk also
        // picks up internals inside the Field TextBox template, so it cannot count mirrors.
        var mirrors = editSurface.Tree!.Children
            .Select(row => (TextBlock)row.Children.Single(child => child.DefinitionId == "mirror").View)
            .ToArray();
        Check(fields.Count == 2 && boxes.Count == 2 && mirrors.Length == 2 && boxes[0] != boxes[1],
            $"two scoped occurrences fields={fields.Count} boxes={boxes.Count} mirrors={mirrors.Length} mounts={editSurface.Tree!.Children.Count}");
        Check(boxes[0].Text == "Ada" && boxes[1].Text == "Lin" && mirrors[0].Text == "Ada" && mirrors[1].Text == "Lin",
            "relative reads in item scope");
        Console.WriteLine("INTERACTION: Field.Text 'Ada' -> 'Sam' through TextChanging");
        boxes[0].Text = "Sam";
        Check(editSurface.Data.Read("/rows/0/name")!.GetValue<string>() == "Sam", "relative edit writes item scope");
        Console.WriteLine($"MODEL: {editId} /rows/0/name expected=\"Sam\" observed={editSurface.Data.Read("/rows/0/name")!.ToJsonString()}");
        Check(mirrors[0].Text == "Sam" && mirrors[1].Text == "Lin" && boxes[1].Text == "Lin" && edits == 1,
            "one scoped edit without feedback");
        Check(editSurface.Data.Write("/rows/1/name", JsonValue.Create("Eve")), "model update");
        Check(mirrors[1].Text == "Eve" && boxes[1].Text == "Eve" && edits == 1, "model refresh sends no edit");
        Check(editSurface.Data.Write("/rows", JsonNode.Parse("""[{"name":"Eve"},{"name":"Ada"}]""")), "reorder");
        var reordered = Realized<TextBox>(editList);
        Check(reordered.Count == 2 && ReferenceEquals(reordered[0], boxes[0]) && reordered[0].Text == "Eve" &&
            reordered[1].Text == "Ada", "reorder keeps occurrence instances");
        Check(editSurface.Data.Write("/rows", JsonNode.Parse("""[{"name":"Eve"}]""")), "delete row");
        var remaining = Realized<TextBox>(editList);
        Check(remaining.Count == 1 && ReferenceEquals(remaining[0], boxes[0]), "surviving edit occurrence");
        Check(!fields[1].WriteProperty("value", JsonValue.Create("stale")), "detached occurrence cannot write");
        Check(fields[0].WriteProperty("value", JsonValue.Create("Sam")), "live occurrence writes");
        Check(editSurface.Data.Read("/rows/0/name")!.GetValue<string>() == "Sam", "write lands in item scope");
        var editSubscriptions = editSurface.Data.SubscriptionCount;
        router.PushFixture(Delete(editId));
        Check(current == null && panel.Children.Count == 0 && editSurface.Data.SubscriptionCount == 0, "edit delete teardown");
        Check(fields.All(field => !field.WriteProperty("value", JsonValue.Create("x"))), "disposed occurrences cannot write");
        Console.WriteLine($"TEARDOWN: edit subscriptions {editSubscriptions} -> {editSurface.Data.SubscriptionCount}, panel empty");

        // Phase 3: static children, both directions and cross-axis alignment.
        foreach (var entry in fixture["static"]!.AsArray())
        {
            var staticId = entry!["surfaceId"]!.GetValue<string>();
            router.PushFixture(Create(staticId, catalogId, null, entry["components"]!));
            var staticSurface = current ?? throw new InvalidOperationException("static surface missing");
            var staticList = (ScrollViewer)staticSurface.Tree!.View;
            var expect = Texts(entry["expect"]!);
            Check(((StackPanel)staticList.Content).Orientation.ToString() == expect[0], "orientation");
            Check(staticList.HorizontalScrollMode.ToString() == expect[1] &&
                staticList.VerticalScrollMode.ToString() == expect[2], "scroll modes");
            var alignment = expect[0] == "Horizontal"
                ? staticList.VerticalAlignment.ToString()
                : staticList.HorizontalAlignment.ToString();
            Check(alignment == expect[3], "cross-axis alignment");
            Check(Realized<TextBlock>(staticList).Select(text => text.Text).SequenceEqual(["A", "B"]), "static rows");
            router.PushFixture(Delete(staticId));
            Check(current == null && panel.Children.Count == 0 && staticSurface.Data.SubscriptionCount == 0, "static teardown");
        }

        router.ResetAll();
        Check(panel.Children.Count == 0 && errors.Count == 0, "clean close");
        Console.WriteLine("EVENTS: none expected or observed; List mounts no action surface");
        Console.WriteLine("PASS: List template, insert/reorder/delete identity, @index, relative edit, axes and teardown");
    }

    private static void LogEnvironment(StackPanel panel)
    {
        Console.WriteLine($"ENV: themeRequested={Application.Current.RequestedTheme} themeActual={panel.ActualTheme} scale={TryScale()}");
    }

    // DisplayInformation is the managed source, but it can throw in a bare test window.
    // GetDpiForSystem (read-only user32) is the fallback so the capture scale is still recorded.
    private static string TryScale()
    {
        try
        {
            return DisplayInformation.GetForCurrentView().RawPixelsPerViewPixel.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception error)
        {
            Console.WriteLine("SCALE: DisplayInformation.GetForCurrentView hresult=0x" + error.HResult.ToString("X8") + " " + error.Message);
        }
        try
        {
            uint dpi = GetDpiForSystem();
            if (dpi > 0) return (dpi / 96.0).ToString(System.Globalization.CultureInfo.InvariantCulture) + " (GetDpiForSystem)";
        }
        catch (Exception error) { Console.WriteLine("SCALE: GetDpiForSystem failed " + error.GetType().Name); }
        return "unavailable";
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    private static string Create(string surfaceId, string catalogId, JsonNode? dataModel, JsonNode components)
    {
        var body = new JsonObject
        {
            ["surfaceId"] = surfaceId,
            ["catalogId"] = catalogId,
            ["components"] = components.DeepClone(),
        };
        if (dataModel != null) body["dataModel"] = dataModel.DeepClone();
        return Wrap("createSurface", body);
    }

    private static string Update(string surfaceId, string path, JsonNode value) =>
        Wrap("updateDataModel", new JsonObject { ["surfaceId"] = surfaceId, ["path"] = path, ["value"] = value.DeepClone() });

    private static string Delete(string surfaceId) => Wrap("deleteSurface", new JsonObject { ["surfaceId"] = surfaceId });

    private static string Wrap(string operation, JsonObject body) =>
        new JsonObject { ["version"] = "1.0", [operation] = body }.ToJsonString();

    private static string[] Texts(JsonNode array) => array.AsArray().Select(item => item!.GetValue<string>()).ToArray();

    private static List<T> Realized<T>(DependencyObject root) where T : DependencyObject
    {
        ((FrameworkElement)root).UpdateLayout();
        var found = new List<T>();
        void Visit(DependencyObject node)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child is T match) found.Add(match);
                Visit(child);
            }
        }
        Visit(root);
        return found;
    }

    private static async Task CaptureAsync(FrameworkElement element, string name)
    {
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        Check(bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0, "render " + name);
        if (Environment.GetEnvironmentVariable("A2UI_TEST_IMAGES") is not { Length: > 0 } directory)
            throw new InvalidOperationException("A2UI_TEST_IMAGES missing; the card requires before/after captures.");
        var file = Path.Combine(directory, name + ".png");
        using var stream = File.Create(file).AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
        await encoder.FlushAsync();
        Console.WriteLine($"PROOF: {name} {bitmap.PixelWidth}x{bitmap.PixelHeight} -> {file}");
    }

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }
}
