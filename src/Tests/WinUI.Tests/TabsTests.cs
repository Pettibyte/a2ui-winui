// Tabs-local 1.0 proof for the Tabs control. Run with A2UI_CARD=Tabs on an isolated desktop.
// Reads the private fixture from AppContext.BaseDirectory, never from the checkout.
using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;

internal static class TabsTests
{
    // One fixed capture viewport, so before.png and after.png stay directly comparable.
    private const double ViewportWidth = 480;
    private const double ViewportHeight = 260;

    /// <summary>
    /// One isolated router per case, wired the way a host wires one: mount on create, detach on
    /// delete. Disclosure is consented for this synthetic in-process peer only, so an empty send
    /// list is real evidence instead of a denied envelope.
    /// </summary>
    private sealed class Session : IDisposable
    {
        private readonly Peer _peer = new();
        private readonly StackPanel _panel;
        private readonly string _catalog;
        internal List<JsonObject> Sent => _peer.Sent;
        internal A2UIRouter Router { get; }
        internal List<string> Codes { get; } = [];
        internal List<SurfaceFault> Faults { get; } = [];
        internal VersionedSurface? Surface { get; private set; }

        internal Session(StackPanel panel, string catalog, IReadOnlyDictionary<string, ComponentFactory> siblings)
        {
            _panel = panel;
            _catalog = catalog;
            Router = CardHarness.Create(panel, "Tabs", A2UI.WinUI.Rendering.Renderers.Tabs.Factory, siblings,
                new VersionOneHost { Peer = _peer, AllowDisclosure = (_, _) => true });
            Router.VersionedError += Codes.Add;
            Router.Rejected += Faults.Add;
            Router.VersionedCreated += surface => { Surface = surface; _panel.Children.Add(surface.Root); };
            Router.SurfaceDeleted += (_, id) =>
            {
                if (Surface?.Id == id) { _panel.Children.Remove(Surface.Root); Surface = null; }
            };
            Check(Router.Catalog!.Resolve(new JsonObject { ["component"] = "Tabs", ["tabs"] = new JsonArray(new JsonObject { ["title"] = "t", ["child"] = "c" }) }, CardHarness.FixtureId)
                == A2UI.WinUI.Rendering.Renderers.Tabs.Factory, "the subject factory is registered for this router only");
        }

        internal void Push(JsonNode step)
        {
            foreach (var message in step["messages"]!.AsArray())
            {
                // Every line carries exactly one operation and every surface names the pinned catalog.
                var line = message!.AsObject();
                var body = line.Single(pair => pair.Key != "version").Value!.AsObject();
                if (line.ContainsKey("createSurface"))
                    Check((string?)body["catalogId"] == _catalog, "the fixture names the pinned Basic catalog");
                Router.PushFixture(message.ToJsonString());
            }
            _panel.UpdateLayout();
        }

        public void Dispose() => Router.Dispose();
    }

    private sealed class Peer : IVersionOnePeer
    {
        internal List<JsonObject> Sent { get; } = [];
        public bool TrySend(JsonObject envelope, JsonObject? metadata) { Sent.Add(envelope); return true; }
    }

    [CardTest("Tabs")]
    internal static async Task RunAsync(StackPanel panel)
    {
        var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Tabs", "tabs_cases.json")))!;
        Check((string?)fixture["pinnedCase"] == "tabs_switch_content", "the fixture names the pinned case");
        var catalog = (string)fixture["catalogId"]!;
        var cases = fixture["cases"]!.AsObject();
        Check(cases.Count == 5 && (bool?)cases["tabs_switch_content"]!["upstream"] == true, "the fixture case set");
        await PinnedAsync(panel, cases["tabs_switch_content"]!, catalog);
        Titles(panel, cases["tabs_local_titles"]!, catalog);
        Fallback(panel, cases["tabs_local_fallback"]!, catalog);
        Removed(panel, cases["tabs_local_removed"]!, catalog);
        Rejected(panel, cases["tabs_local_rejected"]!, catalog);
        Check(panel.Children.Count == 0, "no view left mounted");
        Console.WriteLine("CARD EVIDENCE: adapter_conformance/tabs_switch_content contributes " +
            "ordered-child-slots and retain-inactive-state for the real Tabs. The whole mixed case stays a Phase 3 obligation.");
    }

