// Card-local 1.0 proof for the Card control. Run with A2UI_CARD=Card on an isolated desktop.
// Reads the private fixture from AppContext.BaseDirectory, never from the checkout.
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

internal static class CardTests
{
    // One fixed capture viewport, so before.png and after.png stay directly comparable.
    private const double ViewportWidth = 360;
    private const double ViewportHeight = 140;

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
            Router = CardHarness.Create(panel, "Card", A2UI.WinUI.Rendering.Renderers.Card.Factory, siblings,
                new VersionOneHost { Peer = _peer, AllowDisclosure = (_, _) => true });
            Router.VersionedError += Codes.Add;
            Router.Rejected += Faults.Add;
            Router.VersionedCreated += surface => { Surface = surface; _panel.Children.Add(surface.Root); };
            Router.SurfaceDeleted += (_, id) =>
            {
                if (Surface?.Id == id) { _panel.Children.Remove(Surface.Root); Surface = null; }
            };
            Check(Router.Catalog!.Resolve(new JsonObject { ["component"] = "Card", ["child"] = "x" }, CardHarness.FixtureId)
                == A2UI.WinUI.Rendering.Renderers.Card.Factory, "the subject factory is registered for this router only");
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

    [CardTest("Card")]
    internal static async Task RunAsync(StackPanel panel)
    {
        var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Card", "card_cases.json")))!;
        Check((string?)fixture["pinnedCase"] == "progressive_arrival_placeholder_upgrade_in_place", "the fixture names the pinned case");
        var catalog = (string)fixture["catalogId"]!;
        var cases = fixture["cases"]!.AsObject();
        Check(cases.Count == 4 && (bool?)cases["progressive_arrival_placeholder_upgrade_in_place"]!["upstream"] == true, "the fixture case set");
        await ProgressiveAsync(panel, cases["progressive_arrival_placeholder_upgrade_in_place"]!, catalog);
        Inline(panel, cases["card_local_inline"]!, catalog);
        Cleanup(panel, cases["card_local_cleanup"]!, catalog);
        Rejected(panel, cases["card_local_child_validation"]!, catalog);
        Check(panel.Children.Count == 0, "no view left mounted");
        Console.WriteLine("CARD EVIDENCE: adapter_conformance/progressive_arrival_placeholder_upgrade_in_place contributes " +
            "late-fill-retains-parent for the real Card. The whole mixed case stays a Phase 3 obligation.");
    }

