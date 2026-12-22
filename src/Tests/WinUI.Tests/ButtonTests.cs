// Isolated Button card proof. Subject is the real 1.0 Button factory; Column is a
// named test substitute and Text stays production. Run with A2UI_CARD=Button.
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using A2UI.WinUI.Rendering.Renderers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;

internal static class ButtonTests
{
    [CardTest("Button")]
    internal static async Task RunAsync(StackPanel panel)
    {
        var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Button");
        var fixture = File.ReadAllText(Path.Combine(fixtures, "button_surface.jsonl"));
        var updates = File.ReadAllLines(Path.Combine(fixtures, "button_updates.jsonl"));
        var peer = new Recorder();
        var opened = new List<Uri>();
        var gesture = false;
        using var router = CardHarness.Create(panel, "Button", ButtonAdapter.Factory,
            new Dictionary<string, ComponentFactory> { ["Column"] = Stack(Orientation.Vertical) },
            new VersionOneHost
            {
                Peer = peer,
                AllowDisclosure = (message, metadata) => metadata == null && !message.ToJsonString().Contains("synthetic-sensitive"),
                HasUserActivation = _ => gesture,
                OpenUrl = uri => { opened.Add(uri); return true; },
            });
        // Test-only local action function. The shared session routes the call here.
        router.Catalog!.RegisterAction(CardHarness.FixtureId, "incrementCounter", (data, args) =>
        {
            var path = args["path"]!.GetValue<string>();
            var step = args["step"]!.GetValue<int>();
            var current = data.Read(path) is JsonValue value && value.TryGetValue<int>(out var count) ? count : 0;
            data.Write(path, JsonValue.Create(current + step));
            return null;
        });
        // Declared before mounting: the failing action's external catalog must exist
        // when the surface validates, even though the call only happens later.
        router.DeclareAgentFunction("https://example.com/catalogs/account/v1/catalog.json", "lookupAccount", _ => true);
        VersionedSurface? surface = null;
        var errors = new List<string>();
        router.VersionedError += errors.Add;
        router.VersionedCreated += view => { surface = view; panel.Children.Add(view.Root); };
        router.SurfaceDeleted += (_, id) =>
        {
            if (surface?.Id == id) { panel.Children.Remove(surface.Root); surface = null; }
        };
        router.PushFixture(fixture);
        Check(errors.Count == 0, "mount errors: " + string.Join(',', errors));
        var current = surface ?? throw new InvalidOperationException("No surface created");
        var tree = current.Tree ?? throw new InvalidOperationException("Nothing mounted");
        Check(tree.Children.Select(c => c.DefinitionId).SequenceEqual(new[]
            { "btn_default", "btn_primary", "btn_borderless", "btn_explicit", "btn_dynamic", "btn_checked", "btn_local", "btn_link", "btn_secret", "btn_fail" }),
            "declared order");
        Check(Need(tree, "btn_default").Children.Single().DefinitionId == "btn_default_text", "single child slot");

        // Variant mapping and the native subject type.
        var def = (Button)Need(tree, "btn_default").View;
        var primary = (Button)Need(tree, "btn_primary").View;
        var borderless = (Button)Need(tree, "btn_borderless").View;
        Check(Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent) && accent is Style style &&
            primary.Style == style && def.Style is null, "primary uses the accent option");
        Check(borderless.Background is SolidColorBrush { Color: var color } && color == Microsoft.UI.Colors.Transparent &&
            borderless.BorderThickness == new Thickness(0), "borderless removes surface");
        Console.WriteLine($"BUTTON PROOF: theme={Application.Current.RequestedTheme} scale={panel.XamlRoot?.RasterizationScale} native={def.GetType().FullName}");

        // Implicit label inference from the visible child text, button role, and
        // an explicit @accessibility label overriding the child source.
        Check(AutomationProperties.GetName(def) == "Save" && AutomationProperties.GetName(primary) == "Upgrade" &&
            AutomationProperties.GetName(borderless) == "Learn more", "implicit label inference");
        var peerInfo = FrameworkElementAutomationPeer.CreatePeerForElement(def);
        Check(peerInfo.GetAutomationControlType() == AutomationControlType.Button && peerInfo.GetClassName() == "Button", "button role");
        var explicitButton = (Button)Need(tree, "btn_explicit").View;
        Check(AutomationProperties.GetName(explicitButton) == "Close Dialog" &&
            AutomationProperties.GetHelpText(explicitButton) == "Discards unsaved edits", "explicit accessibility wins");
        var dynamicButton = (Button)Need(tree, "btn_dynamic").View;
        Check(AutomationProperties.GetName(dynamicButton) == "Mute Audio" &&
            AutomationProperties.GetAccessibilityView(dynamicButton) == AccessibilityView.Content, "bound label visible");