    // The pinned case, observed as the Tabs adapter only: first child mounted, then switched.
    private static async Task PinnedAsync(StackPanel panel, JsonNode test, string catalog)
    {
        var steps = test["steps"]!.AsArray();
        Check(steps.Count == 2 && (string?)steps[1]!["op"] == "user_input", "the pinned case has a render step and a selection step");
        TabView tabs;
        TextBlock first;
        MountedComponent firstMount;
        Border host;
        using (var session = new Session(panel, catalog, new Dictionary<string, ComponentFactory>()))
        {
            var catalogOwner = session.Router.Catalog!;
            session.Push(steps[0]!);
            var mounted = session.Surface ?? throw new InvalidOperationException("the Tabs root did not mount");
            Check(session.Codes.Count == 0 && session.Faults.Count == 0 && session.Sent.Count == 0, "mounting the pinned Tabs reports no fault and sends nothing");
            var root = mounted.Tree!;
            host = (Border)mounted.Root;
            var pending = steps[0]!["expectViewTree"]!;
            Check(root.DefinitionId == (string?)pending["id"]! && (string?)pending["type"] == "Tabs", "the pinned root is the Tabs");
            tabs = root.View as TabView ?? throw new InvalidOperationException("Tabs must be a native TabView");
            Check(catalogOwner.Resolve(mounted.Definitions["root"], CardHarness.FixtureId)
                == A2UI.WinUI.Rendering.Renderers.Tabs.Factory, "the real Tabs factory mounted the subject");
            Check(!tabs.CanReorderTabs && !tabs.CanDragTabs && !tabs.IsAddTabButtonVisible, "the 0.8 TabView hardening is reused");
            // ordered-child-slots: the declared tab order drives the mounted slot order.
            Check(root.Children.Select(child => child.DefinitionId).SequenceEqual(["tab_one_text", "tab_two_text"]), "ordered child slots");
            // Pinned expectation: only the first tab's child is rendered initially.
            var expected = pending["children"]!.AsArray().Single()!;
            Check((string?)expected["id"] == "tab_one_text" && (string?)expected["text"] == "First tab content", "the fixture declares the first child");
            Check(tabs.SelectedIndex == 0 && tabs.TabItems.Count == 2, "the default selection is the first of two tabs");
            Check(Header(tabs, 0) == "First" && Header(tabs, 1) == "Second", "tab titles render from the wire");
            first = (TextBlock)((TabViewItem)tabs.TabItems[0]).Content;
            firstMount = root.Children[0];
            await RealizedAsync(tabs, first);
            Check(first.Text == (string?)expected["text"], "expected versus observed initial content text");
            Check(first.IsLoaded, "the selected child is realized on the first tab");
            Check(Descendants<TextBlock>(panel).Count(block => block.Text == "Second tab content") == 0, "the inactive child is not in the visual tree");
            tabs.Width = ViewportWidth;
            tabs.Height = ViewportHeight;
            panel.UpdateLayout();
            var before = await CaptureAsync(tabs, "before");
            Record(panel, tabs, "first tab selected", "none", before, mounted.Data.Read("/"), session.Sent.Count);

            // user_input on the pinned root selects tab index 1.
            var input = steps[1]!;
            Check((string?)input["targetNode"] == "root" && input["inputValue"]!.GetValue<int>() == 1, "the pinned interaction selects index 1");
            tabs.SelectedIndex = input["inputValue"]!.GetValue<int>();
            panel.UpdateLayout();
            var resolved = input["expectViewTree"]!;
            var arrived = resolved["children"]!.AsArray().Single()!;
            Check((string?)arrived["id"] == "tab_two_text" && (string?)arrived["type"] == "Text", "the fixture declares the switched child");
            var second = (TextBlock)((TabViewItem)tabs.TabItems[1]).Content;
            await RealizedAsync(tabs, second);
            Check(second.Text == (string?)arrived["text"], "expected versus observed switched content text");
            Check(second.IsLoaded && !first.IsLoaded, "expected versus observed switched content");
            Check(Descendants<TextBlock>(panel).Count(block => block.Text == "First tab content") == 0, "the previous child left the visual tree");
            Check(session.Codes.Count == 0 && session.Faults.Count == 0 && session.Sent.Count == 0, "selection raises no fault and sends no event");
            var after = await CaptureAsync(tabs, "after");
            Check(before.Width == after.Width && before.Height == after.Height, "both captures share one viewport");
            Record(panel, tabs, "second tab selected", "SelectedIndex 0 -> 1", after, mounted.Data.Read("/"), session.Sent.Count);

            // retain-inactive-state: switching back reuses the same content instances.
            tabs.SelectedIndex = 0;
            panel.UpdateLayout();
            await RealizedAsync(tabs, first);
            Check(ReferenceEquals(((TabViewItem)tabs.TabItems[0]).Content, first) && first.IsLoaded && first.Text == "First tab content",
                "the inactive tab's state is retained, not rebuilt");
            Check(session.Sent.Count == 0, "Tabs never emits an action");
        }
        Check(panel.Children.Count == 0, "teardown removes the surface root from the panel");
        Check(host.Child == null, "teardown clears the surface host");
        Check(!firstMount.Write("/stale", "ignored"), "teardown releases the mounted child");
        Console.WriteLine($"CARD PROOF teardown: views={panel.Children.Count} xamlRoot={(tabs.XamlRoot == null ? "detached" : "attached")} firstText='{first.Text}'");
    }

