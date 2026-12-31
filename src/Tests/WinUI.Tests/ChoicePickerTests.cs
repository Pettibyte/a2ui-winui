// Isolated 1.0 ChoicePicker card checks. Run with A2UI_CARD=ChoicePicker from the Standalone folder.
// The subject is the real ChoicePickerAdapter on native radio buttons, ListView and chips. Column is a
// named test substitute for the pinned ordered-child scenario; Text is the production factory.
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using A2UI.WinUI.Rendering.Renderers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;

internal static class ChoicePickerTests
{
    private const string Catalog = "https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json";

    // Ordered-child stand-in for the pinned Column scenario. Static ordered children only.
    private static readonly ComponentFactory ColumnSubstitute = new(_ => true,
        def => def["children"]!.AsArray().Select(node => node!.GetValue<string>()),
        (_, mount) =>
        {
            var stack = new StackPanel();
            foreach (var child in mount.Children) stack.Children.Add(child.View);
            return stack;
        });

    [CardTest("ChoicePicker")]
    internal static async Task RunAsync(StackPanel panel)
    {
        // Capture-host choice, recorded not assumed: RenderTargetBitmap needs legible text.
        Application.Current.RequestedTheme = ApplicationTheme.Light;
        var card = JsonNode.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "ChoicePicker", "card.json")))!;
        await ExclusiveAsync(panel, card["exclusive"]!);
        await MultipleAsync(panel, card["multiple"]!);
        await ChipsAsync(panel, card["chips"]!);
        await FilterableAsync(panel, card["filter"]!);
        await ReactiveLabelsAsync(panel, card["labels"]!);
        await AccessibilityAsync(panel, card["accessibility"]!);
        await RejectionAsync(panel, card["rejection"]!);
        await CaptureAsync(panel, card["capture"]!);
    }

    // One router per phase, registered through the harness only. The subject factory is never
    // substituted; Column is a named test sibling.
    private sealed class Run : IDisposable, IVersionOnePeer
    {
        internal A2UIRouter Router { get; }
        internal StackPanel Panel { get; }
        internal List<string> Errors { get; } = [];
        internal VersionedSurface? Surface { get; set; }

        internal JsonObject? Sent { get; private set; }
        public bool TrySend(JsonObject envelope, JsonObject? metadata)
        {
            Sent = envelope;
            return metadata == null;
        }

        internal Run(StackPanel panel)
        {
            Panel = panel;
            Router = CardHarness.Create(panel, "ChoicePicker", ChoicePickerAdapter.Factory,
                new Dictionary<string, ComponentFactory> { ["Column"] = ColumnSubstitute },
                new() { Peer = this, AllowDisclosure = (_, _) => true });
            Router.VersionedError += Errors.Add;
            Router.VersionedCreated += surface => { Surface = surface; panel.Children.Add(surface.Root); };
            Router.SurfaceDeleted += (_, id) =>
            {
                if (Surface?.Id == id) { panel.Children.Remove(Surface.Root); Surface = null; }
            };
        }

        internal VersionedSurface Push(JsonNode scenario, string? componentKey = null)
        {
            Router.PushFixture(Create(scenario, componentKey));
            Panel.UpdateLayout();
            return Surface ?? throw new InvalidOperationException("No surface created");
        }

        public void Dispose() => Router.Dispose();
    }

    private static string Create(JsonNode scenario, string? componentKey = null)
    {
        var surface = new JsonObject
        {
            ["surfaceId"] = scenario["surfaceId"]!.GetValue<string>(),
            ["catalogId"] = Catalog,
        };
        if (scenario["dataModel"] is JsonObject data) surface["dataModel"] = data.DeepClone();
        surface["components"] = componentKey == null
            ? scenario["components"]!.DeepClone()
            : Clone(scenario[componentKey]!.AsArray());
        return new JsonObject { ["version"] = "1.0", ["createSurface"] = surface }.ToJsonString();
    }

    private static JsonArray Clone(JsonArray items)
    {
        var result = new JsonArray();
        foreach (var item in items) result.Add(item!.DeepClone());
        return result;
    }

    private static string Update(string surfaceId, string path, JsonNode value) =>
        new JsonObject
        {
            ["version"] = "1.0",
            ["updateDataModel"] = new JsonObject
            {
                ["surfaceId"] = surfaceId,
                ["path"] = path,
                ["value"] = value.DeepClone(),
            },
        }.ToJsonString();

    private static string Delete(string surfaceId) =>
        new JsonObject { ["version"] = "1.0", ["deleteSurface"] = new JsonObject { ["surfaceId"] = surfaceId } }.ToJsonString();

    private static List<string> Selected(ListView list) =>
        list.SelectedItems.OfType<ListViewItem>().Select(item => (string)item.Tag!).ToList();

    private static string? SelectedRadio(StackPanel picker) =>
        picker.Children.OfType<RadioButton>().SingleOrDefault(r => r.IsChecked == true)?.Tag as string;

    // WinUI 3 does not expose RaiseEvent, so drive the chip through the real automation
    // activation pattern, the same path a host UI Automation client uses.
    private static void Tap(Button chip)
    {
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(chip);
        ((IInvokeProvider)peer!.GetPattern(PatternInterface.Invoke)!).Invoke();
    }

    private static async Task ExclusiveAsync(StackPanel panel, JsonNode card)
    {
        var expect = card["expect"]!;
        using var run = new Run(panel);
        var surface = run.Push(card);
        var column = (StackPanel)((Border)surface.Root).Child;
        var picker = column.Children.OfType<StackPanel>().Single();
        var radios = picker.Children.OfType<RadioButton>().ToArray();
        var summary = column.Children.OfType<TextBlock>().Single();
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(picker);
        Check(picker.Children[0] is TextBlock { Text: var label } && label == expect["label"]!.GetValue<string>(), "group label");
        Check(peer?.GetAutomationControlType() == AutomationControlType.Group &&
            peer.GetName() == expect["label"]!.GetValue<string>(), "radio group role and name");
        Check(SelectedRadio(picker) == expect["initialTag"]!.GetValue<string>(), "initial selection");
        Check(summary.Text == expect["initialSummary"]!.GetValue<string>(), "dependent summary");
        Check(radios.Length == 2 && radios.All(r => r.GetType().FullName == expect["nativeType"]!.GetValue<string>() &&
            FrameworkElementAutomationPeer.CreatePeerForElement(r)?.GetAutomationControlType() == AutomationControlType.RadioButton), "native type");

        int changes = 0;
        using (var watch = surface.Data.Watch("/form/choice", () => changes++))
        {
            var optB = radios.Single(item => (string?)item.Tag == "opt_b");
            var selection = (ISelectionItemProvider)FrameworkElementAutomationPeer.CreatePeerForElement(optB)!.GetPattern(PatternInterface.SelectionItem)!;
            selection.Select();
            Check(selection.IsSelected && SelectedRadio(picker) == "opt_b" &&
                changes == 1 && JsonNode.DeepEquals(surface.Data.Read("/form/choice"), new JsonArray("opt_b")),
                "user selection writes the array once");
            Check(summary.Text == expect["afterUserSummary"]!.GetValue<string>(), "dependent view updates");

            var revision = surface.Data.Revision;
            run.Router.PushFixture(Update("pick", "/form/choice", card["updates"]!["toA"]!));
            panel.UpdateLayout();
            Check(SelectedRadio(picker) == expect["initialTag"]!.GetValue<string>() &&
                changes == 2 && surface.Data.Revision == revision + 1, "model update refreshes the view without a feedback write");

            run.Router.PushFixture(Update("pick", "/form/choice", card["updates"]!["empty"]!));
            panel.UpdateLayout();
            Check(SelectedRadio(picker) == null && changes == 3, "empty selection is explicit");

            selection.Select();
            Check(changes == 4 && JsonNode.DeepEquals(surface.Data.Read("/form/choice"), new JsonArray("opt_b")),
                "selection from empty writes a one-element array");
            run.Router.PushFixture(Update("pick", "/form/choice", new JsonArray("opt_a", "opt_b")));
            Check(SelectedRadio(picker) == "opt_a" && changes == 5, "display the first of multiple initial values");
            selection.Select();
            Check(changes == 6 && SelectedRadio(picker) == "opt_b" &&
                JsonNode.DeepEquals(surface.Data.Read("/form/choice"), new JsonArray("opt_b")),
                "selecting another supplied value commits only that value");
            Console.WriteLine($"CHOICEPICKER: exclusive theme={panel.ActualTheme} scale={panel.XamlRoot?.RasterizationScale} " +
                $"nativeType={optB.GetType().FullName} automationName='{peer?.GetName()}' interaction=user select and model update " +
                $"expected={expect["afterUserSummary"]!} observed={surface.Data.Read("/form/choice")!.ToJsonString()} writes={changes}");
        }
        var current = surface;
        run.Router.PushFixture(Delete("pick"));
        Check(run.Surface == null && panel.Children.Count == 0 && current.Data.SubscriptionCount == 0, "delete detaches");
        radios[0].IsChecked = true; // the disposed mount cannot write back and must not throw
        Check(current.Data.Read("/form/choice") == null, "teardown releases the surface data");
        run.Router.ResetAll();
        Check(run.Errors.Count == 0 && panel.Children.Count == 0, "no unexpected errors");
    }

    private static async Task MultipleAsync(StackPanel panel, JsonNode card)
    {
        var expect = card["expect"]!;
        using var run = new Run(panel);
        var surface = run.Push(card);
        var column = (StackPanel)((Border)surface.Root).Child;
        var picker = column.Children.OfType<StackPanel>().Single();
        var list = picker.Children.OfType<ListView>().Single();
        var summary = column.Children.OfType<TextBlock>().Single();
        Check(list.SelectionMode == ListViewSelectionMode.Multiple, "multiple selection mode");
        Check(summary.Text == expect["initialSummary"]!.GetValue<string>(), "initial dependent summary");

        ListViewItem Row(string tag) => list.Items.OfType<ListViewItem>().Single(item => (string?)item.Tag == tag);
        int changes = 0;
        using (var watch = surface.Data.Watch("/sel", () => changes++))
        {
            Check(Selected(list).OrderBy(tag => tag, StringComparer.Ordinal)
                    .SequenceEqual(expect["initialTags"]!.AsArray().Select(tag => tag!.GetValue<string>()).OrderBy(tag => tag, StringComparer.Ordinal)),
                "initial selections");
            list.SelectedItems.Add(Row("g"));
            Check(changes == 1 && JsonNode.DeepEquals(surface.Data.Read("/sel"), expect["afterAdd"]), "append after existing selections");
            Check(summary.Text == expect["afterAdd"]!.ToJsonString(), "dependent summary updates");
            var actions = new A2UI.WinUI.Actions.SurfaceActions("picker", surface.Context, new("/"),
                run.Router.Catalog!, run.Router.Session!);
            Check(await actions.InvokeAsync(JsonNode.Parse("""
                {"event":{"name":"submit","context":{"choices":{"@path":"/sel"}}}}
                """)!.AsObject(), list, default), "enqueue selected values");
            Check(JsonNode.DeepEquals(run.Sent?["action"]?["context"]?["choices"], expect["afterAdd"]), "outbound selection order");
            list.SelectedItems.Remove(Row("r"));
            Check(changes == 2 && JsonNode.DeepEquals(surface.Data.Read("/sel"), expect["afterRemove"]), "deselect writes the remainder");
            foreach (var tag in Selected(list)) list.SelectedItems.Remove(Row(tag));
            Check(changes == 4 && JsonNode.DeepEquals(surface.Data.Read("/sel"), new JsonArray()), "empty selection is an explicit empty array");

            var revision = surface.Data.Revision;
            run.Router.PushFixture(Update("multi", card["update"]!["path"]!.GetValue<string>(), card["update"]!["value"]!));
            panel.UpdateLayout();
            Check(Selected(list).SequenceEqual(["b"]) && changes == 5 && surface.Data.Revision == revision + 1,
                "model update refreshes the view without a feedback write");
            Console.WriteLine($"CHOICEPICKER: multiple nativeType={list.GetType().FullName} interaction=toggles and model update " +
                $"expected={expect["afterModel"]!} observed={surface.Data.Read("/sel")!.ToJsonString()} writes={changes}");
        }
        var current = surface;
        run.Router.PushFixture(Delete("multi"));
        Check(run.Surface == null && panel.Children.Count == 0 && current.Data.SubscriptionCount == 0, "delete detaches");
        run.Router.ResetAll();
        Check(run.Errors.Count == 0 && panel.Children.Count == 0, "no unexpected errors");
    }

    private static async Task ChipsAsync(StackPanel panel, JsonNode card)
    {
        var multi = card["multi"]!;
        var expect = multi["expect"]!;
        using var run = new Run(panel);
        var surface = run.Push(multi);
        var picker = (StackPanel)((Border)surface.Root).Child;
        Check(picker.Children[0] is TextBlock { Text: var label } && label == expect["label"]!.GetValue<string>(), "group label");
        var wrap = picker.Children.OfType<Panel>().Single();
        Button Chip(string tag) => wrap.Children.OfType<Button>().Single(chip => (string?)chip.Tag == tag);
        static bool SelectedChip(Button chip) => chip.BorderThickness.Top == 2;

        int changes = 0;
        using (var watch = surface.Data.Watch("/sel", () => changes++))
        {
            Check(SelectedChip(Chip("r")) && !SelectedChip(Chip("b")) && changes == 0, "initial chip state");
            Tap(Chip("b"));
            Check(changes == 1 && JsonNode.DeepEquals(surface.Data.Read("/sel"), expect["afterTapB"]), "tap adds to the selection");
            Check(SelectedChip(Chip("b")), "tapped chip shows the selected state");
            Tap(Chip("b"));
            Check(changes == 2 && JsonNode.DeepEquals(surface.Data.Read("/sel"), expect["afterTapBAgain"]), "tap toggles off");
            Tap(Chip("r"));
            Check(changes == 3 && JsonNode.DeepEquals(surface.Data.Read("/sel"), new JsonArray()), "tap clears to an explicit empty array");
            Check(!SelectedChip(Chip("r")) && !SelectedChip(Chip("b")), "empty selection deselects every chip");
            Tap(Chip("b"));
            Tap(Chip("r"));
            Check(JsonNode.DeepEquals(surface.Data.Read("/sel"), new JsonArray("b", "r")), "chips preserve selection order");
            Tap(Chip("b"));
            Tap(Chip("b"));
            Check(JsonNode.DeepEquals(surface.Data.Read("/sel"), new JsonArray("r", "b")), "reselection appends");
        }

        // The exclusive variant keeps exactly one selection and never writes a no-op.
        var exclusive = card["exclusive"]!;
        run.Router.ResetAll();
        surface = run.Push(exclusive);
        picker = (StackPanel)((Border)surface.Root).Child;
        wrap = picker.Children.OfType<Panel>().Single();
        changes = 0;
        using (var watch = surface.Data.Watch("/sel", () => changes++))
        {
            Check(changes == 0 && !SelectedChip(Chip("r")) && !SelectedChip(Chip("b")), "empty initial selection");
            Tap(Chip("b"));
            Check(changes == 1 && JsonNode.DeepEquals(surface.Data.Read("/sel"), exclusive["expect"]!["afterTapB"]), "exclusive tap selects");
            Tap(Chip("r"));
            Check(changes == 2 && JsonNode.DeepEquals(surface.Data.Read("/sel"), exclusive["expect"]!["afterTapR"]), "exclusive tap switches");
            Check(!SelectedChip(Chip("b")) && SelectedChip(Chip("r")), "switch moves the selected chip");
            Tap(Chip("r"));
            Check(changes == 2 && JsonNode.DeepEquals(surface.Data.Read("/sel"), exclusive["expect"]!["afterTapR"]), "re-tap keeps the selection without writing");
            Console.WriteLine("CHOICEPICKER: chips nativeType=" + wrap.GetType().FullName + " interaction=taps expected=" +
                exclusive["expect"]!["afterTapR"]!.ToJsonString() + " observed=" + surface.Data.Read("/sel")!.ToJsonString() + " writes=" + changes);
        }
        var current = surface;
        run.Router.PushFixture(Delete(exclusive["surfaceId"]!.GetValue<string>()));
        Check(run.Surface == null && panel.Children.Count == 0 && current.Data.SubscriptionCount == 0, "delete detaches");
        run.Router.ResetAll();
        Check(run.Errors.Count == 0 && panel.Children.Count == 0, "no unexpected errors");
    }

    private static async Task FilterableAsync(StackPanel panel, JsonNode card)
    {
        using var run = new Run(panel);
        var surface = run.Push(card);
        var picker = (StackPanel)((Border)surface.Root).Child;
        var filter = picker.Children.OfType<TextBox>().Single();
        var list = picker.Children.OfType<ListView>().Single();
        foreach (var item in card["cases"]!.AsArray())
        {
            filter.Text = item!["text"]!.GetValue<string>();
            var visible = list.Items.OfType<ListViewItem>()
                .Where(row => row.Visibility == Visibility.Visible)
                .Select(row => (string)row.Content!)
                .ToList();
            Check(visible.SequenceEqual(item["visible"]!.AsArray().Select(label => label!.GetValue<string>())),
                "filter '" + item["text"] + "' visible=[" + string.Join(',', visible) + "]");
        }
        Check(Selected(list).Contains("r"), "filtering does not clear the bound selection");
        Console.WriteLine("CHOICEPICKER: filterable cases=" + card["cases"]!.AsArray().Count + " nativeType=" + list.GetType().FullName);
        var current = surface;
        run.Router.PushFixture(Delete(card["surfaceId"]!.GetValue<string>()));
        Check(run.Surface == null && panel.Children.Count == 0 && current.Data.SubscriptionCount == 0, "delete detaches");
        run.Router.ResetAll();
        Check(run.Errors.Count == 0 && panel.Children.Count == 0, "no unexpected errors");
    }

    private static async Task ReactiveLabelsAsync(StackPanel panel, JsonNode card)
    {
        var expect = card["expect"]!;
        using var run = new Run(panel);
        var surface = run.Push(card);
        var picker = (StackPanel)((Border)surface.Root).Child;
        List<string> Labels() => picker.Children.OfType<RadioButton>().Select(item => (string)item.Content!).ToList();
        Check(Labels().SequenceEqual(expect["initial"]!.AsArray().Select(label => label!.GetValue<string>())), "bound option labels");
        run.Router.PushFixture(Update("labels", card["update"]!["path"]!.GetValue<string>(), card["update"]!["value"]!));
        panel.UpdateLayout();
        Check(Labels().SequenceEqual(expect["afterUpdate"]!.AsArray().Select(label => label!.GetValue<string>())), "reactive option label");
        Console.WriteLine("CHOICEPICKER: reactive labels observed=" + string.Join(',', Labels()));
        var current = surface;
        run.Router.PushFixture(Delete(card["surfaceId"]!.GetValue<string>()));
        Check(run.Surface == null && panel.Children.Count == 0 && current.Data.SubscriptionCount == 0, "delete detaches");
        run.Router.ResetAll();
        Check(run.Errors.Count == 0 && panel.Children.Count == 0, "no unexpected errors");
    }

    private static async Task AccessibilityAsync(StackPanel panel, JsonNode card)
    {
        var expect = card["expect"]!;
        using var run = new Run(panel);
        var surface = run.Push(card);
        var picker = (StackPanel)((Border)surface.Root).Child;
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(picker);
        Check(peer?.GetName() == expect["automationName"]!.GetValue<string>(), "explicit automation name");
        Check(SelectedRadio(picker) == expect["selectedTag"]!.GetValue<string>(), "literal value selects");
        Console.WriteLine($"CHOICEPICKER: accessibility automationName='{peer?.GetName()}' expected={expect["automationName"]!}");
        var current = surface;
        run.Router.PushFixture(Delete(card["surfaceId"]!.GetValue<string>()));
        Check(run.Surface == null && panel.Children.Count == 0 && current.Data.SubscriptionCount == 0, "delete detaches");
        run.Router.ResetAll();
        Check(run.Errors.Count == 0 && panel.Children.Count == 0, "no unexpected errors");
    }

    private static async Task RejectionAsync(StackPanel panel, JsonNode card)
    {
        var surfaceId = card["surfaceId"]!.GetValue<string>();
        using var run = new Run(panel);
        int expected = 0;
        foreach (var key in new[] { "duplicate", "invalidVariant", "missingValue" })
        {
            run.Router.PushFixture(Create(card, key));
            expected++;
            Check(run.Surface == null && run.Errors.Count == expected && run.Errors[^1] == "VALIDATION_FAILED",
                key + " rejected, errors=" + run.Errors.Count);
        }
        run.Router.PushFixture(Create(card, "recovery"));
        panel.UpdateLayout();
        var surface = run.Surface ?? throw new InvalidOperationException("No recovery surface");
        var picker = (StackPanel)((Border)surface.Root).Child;
        Check(SelectedRadio(picker) == card["expectRecoveryTag"]!.GetValue<string>(), "recovery after rejection");
        run.Router.PushFixture(Delete(surfaceId));
        Check(run.Surface == null && panel.Children.Count == 0 && run.Errors.Count == expected, "rejection leaves no residue");
        run.Router.ResetAll();
        Check(run.Errors.Count == expected && panel.Children.Count == 0, "rejection teardown clean");
        Console.WriteLine("CHOICEPICKER: rejection duplicate/invalidVariant/missingValue then recovery");
    }

    private static async Task CaptureAsync(StackPanel panel, JsonNode card)
    {
        var expect = card["expect"]!;
        using var router = CardHarness.Create(panel, "ChoicePicker", ChoicePickerAdapter.Factory,
            new Dictionary<string, ComponentFactory>());
        VersionedSurface? surface = null;
        Border? host = null;
        router.VersionedCreated += current => surface = current;
        router.SurfaceDeleted += (_, id) =>
        {
            if (surface?.Id == id && host != null) { panel.Children.Remove(host); surface = null; }
        };
        var component = card["components"]![0]!;
        component["filterable"] = true;
        component["@accessibility"] = new JsonObject { ["label"] = "Colors" };
        router.PushFixture(Create(card));
        var current = surface ?? throw new InvalidOperationException("No capture surface");
        // One fixed viewport so before.png and after.png share one size and one subject.
        host = new Border { Width = 360, Height = 240, Padding = new Thickness(16) };
        host.Child = current.Root;
        panel.Children.Add(host);
        panel.UpdateLayout();
        var picker = (StackPanel)((Border)current.Root).Child;
        var wrap = picker.Children.OfType<Panel>().Single();
        Button Chip(string tag) => wrap.Children.OfType<Button>().Single(chip => (string?)chip.Tag == tag);
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(picker);
        Check(JsonNode.DeepEquals(current.Data.Read("/sel"), expect["before"]), "capture starts with an empty selection");
        picker.Width = 96;
        picker.HorizontalAlignment = HorizontalAlignment.Left;
        host.UpdateLayout();
        double Y(string tag) => Chip(tag).TransformToVisual(host).TransformPoint(default).Y;
        Check(Y("b") > Y("r"), "Blue wraps below Red at 96 DIPs");
        var before = await CaptureAsync(host, "before.png");
        var filter = picker.Children.OfType<TextBox>().Single();
        void CheckFit()
        {
            foreach (var chip in wrap.Children.OfType<Button>())
            {
                var origin = chip.TransformToVisual(host).TransformPoint(default);
                Check(chip.IsTabStop && chip.Focus(FocusState.Keyboard) &&
                    ((TextBlock)chip.Content).IsTextTrimmed == false && chip.ActualWidth > 0 && origin.X + chip.ActualWidth <= 16 + picker.Width &&
                    origin.Y + chip.ActualHeight <= host.Height, "all options fit and are keyboard reachable");
            }
        }
        CheckFit();
        Tap(Chip("b"));
        Check(JsonNode.DeepEquals(current.Data.Read("/sel"), new JsonArray("b")), "second row activation");
        filter.Text = "Red";
        host.UpdateLayout();
        Check(Chip("b").Visibility == Visibility.Collapsed && Chip("r").Visibility == Visibility.Visible,
            "filter hides second row");
        Tap(Chip("r"));
        Check(JsonNode.DeepEquals(current.Data.Read("/sel"), new JsonArray("b", "r")), "hidden selection retained first");
        filter.Text = "";
        host.UpdateLayout();
        Check(Y("b") > Y("r") && Chip("b").Visibility == Visibility.Visible, "filtered row restored");
        Tap(Chip("b"));
        Check(JsonNode.DeepEquals(current.Data.Read("/sel"), expect["afterTapRed"]), "tap writes the array");
        Check(peer.GetName() == "Colors", "wrapping retains accessible group name");
        picker.Width = 320;
        host.UpdateLayout();
        Check(Y("b") == Y("r"), "chips reflow at 320 DIPs");
        CheckFit();
        Console.WriteLine("CHOICEPICKER: 96 DIP two rows, 320 DIP one row, UIA Invoke Blue then filtered Red, both reachable");
        var after = await CaptureAsync(host, "after.png");
        Check(!before.AsSpan().SequenceEqual(after), "the two mounted captures differ visibly");
        Console.WriteLine($"CHOICEPICKER: capture theme={panel.ActualTheme} scale={panel.XamlRoot?.RasterizationScale} " +
            $"nativeType={wrap.GetType().FullName} automationName='{peer?.GetName()}' interaction=tap Red chip " +
            $"expected={expect["afterTapRed"]!.ToJsonString()} observed={current.Data.Read("/sel")!.ToJsonString()}");
        router.PushFixture(Delete(card["surfaceId"]!.GetValue<string>()));
        Check(surface == null && panel.Children.Count == 0 && current.Data.SubscriptionCount == 0, "capture teardown");
        Console.WriteLine("TEARDOWN: views=0 subscriptions=0");
    }

    private static async Task<byte[]> CaptureAsync(FrameworkElement element, string name)
    {
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        // The first composition pass can report a stale larger size. Crop to the element's
        // settled bounds so every capture of this card shares one fixed viewport.
        int width = (int)element.ActualWidth;
        int height = (int)element.ActualHeight;
        Check(bitmap.PixelWidth >= width && bitmap.PixelHeight >= height,
            name + $" render {bitmap.PixelWidth}x{bitmap.PixelHeight} below viewport {width}x{height}");
        int stride = (int)bitmap.PixelWidth * 4;
        var source = (await bitmap.GetPixelsAsync()).ToArray();
        var pixels = new byte[width * height * 4];
        for (int row = 0; row < height; row++)
            Buffer.BlockCopy(source, row * stride, pixels, row * width * 4, width * 4);
        if (Environment.GetEnvironmentVariable("A2UI_TEST_IMAGES") is { Length: > 0 } directory)
        {
            var file = Path.Combine(directory, name);
            using var stream = File.Create(file).AsRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                (uint)width, (uint)height, 96, 96, pixels);
            await encoder.FlushAsync();
            Console.WriteLine($"CHOICEPICKER: captured {name} {width}x{height}");
        }
        return pixels;
    }

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }
}