    // The pinned progressive-arrival case, observed as the Card adapter only.
    private static async Task ProgressiveAsync(StackPanel panel, JsonNode test, string catalog)
    {
        var steps = test["steps"]!.AsArray();
        Check(steps.Count == 2, "the pinned case has two steps");
        Border card;
        TextBlock late;
        MountedComponent filled;
        using (var session = new Session(panel, catalog, new Dictionary<string, ComponentFactory>()))
        {
            var catalogOwner = session.Router.Catalog!;
            session.Push(steps[0]!);
            var mounted = session.Surface ?? throw new InvalidOperationException("the Card root did not mount");
            Check(session.Codes.Count == 0 && session.Faults.Count == 0 && session.Sent.Count == 0, "a pending child is not a fault and sends nothing");
            var root = mounted.Tree!;
            var pending = steps[0]!["expectViewTree"]!;
            Check(root.DefinitionId == (string?)pending["id"]!, "the pinned root is the Card");
            card = root.View as Border ?? throw new InvalidOperationException("Card must be a native Border");
            Check(catalogOwner.Resolve(mounted.Definitions["root"], CardHarness.FixtureId)
                == A2UI.WinUI.Rendering.Renderers.Card.Factory, "the real Card factory mounted the subject");
            // Pinned expectation: one child in the pending state, with no definition staged yet.
            var expected = pending["children"]!.AsArray().Single()!;
            Check((string?)expected["state"] == "pending" && (string?)expected["id"] == "deferred_text", "the fixture declares a pending child");
            Check(!mounted.Definitions.ContainsKey("deferred_text") && root.Children.Count == 1, "the pending child has no definition and one slot");
            var slot = root.Children[0];
            Check(slot.DefinitionId == (string)expected["id"]!, "the slot keeps the pending child's ID");
            var placeholder = slot.View as Border ?? throw new InvalidOperationException("the slot host must survive");
            Check(placeholder.Child == null && Descendants<TextBlock>(panel).Count == 0, "the placeholder renders nothing and does not crash");
            card.Width = ViewportWidth;
            card.Height = ViewportHeight;
            panel.UpdateLayout();
            var before = await CaptureAsync(card, "before");
            Record(panel, card, "pending", before, mounted.Data.Read("/"), session.Sent.Count);

            session.Push(steps[1]!);
            var resolved = steps[1]!["expectViewTree"]!;
            var arrived = resolved["children"]!.AsArray().Single()!;
            Check((string?)arrived["state"] == "resolved" && (string?)arrived["type"] == "Text", "the fixture declares a resolved Text child");
            filled = root.Children.Single();
            Check(filled.DefinitionId == (string?)arrived["id"] && mounted.Definitions.ContainsKey("deferred_text"), "the late definition is staged");
            late = filled.View as TextBlock ?? throw new InvalidOperationException("the late child must be production Text");
            Check(late.Text == (string?)arrived["text"], "expected versus observed late text");
            // expectSameViewIdentity names root: the parent host is upgraded in place, never remounted.
            Check(steps[1]!["expectSameViewIdentity"]!.AsArray().Select(node => (string?)node).SequenceEqual(["root"]) &&
                ReferenceEquals(mounted.Tree, root) && ReferenceEquals(((Border)mounted.Root).Child, card) &&
                ReferenceEquals(card.Child, placeholder) && ReferenceEquals(placeholder.Child, late),
                "the late child upgrades inside the retained host");
            Check(catalogOwner.Resolve(mounted.Definitions["deferred_text"], CardHarness.FixtureId)
                == A2UI.WinUI.Rendering.Renderers.Text.Factory, "the child is production Text, not a substitute");
            // Exactly one occurrence, and every element has exactly one parent.
            var text = Descendants<TextBlock>(panel);
            Check(text.Count == 1 && text[0] == late, "the late child appears exactly once");
            Check(VisualTreeHelper.GetChildrenCount(card) == 1 && ReferenceEquals(VisualTreeHelper.GetChild(card, 0), placeholder) &&
                VisualTreeHelper.GetChildrenCount(placeholder) == 1 && ReferenceEquals(VisualTreeHelper.GetChild(placeholder, 0), late),
                "the Card has one visual child and the retained host has one visual child");
            Check(session.Codes.Count == 0 && session.Faults.Count == 0 && session.Sent.Count == 0, "the upgrade reports no fault and sends nothing");
            var after = await CaptureAsync(card, "after");
            Check(before.Width == after.Width && before.Height == after.Height, "both captures share one viewport");
            Record(panel, card, "visible", after, mounted.Data.Read("/"), session.Sent.Count);
        }
        Check(panel.Children.Count == 0 && late.Text == "Arrived Safely" && !filled.Write("/late", "stale"), "teardown releases the mount");
        Console.WriteLine($"CARD PROOF teardown: views={panel.Children.Count} xamlRoot={(card.XamlRoot == null ? "detached" : "attached")} lateText='{late.Text}'");
    }