    // Tabs-local titles: bound titles update in place, and the TabView instance is never remounted.
    private static void Titles(StackPanel panel, JsonNode test, string catalog)
    {
        using var session = new Session(panel, catalog, new Dictionary<string, ComponentFactory>());
        var step = test["steps"]!.AsArray().Single()!;
        session.Push(step);
        var mounted = session.Surface ?? throw new InvalidOperationException("the titles Tabs did not mount");
        Check(session.Codes.Count == 0 && session.Faults.Count == 0 && session.Sent.Count == 0, "the titles render reports no fault and sends nothing");
        var root = mounted.Tree!;
        var tabs = (TabView)root.View;
        var expected = step["expectViewTree"]!;
        Check(root.DefinitionId == (string?)expected["id"] && tabs.TabItems.Count == 2, "the bound titles Tabs mounts two tabs");
        Check(string.Join('\u0001', Headers(tabs)) ==
            string.Join('\u0001', expected["headers"]!.AsArray().Select(h => (string?)h)), "expected versus observed bound headers");
        Check(((TextBlock)((TabViewItem)tabs.TabItems[0]).Content).Text == (string?)expected["children"]![0]!["text"], "the selected child renders its body");
        foreach (var edit in test["edits"]!.AsArray())
        {
            Check(mounted.Data.Write((string)edit!["path"]!, edit["value"]), "the model accepts the edit");
            Check(ReferenceEquals(mounted.Tree, root) && ReferenceEquals(((Border)mounted.Root).Child, tabs), "a title edit keeps the TabView instance");
            Check(string.Join('\u0001', Headers(tabs)) ==
                string.Join('\u0001', edit["expectHeaders"]!.AsArray().Select(h => (string?)h)), "expected versus observed updated headers");
            Check(session.Sent.Count == 0, "a title edit raises no outbound event");
            Console.WriteLine($"TABS EDIT {edit["path"]}: expected headers=[{string.Join(", ", edit["expectHeaders"]!.AsArray().Select(h => (string?)h))}] " +
                $"observed [{string.Join(", ", Headers(tabs))}] revision={mounted.Data.Revision}");
        }
        Record(panel, tabs, "bound titles", "none", null, mounted.Data.Read("/"), session.Sent.Count);
    }