        // Before/after at one fixed viewport; the bound label is the visible change.
        current.Root.Width = 360;
        current.Root.Height = 480;
        // Opaque staging background only: dark-theme white text needs a dark
        // viewport to stay legible in the bitmap. The mounted views are genuine.
        ((Border)current.Root).Background = new SolidColorBrush(Microsoft.UI.Colors.Black);
        panel.UpdateLayout();
        foreach (var id in new[] { "btn_default", "btn_primary", "btn_borderless", "btn_explicit", "btn_dynamic", "btn_checked", "btn_local", "btn_link", "btn_secret", "btn_fail" })
        {
            var element = (Button)Need(tree, id).View;
            var text = element.Content as TextBlock;
            var offset = element.IsLoaded && panel.IsLoaded
                ? element.TransformToVisual(panel).TransformPoint(new Windows.Foundation.Point(0, 0)).Y
                : -1;
            Console.WriteLine($"BUTTON LAYOUT: {id} loaded={element.IsLoaded} size={element.ActualWidth}x{element.ActualHeight} y={offset} text={text?.Text} fg={(text?.Foreground as SolidColorBrush)?.Color.ToString() ?? "inherit"} bg={(element.Background as SolidColorBrush)?.Color.ToString() ?? "style"}");
        }
        await CaptureAsync(current.Root, "before");

        router.PushFixture(updates[0]);
        var label = (TextBlock)Need(tree, "btn_default_text").View;
        Check(label.Text == "Send" && AutomationProperties.GetName(def) == "Send", "model update refreshes child and inferred name");
        await CaptureAsync(current.Root, "after");

        // Event action: one outbound envelope with resolved context.
        Click(def);
        var envelope = await UntilAsync(() => peer.Messages.FirstOrDefault(m => m["action"]?["name"]?.GetValue<string>() == "buy_item"), "buy_item event");
        var action = envelope["action"]!.AsObject();
        Check((string?)envelope["version"] == "1.0" && (string?)action["name"] == "buy_item" &&
            (string?)action["surfaceId"] == "cards" && (string?)action["sourceComponentId"] == "btn_default" &&
            JsonNode.DeepEquals(action["context"], JsonNode.Parse("""{"sku":"sku-42"}""")) &&
            DateTimeOffset.TryParse((string?)action["timestamp"], null, System.Globalization.DateTimeStyles.RoundtripKind, out _), "event envelope");
        Console.WriteLine("PASS: event action " + action.ToJsonString());

        // Local functionCall: model changes, nothing leaves the surface.
        var sent = peer.Messages.Count;
        Click((Button)Need(tree, "btn_local").View);
        Check(await UntilAsync(() => current.Data.Read("/counter")?.ToJsonString() == "15" ? "15" : null, "local mutation") == "15", "local mutation");
        await SettleAsync();
        Check(peer.Messages.Count == sent, "local functionCall without outbound");

        // Gesture gating: the click supplies the source to the host activation gate.
        var link = (Button)Need(tree, "btn_link").View;
        Click(link);
        await SettleAsync();
        var denial = JsonNode.Parse("""
            {"version":"1.0","error":{"code":"EXPRESSION_ERROR","surfaceId":"cards","message":"openUrl requires user activation."}}
            """);
        Check(opened.Count == 0 && peer.Messages.Count == sent + 1 && JsonNode.DeepEquals(denial, peer.Messages.Last()),
            "programmatic invocation must emit exactly one scoped error");
        Console.WriteLine("DENIED: " + peer.Messages.Last().ToJsonString());
        gesture = true;
        Click(link);
        Check(await UntilAsync(() => opened.Count == 1 ? opened[0] : null, "authorized gesture") == new Uri("https://example.com"), "authorized gesture opens");
        Console.WriteLine("PASS: gesture gate denied then allowed, openUrl only after activation");

        // Validation gating: a blocking check stops dispatch until the model recovers.
        var gated = Need(tree, "btn_checked");
        Check(!gated.Checks.IsValid && gated.Checks.Errors.Single().Message == "Blocked", "blocking check");
        sent = peer.Messages.Count;
        Check(!((Button)gated.View).IsEnabled, "blocking check disables native interaction");
        Check(!await gated.InvokeAsync(current.Definitions["btn_checked"]["action"]!.AsObject()),
            "programmatic invocation also fails closed");
        await SettleAsync();
        Check(peer.Messages.Count == sent, "invalid check blocks action");
        router.PushFixture(updates[3]);
        Check(gated.Checks.IsValid && ((Button)gated.View).IsEnabled, "recovered check");
        Click((Button)gated.View);
        await UntilAsync(() => peer.Messages.FirstOrDefault(m => m["action"]?["name"]?.GetValue<string>() == "submit"), "submit event");