    // Card-local inline render: one child occurrence, native styling, reactive automation and edits.
    private static void Inline(StackPanel panel, JsonNode test, string catalog)
    {
        using var session = new Session(panel, catalog, new Dictionary<string, ComponentFactory> { ["Column"] = TextScenarios.Container });
        var step = test["steps"]!.AsArray().Single()!;
        session.Push(step);
        var mounted = session.Surface ?? throw new InvalidOperationException("the inline Card did not mount");
        Check(session.Codes.Count == 0 && session.Faults.Count == 0 && session.Sent.Count == 0, "the inline render reports no fault and sends nothing");
        var root = mounted.Tree!;
        var card = (Border)root.View;
        var expected = step["expectViewTree"]!;
        Check(root.DefinitionId == (string?)expected["id"] && root.Children.Count == 1, "one Card with one child occurrence");
        var group = card.Child as StackPanel ?? throw new InvalidOperationException("the named Column sibling owns the card body");
        Check(root.Children[0].DefinitionId == (string?)expected["children"]![0]!["id"] &&
            ReferenceEquals(group, root.Children[0].View), "the single child is the declared container");
        var declared = expected["children"]![0]!["children"]!.AsArray();
        Check(group.Children.Count == declared.Count, "the container keeps its declared child count");
        for (var i = 0; i < declared.Count; i++)
        {
            Check((string?)declared[i]!["id"] == root.Children[0].Children[i].DefinitionId &&
                ReferenceEquals(group.Children[i], root.Children[0].Children[i].View) &&
                group.Children[i] is TextBlock block && block.Text == (string?)declared[i]!["text"], $"declared order at {i}");
        }
        // The adapter reuses the field-tested 0.8 Border instead of copying its styling.
        var reference = A2UI.WinUI.Rendering.Renderers.CardRenderer.CreateBorder();
        Check(card.Padding.Equals(reference.Padding) && card.BorderThickness.Equals(reference.BorderThickness) &&
            card.CornerRadius.Equals(reference.CornerRadius) && Equals(card.Background, reference.Background) &&
            Equals(card.BorderBrush, reference.BorderBrush) && !ReferenceEquals(card, reference),
            "the Card styling is the 0.8 helper output and one instance per occurrence");
        Check(card.Padding.Left == 16 && card.CornerRadius.TopLeft == 8 && card.BorderThickness.Left == 1, "native default padding and radius");
        var hostBrush = Application.Current.Resources.TryGetValue("CardBackgroundFillColorDefaultBrush", out var found) ? found as Brush : null;
        Check(hostBrush is null || ReferenceEquals(card.Background, hostBrush), "the host brush reaches the Card when provided");
        Console.WriteLine($"CARD STYLING: padding={card.Padding.Left} radius={card.CornerRadius.TopLeft} thickness={card.BorderThickness.Left} " +
            $"background={(card.Background is null ? "none" : "resource brush")} hostBrush={(hostBrush is null ? "absent" : "resolved")} " +
            $"shared08={ReferenceEquals(card.Background, reference.Background)}");
        var automation = step["expectAutomation"]!;
        Check(AutomationProperties.GetName(card) == (string?)automation["name"] &&
            AutomationProperties.GetLiveSetting(card) == AutomationLiveSetting.Assertive, "explicit label and assertive live region");
        foreach (var edit in test["edits"]!.AsArray())
        {
            Check(mounted.Data.Write((string)edit!["path"]!, edit["value"]), "the model accepts the edit");
            Check(ReferenceEquals(((Border)mounted.Root).Child, card) && ReferenceEquals(card.Child, group), "a model edit keeps the Card instance");
            Check(((TextBlock)group.Children[0]).Text == (string?)edit["expectText"], "expected versus observed text");
            Check(AutomationProperties.GetName(card) == (string?)edit["expectName"], "the automation name is reactive, not one-time");
            Check(session.Sent.Count == 0, "a model edit raises no outbound event");
            Console.WriteLine($"CARD EDIT {edit["path"]}: expected text='{edit["expectText"]}' name='{edit["expectName"]}' " +
                $"observed text='{((TextBlock)group.Children[0]).Text}' name='{AutomationProperties.GetName(card)}' revision={mounted.Data.Revision}");
        }
        Record(panel, card, "inline", null, mounted.Data.Read("/"), session.Sent.Count);
    }

    // Card-local teardown: delete releases the view and subscriptions, then the ID can be reused.
    private static void Cleanup(StackPanel panel, JsonNode test, string catalog)
    {
        using var session = new Session(panel, catalog, new Dictionary<string, ComponentFactory>());
        var steps = test["steps"]!.AsArray();
        session.Push(steps[0]!);
        var mounted = session.Surface ?? throw new InvalidOperationException("the cleanup Card did not mount");
        var root = mounted.Tree!;
        var host = (Border)mounted.Root;
        var card = (Border)root.View;
        var child = root.Children.Single();
        var block = (TextBlock)card.Child;
        var expected = steps[0]!["expectViewTree"]!;
        Check(child.DefinitionId == (string?)expected["children"]![0]!["id"] && block.Text == (string?)expected["children"]![0]!["text"],
            "the bound child renders its seeded value");
        Check(mounted.Data.SubscriptionCount == 1, "the bound child holds one subscription");
        Check(mounted.Data.Write("/body", "After edit") && block.Text == "After edit", "a model edit reaches the child");
        session.Push(steps[1]!);
        var released = steps[1]!["expect"]!;
        Check(session.Surface == null && (int?)released["surfaces"] == 0 && panel.Children.Count == 0 && host.Child == null &&
            mounted.Data.SubscriptionCount == 0 && !child.Write("/body", "stale") && block.Text == "After edit",
            "delete unmounts the view and releases every subscription");
        Record(panel, card, "detached", null, mounted.Data.Read("/"), session.Sent.Count);
        session.Push(steps[2]!);
        var again = session.Surface ?? throw new InvalidOperationException("the reused surface ID did not mount");
        var reused = again.Tree!;
        var fresh = (Border)reused.View;
        Check((bool?)steps[2]!["expectFresh"] == true && !ReferenceEquals(again.Root, host) && !ReferenceEquals(fresh, card) &&
            !ReferenceEquals(fresh.Child, block) && fresh.Child is TextBlock renewed &&
            renewed.Text == "Before delete" && reused.Children.Single().DefinitionId == "body_text" &&
            again.Data.SubscriptionCount == 1, "a reused surface ID builds a fresh, independent view");
        session.Router.ResetAll();
        Check(panel.Children.Count == 0 && again.Data.SubscriptionCount == 0, "reset detaches the reused surface");
        Console.WriteLine("PASS: card inline styling, reactive automation, delete teardown and ID reuse");
    }