    // Tabs-local fallback: a title that resolves to null uses the localized library string.
    private static void Fallback(StackPanel panel, JsonNode test, string catalog)
    {
        var culture = CultureInfo.CurrentUICulture;
        TabView tabs;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo((string)test["culture"]!);
            using var session = new Session(panel, catalog, new Dictionary<string, ComponentFactory>());
            var step = test["steps"]!.AsArray().Single()!;
            session.Push(step);
            tabs = (TabView)(session.Surface ?? throw new InvalidOperationException("the fallback Tabs did not mount")).Tree!.View;
            Check(session.Codes.Count == 0 && session.Faults.Count == 0 && session.Sent.Count == 0, "a missing title is not a fault and sends nothing");
            Console.WriteLine($"TABS FALLBACK {culture.Name}->{test["culture"]}: expected header='{step["expectHeader"]}' observed='{Header(tabs, 0)}' type={((TabViewItem)tabs.TabItems[0]).Header?.GetType().Name ?? "null"} library='{RendererStrings.Get("A2UI_TabFallback")}'");
            Check(Header(tabs, 0) == (string?)step["expectHeader"], "expected versus observed fallback header");
            Record(panel, tabs, "fallback", "none", null, null, 0);
        }
        finally { CultureInfo.CurrentUICulture = culture; }
    }

    // Tabs-local removal: dropping a tab remounts and releases the removed child's view and subscriptions.
    private static void Removed(StackPanel panel, JsonNode test, string catalog)
    {
        using var session = new Session(panel, catalog, new Dictionary<string, ComponentFactory>());
        var steps = test["steps"]!.AsArray();
        session.Push(steps[0]!);
        var mounted = session.Surface ?? throw new InvalidOperationException("the removal Tabs did not mount");
        var root = mounted.Tree!;
        var expected = steps[0]!["expectViewTree"]!;
        Check(root.Children.Select(child => child.DefinitionId).SequenceEqual(expected["children"]!.AsArray().Select(child => (string?)child!["id"])),
            "both tabs mount their children in declared order");
        var removed = root.Children[0];
        var removedText = (TextBlock)removed.View;
        var oldTabs = (TabView)root.View;
        Check(removedText.Text == (string?)expected["children"]![0]!["text"] && mounted.Data.SubscriptionCount == 1,
            "the bound first child renders and holds one subscription");
        session.Push(steps[1]!);
        var released = steps[1]!["expect"]!;
        var fresh = session.Surface!.Tree!;
        var tabs = (TabView)fresh.View;
        Check(!ReferenceEquals(fresh, root) && (int?)released["tabCount"] == tabs.TabItems.Count &&
            Header(tabs, 0) == (string?)released["header"], "the removed slot is gone and the remaining tab renders");
        Check(fresh.Children.Single().DefinitionId == "second_text" && ReferenceEquals(((TabViewItem)tabs.TabItems[0]).Content, fresh.Children[0].View),
            "the remaining tab keeps its own child");
        Check(!ReferenceEquals(((Border)mounted.Root).Child, oldTabs) &&
            !removed.Write("/body", "stale") && mounted.Data.SubscriptionCount == 0 &&
            removedText.Text == "First body", "the removed child releases its view and subscriptions");
        Check(session.Codes.Count == 0 && session.Faults.Count == 0 && session.Sent.Count == 0, "the removal reports no fault and sends nothing");
        Record(panel, tabs, "removed slot released", "updateComponents drops one tab", null, mounted.Data.Read("/"), session.Sent.Count);
    }

    // Tabs-local validation: an empty tab list never mounts, and the same ID recovers with a valid Tabs.
    private static void Rejected(StackPanel panel, JsonNode test, string catalog)
    {
        using var session = new Session(panel, catalog, new Dictionary<string, ComponentFactory>());
        var steps = test["steps"]!.AsArray();
        session.Push(steps[0]!);
        var rejected = steps[0]!;
        Check(session.Surface == null && panel.Children.Count == 0 &&
            session.Codes.SequenceEqual(new[] { (string)rejected["expectError"]! }) &&
            session.Faults.Count == 1 && session.Faults[0].Code == (string)rejected["expectError"]!,
            "an empty tab list is rejected without mounting");
        Check(session.Sent.Count == 1 && (string?)session.Sent[0]!["error"]?["code"] == (string)rejected["expectError"]!,
            "the rejection is reported once to the consented peer");
        Console.WriteLine("TABS PROOF rejected: " + session.Sent[0]!.ToJsonString());
        session.Push(steps[1]!);
        var mounted = session.Surface ?? throw new InvalidOperationException("the rejected surface did not recover");
        var expected = steps[1]!["expectViewTree"]!;
        var recovered = (TabView)mounted.Tree!.View;
        var recoveredText = (TextBlock)((TabViewItem)recovered.TabItems.Single()).Content;
        Check(Header(recovered, 0) == "Recovered" && recoveredText.Text == (string?)expected["children"]![0]!["text"],
            "a later valid Tabs mounts on the same ID");
        Record(panel, recovered, "recovered", "none", null, null, session.Sent.Count);
        Console.WriteLine("PASS: tabs titles, fallback, removal release and validation recovery");
    }

    private static async Task<(int Width, int Height)> CaptureAsync(FrameworkElement element, string name)
    {
        element.UpdateLayout();
        Check(element.IsLoaded && element.XamlRoot != null, "the element must be mounted before capture " + name);
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        Check(bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0, "the capture produced pixels " + name);
        if (Environment.GetEnvironmentVariable("A2UI_TEST_IMAGES") is { Length: > 0 } directory)
        {
            var file = Path.Combine(directory, name + ".png");
            using var stream = File.Create(file).AsRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
            await encoder.FlushAsync();
            Console.WriteLine($"TABS IMAGE: {name} {bitmap.PixelWidth}x{bitmap.PixelHeight} {file}");
        }
        return (bitmap.PixelWidth, bitmap.PixelHeight);
    }

    private static void Record(StackPanel panel, TabView tabs, string state, string interaction,
        (int Width, int Height)? pixels, JsonNode? model, int sent)
    {
        var elements = Descendants<FrameworkElement>(tabs);
        string size = pixels is { } captured ? captured.Width + "x" + captured.Height : "not captured";
        string snapshot = model is null ? "not captured" : model.ToJsonString();
        string attached = tabs.XamlRoot == null ? "detached" : "attached";
        string native = tabs.GetType().FullName ?? "unknown";
        string automation = AutomationProperties.GetName(tabs) is { Length: > 0 } name ? name :
            FrameworkElementAutomationPeer.CreatePeerForElement(tabs).GetName() is { Length: > 0 } peer ? peer : "none";
        string headers = string.Join('|', Headers(tabs));
        string selected = tabs.SelectedIndex >= 0 && tabs.SelectedIndex < tabs.TabItems.Count
            ? ((TabViewItem)tabs.TabItems[tabs.SelectedIndex]).Header?.ToString() ?? "?" : "none";
        string children = string.Join(',', elements.Select(element => element.GetType().Name));
        Console.WriteLine($"TABS PROOF {state}: native={native} theme={panel.ActualTheme} scale={panel.XamlRoot?.RasterizationScale} " +
            $"viewport={tabs.ActualWidth}x{tabs.ActualHeight} pixels={size} automation='{automation}' headers=[{headers}] selected='{selected}' " +
            $"controls=[{children}] interaction={interaction} sent={sent} model={snapshot} xamlRoot={attached}");
    }

    // TabView realizes a tab's content during composition. Give the first frames a chance to land.
    private static async Task RealizedAsync(TabView tabs, FrameworkElement content)
    {
        for (var i = 0; i < 20 && !content.IsLoaded; i++)
        {
            await Task.Delay(50);
            tabs.UpdateLayout();
        }
        Console.WriteLine($"TABS REALIZED: text='{(content is TextBlock block ? block.Text : "?")}' loaded={content.IsLoaded} xamlRoot={(content.XamlRoot == null ? "detached" : "attached")}");
    }

    private static string? Header(TabView tabs, int index) => ((TabViewItem)tabs.TabItems[index]).Header as string;

    private static string[] Headers(TabView tabs) => [.. tabs.TabItems.Cast<TabViewItem>().Select(item => (string?)item.Header ?? "")];

    private static List<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var found = new List<T>();
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) found.Add(match);
            found.AddRange(Descendants<T>(child));
        }
        return found;
    }

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }
}