        // Reactive accessibility updates after the interaction tests.
        router.PushFixture(updates[1]);
        Check(AutomationProperties.GetAccessibilityView(dynamicButton) == AccessibilityView.Raw, "hidden binding updates");
        router.PushFixture(updates[2]);
        Check(AutomationProperties.GetName(dynamicButton) == "Unmute Audio", "label binding updates");

        // Safety: the disclosure policy refuses the envelope, so nothing is sent.
        sent = peer.Messages.Count;
        Click((Button)Need(tree, "btn_secret").View);
        await SettleAsync();
        Check(peer.Messages.Count == sent, "policy refusal sends nothing");

        // Agent function failure: the pipeline halts, reports EXPRESSION_ERROR and
        // keeps the view mounted without an outbound event.
        Click((Button)Need(tree, "btn_fail").View);
        var call = await UntilAsync(() => peer.Messages.LastOrDefault(m => m["callAgentFunction"] != null), "agent call");
        var callId = call["callAgentFunction"]!["functionCallId"]!.GetValue<string>();
        router.Push($"{{\"version\":\"1.0\",\"agentFunctionResponse\":{{\"functionCallId\":\"{callId}\",\"error\":{{\"code\":\"EXECUTION_ERROR\",\"message\":\"Account lookup failed\"}}}}}}");
        Check(await UntilAsync(() => peer.Messages.FirstOrDefault(m => m["error"]?["code"]?.GetValue<string>() == "EXPRESSION_ERROR"), "failure report") != null,
            "EXPRESSION_ERROR reported");
        await SettleAsync();
        Check(current.Data.Read("/counter")?.ToJsonString() == "15" && panel.Children.Count == 1 && current.Tree != null &&
            !peer.Messages.Any(m => m["action"]?["sourceComponentId"]?.GetValue<string>() == "btn_fail"), "halt without event, view mounted");

        // Teardown: deletion removes the view and every subscription.
        router.PushFixture(updates[4]);
        Check(surface == null && panel.Children.Count == 0 && current.Data.SubscriptionCount == 0 && errors.Count == 0, "delete teardown");
        router.ResetAll();
        Console.WriteLine("PASS: Button variants, actions, gesture, checks, accessibility and teardown");
    }

    private static ComponentFactory Stack(Orientation orientation) => new(
        _ => true,
        definition => definition["children"] is JsonArray children ? children.Select(item => (string)item!).ToArray() : [],
        (_, mount) =>
        {
            var stack = new StackPanel { Orientation = orientation };
            foreach (var child in mount.Children) stack.Children.Add(child.View);
            return stack;
        });

    private static MountedComponent Need(MountedComponent node, string id) =>
        Find(node, id) ?? throw new InvalidOperationException("Missing mounted component " + id);

    private static MountedComponent? Find(MountedComponent node, string id)
    {
        if (node.DefinitionId == id) return node;
        foreach (var child in node.Children)
            if (Find(child, id) is { } found) return found;
        return null;
    }

    internal static void Click(Button button)
    {
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)!).Invoke();
    }

    private static async Task CaptureAsync(FrameworkElement element, string name)
    {
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        var directory = Environment.GetEnvironmentVariable("A2UI_TEST_IMAGES");
        if (string.IsNullOrEmpty(directory)) throw new InvalidOperationException("A2UI_TEST_IMAGES is not set");
        using var stream = File.Create(Path.Combine(directory, name + ".png")).AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
        await encoder.FlushAsync();
        Console.WriteLine($"PASS: {name}.png {bitmap.PixelWidth}x{bitmap.PixelHeight}");
    }

    // Lets queued dispatcher work run before a negative assertion.
    private static Task SettleAsync() => Task.Delay(300);

    private static async Task<T> UntilAsync<T>(Func<T?> probe, string what) where T : class
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            if (probe() is { } value) return value;
            if (DateTime.UtcNow >= deadline) throw new InvalidOperationException("Timed out: " + what);
            await Task.Delay(25);
        }
    }

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }

    private sealed class Recorder : IVersionOnePeer
    {
        internal List<JsonObject> Messages { get; } = [];
        public bool TrySend(JsonObject envelope, JsonObject? metadata)
        {
            Messages.Add(envelope);
            return true;
        }
    }
}