    // Card-local validation: the factory rejects an empty child reference and the surface recovers.
    private static void Rejected(StackPanel panel, JsonNode test, string catalog)
    {
        using var session = new Session(panel, catalog, new Dictionary<string, ComponentFactory>());
        var steps = test["steps"]!.AsArray();
        session.Push(steps[0]!);
        var rejected = steps[0]!;
        Check(session.Surface == null && panel.Children.Count == 0 &&
            session.Codes.SequenceEqual(new[] { (string)rejected["expectError"]! }) &&
            session.Faults.Count == 1 && session.Faults[0].Code == (string)rejected["expectError"]!,
            "an empty child reference is rejected without mounting");
        Check(session.Sent.Count == 1 && (string?)session.Sent[0]!["error"]?["code"] == (string)rejected["expectError"]!,
            "the rejection is reported once to the consented peer");
        Console.WriteLine("CARD PROOF rejected: " + session.Sent[0]!.ToJsonString());
        session.Push(steps[1]!);
        var mounted = session.Surface ?? throw new InvalidOperationException("the rejected surface did not recover");
        var expected = steps[1]!["expectViewTree"]!;
        Check(mounted.Tree!.Children.Single().View is TextBlock text && text.Text == (string?)expected["children"]![0]!["text"],
            "a later valid surface mounts on the same ID");
        Record(panel, (Border)mounted.Tree.View, "recovered", null, mounted.Data.Read("/"), session.Sent.Count);
        Console.WriteLine("PASS: card child validation and recovery");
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
            Console.WriteLine($"CARD IMAGE: {name} {bitmap.PixelWidth}x{bitmap.PixelHeight} {file}");
        }
        return (bitmap.PixelWidth, bitmap.PixelHeight);
    }

    private static void Record(StackPanel panel, Border card, string state, (int Width, int Height)? pixels, JsonNode? model, int sent)
    {
        var elements = Descendants<FrameworkElement>(card);
        Check(elements.All(element => element is Border or StackPanel or TextBlock), "the Card adds no interactive control of its own");
        string size = pixels is { } captured ? captured.Width + "x" + captured.Height : "not captured";
        string snapshot = model is null ? "released" : model.ToJsonString();
        string attached = card.XamlRoot == null ? "detached" : "attached";
        string native = card.GetType().FullName ?? "unknown";
        string automation = AutomationProperties.GetName(card) ?? "none";
        string live = AutomationProperties.GetLiveSetting(card).ToString();
        string kinds = string.Join(',', elements.Select(element => element.GetType().Name));
        // A Card is a passive host: it declares no handler, emits no action and owns no edit.
        int interactive = elements.Count(element => element is Button or TextBox or CheckBox or Slider or ComboBox or ListView or TabView);
        Console.WriteLine($"CARD PROOF {state}: native={native} theme={panel.ActualTheme} scale={panel.XamlRoot?.RasterizationScale} " +
            $"viewport={card.ActualWidth}x{card.ActualHeight} pixels={size} automation='{automation}' live={live} " +
            $"controls=[{kinds}] interaction={interactive} interactive controls, no handler, no writeback, sent={sent} " +
            $"model={snapshot} xamlRoot={attached}");
    }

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
