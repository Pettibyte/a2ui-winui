// Isolated Modal card checks. Run on the authorized isolated desktop with A2UI_CARD=Modal.
// Subject is the real Modal factory; Button is a named test substitute. Production Text
// serves as the non-interactive trigger sibling in the second scenario. Fixtures load
// from AppContext.BaseDirectory, never from the checkout.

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
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;

internal static class ModalTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private const double ViewportWidth = 640;
    private const double ViewportHeight = 480;

    [CardTest("Modal")]
    internal static async Task RunAsync(StackPanel panel)
    {
        await PinnedTriggerAsync(panel);
        await LabelTriggerAsync(panel);
    }

    // Mirrors conformance/core/adapter_conformance.yaml modal_open_shows_content:
    // the trigger child mounts first, the gesture dispatches the pinned event, and
    // the content child appears inside the dialog. Then card-local safety and teardown.
    private static async Task PinnedTriggerAsync(StackPanel panel)
    {
        var peer = new RecordingPeer();
        using var router = CardHarness.Create(panel, "Modal", Modal.Factory,
            new Dictionary<string, ComponentFactory> { ["Button"] = ButtonStub },
            new VersionOneHost { Peer = peer, AllowDisclosure = (_, _) => true });
        var errors = new List<string>();
        router.VersionedError += errors.Add;
        VersionedSurface? surface = null;
        router.VersionedCreated += current => { surface = current; panel.Children.Add(current.Root); };
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        router.PushFixture(Fixture("modal_open.jsonl"));
        panel.UpdateLayout();
        var created = surface ?? throw new InvalidOperationException("surface not created");
        var trigger = (Button)((Border)created.Root).Child;
        var body = created.Tree!.Children[1];
        Check(body.DefinitionId == "modal_body" && body.View.XamlRoot is null && errors.Count == 0,
            "initial state mounts the trigger and keeps content detached");
        Check(Descendants<TextBlock>(trigger).Single(t => t.Text == "Open Details").IsLoaded, "trigger text visible");
        var triggerPeer = FrameworkElementAutomationPeer.CreatePeerForElement(trigger);
        Console.WriteLine($"MODAL: subject=Modal theme requested={Application.Current.RequestedTheme} actual={panel.ActualTheme} " +
            $"raster={panel.XamlRoot?.RasterizationScale} viewport={panel.ActualWidth}x{panel.ActualHeight} " +
            $"native trigger={trigger.GetType().FullName} uia={triggerPeer.GetName()} focus={trigger.FocusState}");

        // Fixed viewport shared by both captures. Render the mounted trigger itself;
        // a panel render clips to content bounds rather than its own arranged size.
        trigger.Width = ViewportWidth;
        trigger.Height = ViewportHeight;
        panel.UpdateLayout();
        Check(trigger.ActualWidth >= ViewportWidth - 1 && trigger.ActualHeight >= ViewportHeight - 1,
            $"trigger arranged at the viewport, actual={trigger.ActualWidth}x{trigger.ActualHeight}");
        await CaptureAsync(trigger, "trigger.png");

        peer.WaitForAction();
        ((IInvokeProvider)triggerPeer.GetPattern(PatternInterface.Invoke)).Invoke();
        var action = await peer.ActionAsync().WaitAsync(Timeout);
        Console.WriteLine($"MODAL: interaction=automation invoke expected open_modal/adapter_surface/open_btn/context{{}} " +
            $"observed {action.ToJsonString()}");
        Check(action["name"]!.GetValue<string>() == "open_modal" &&
            action["surfaceId"]!.GetValue<string>() == "adapter_surface" &&
            action["sourceComponentId"]!.GetValue<string>() == "open_btn" &&
            action["context"] is JsonObject { Count: 0 }, "pinned event contract");

        await WaitAsync("content connected", () => body.View.XamlRoot is { });
        var dialog = await WaitForDialogAsync(body.View);
        Check(dialog.CloseButtonText == RendererStrings.Get("A2UI_ModalClose") && (string?)dialog.Title == string.Empty,
            "dialog title empty and close label localized");
        dialog.Width = ViewportWidth;
        dialog.Height = ViewportHeight;
        panel.UpdateLayout();
        await WaitAsync("dialog arranged", () => dialog.ActualWidth >= ViewportWidth - 1 && dialog.ActualHeight >= ViewportHeight - 1);
        await WaitAsync("content visible", () => Descendants<TextBlock>(dialog).Any(t => t.Text == "Modal dialog content" && t.IsLoaded));
        Check(ReferenceEquals(dialog.Content, body.View), "the dialog hosts the mounted content");
        Console.WriteLine($"MODAL: native dialog={dialog.GetType().FullName} size={dialog.ActualWidth}x{dialog.ActualHeight} " +
            $"content={body.View.GetType().FullName}");
        await CaptureAsync(dialog, "opened.png");

        // Repeated activation while the dialog is open must not stack a second dialog.
        peer.WaitForAction();
        ((IInvokeProvider)triggerPeer.GetPattern(PatternInterface.Invoke)).Invoke();
        await WaitAsync("second activation dispatched", () => peer.Count == 2);
        Check(ReferenceEquals(FindDialog(body.View), dialog) && errors.Count == 0,
            "repeated activation never stacks dialogs");
        Console.WriteLine($"MODAL: guard interaction=second invoke while open activations={peer.Count} dialog=same");

        var close = FindCloseButton(dialog);
        var closePeer = FrameworkElementAutomationPeer.CreatePeerForElement(close);
        ((IInvokeProvider)closePeer.GetPattern(PatternInterface.Invoke)).Invoke();
        await WaitAsync("focus return", () => trigger.FocusState != FocusState.Unfocused);
        await WaitAsync("closed dialog released", () => !dialog.IsLoaded && dialog.Content == null);
        Console.WriteLine($"MODAL: close uia={closePeer.GetName()} interaction=close button focus={trigger.FocusState} " +
            $"contentRoot={body.View.XamlRoot is not null} find={(FindDialog(body.View) is null ? "none" : "present")} " +
            $"dialogLoaded={dialog.IsLoaded} vis={dialog.Visibility} size={dialog.ActualWidth}x{dialog.ActualHeight}");

        peer.WaitForAction();
        ((IInvokeProvider)triggerPeer.GetPattern(PatternInterface.Invoke)).Invoke();
        var escapeDialog = await WaitForDialogAsync(body.View);
        escapeDialog.Width = ViewportWidth;
        escapeDialog.Height = ViewportHeight;
        panel.UpdateLayout();
        await WaitAsync("Escape target loaded", () => escapeDialog.IsLoaded &&
            escapeDialog.ActualWidth >= ViewportWidth - 1 && escapeDialog.ActualHeight >= ViewportHeight - 1);
        var target = FindCloseButton(escapeDialog);
        Check(target.Focus(FocusState.Keyboard), "focus inside dialog");
        await CaptureAsync(escapeDialog, "before.png");
        await CardKeyboard.PressAsync(target, Windows.System.VirtualKey.Escape);
        await WaitAsync("Escape dismisses and restores focus", () => !escapeDialog.IsLoaded &&
            escapeDialog.Content == null && trigger.FocusState != FocusState.Unfocused);
        await CaptureAsync(trigger, "after.png");
        Check(peer.Count == 3, "Escape sends no extra action");
        Console.WriteLine($"MODAL: Escape dismissed focus={trigger.FocusState} expected actions=3 observed={peer.Count}");

        // Reopen proves the open lifetime, then deletion while open closes the dialog.
        Console.WriteLine("MODAL: reopen invoke");
        peer.WaitForAction();
        ((IInvokeProvider)triggerPeer.GetPattern(PatternInterface.Invoke)).Invoke();
        Console.WriteLine("MODAL: reopen invoked");
        // XamlRoot persists on the content after a close, so detect the reopened dialog
        // by its attachment instead.
        var reopened = await WaitForDialogAsync(body.View);
        Check(!ReferenceEquals(dialog, reopened), "reopen creates one fresh dialog");

        // Deletion closes the dialog and detaches every subscription. The dialog element
        // leaves the visual tree; the content view may keep a stale XamlRoot.
        router.Push("""{"version":"1.0","deleteSurface":{"surfaceId":"adapter_surface"}}""");
        await WaitAsync("dialog closed on delete", () => FindDialog(body.View) is null && !reopened.IsLoaded);
        Check(panel.Children.Count == 0 && created.Data.SubscriptionCount == 0 && errors.Count == 0, "delete teardown");
        Console.WriteLine($"MODAL: reopened then deleted, views=0 subscriptions={created.Data.SubscriptionCount}");
        var dispatched = peer.Count;
        try { ((IInvokeProvider)triggerPeer.GetPattern(PatternInterface.Invoke)).Invoke(); }
        catch (Exception error) { Console.WriteLine("MODAL: detached trigger peer " + error.GetType().Name); }
        Check(peer.Count == dispatched && FindDialog(body.View) is null, "detached trigger stays inert");
        router.ResetAll();
        Check(panel.Children.Count == 0, "reset");
    }

    // Card-local scenario: a non-interactive trigger reuses the 0.8 wrapper, the bound
    // content refreshes while open, and deletion closes the dialog.
    private static async Task LabelTriggerAsync(StackPanel panel)
    {
        using var router = CardHarness.Create(panel, "Modal", Modal.Factory,
            new Dictionary<string, ComponentFactory>(), new VersionOneHost());
        var errors = new List<string>();
        router.VersionedError += errors.Add;
        VersionedSurface? surface = null;
        router.VersionedCreated += current => { surface = current; panel.Children.Add(current.Root); };
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        router.PushFixture(Fixture("modal_label.jsonl"));
        panel.UpdateLayout();
        var created = surface ?? throw new InvalidOperationException("label surface not created");
        var wrapper = (Button)((Border)created.Root).Child;
        Check(wrapper.Content is TextBlock { Text: "Open via label" } && wrapper.Padding.Left == 0 &&
            wrapper.HorizontalContentAlignment == HorizontalAlignment.Stretch && errors.Count == 0,
            "non-interactive trigger reuses the 0.8 wrapper");
        var body = created.Tree!.Children[1];
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(wrapper);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
        var dialog = await WaitForDialogAsync(body.View);
        await WaitAsync("label content visible", () => Descendants<TextBlock>(dialog).Any(t => t.Text == "Dialog body"));
        router.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"label_surface","path":"/body","value":"Reactive body"}}""");
        await WaitAsync("reactive content", () => Descendants<TextBlock>(dialog).Any(t => t.Text == "Reactive body"));
        Console.WriteLine("MODAL: model update expected 'Reactive body' observed in the open dialog");
        router.Push("""{"version":"1.0","deleteSurface":{"surfaceId":"label_surface"}}""");
        await WaitAsync("label dialog closed", () => FindDialog(body.View) is null);
        Check(panel.Children.Count == 0 && created.Data.SubscriptionCount == 0 && errors.Count == 0, "label teardown");
        router.ResetAll();
        Console.WriteLine("PASS: modal trigger slots, dialog lifecycle, focus return, guard, deletion and reactive content");
    }

    // Named test substitute for the sibling Button: a native button hosting the child
    // view that dispatches the definition action on click, like the real Button card.
    private static ComponentFactory ButtonStub => new(def => def["child"] is JsonValue && def["action"] is JsonObject,
        def => [def["child"]!.GetValue<string>()],
        (def, mount) =>
        {
            // Opaque fill so the mounted trigger is visible in the capture; the real
            // Button card will supply its own themed chrome.
            var button = new Button
            {
                Content = mount.Children.Single().View,
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.DimGray),
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White),
            };
            void Clicked(object sender, RoutedEventArgs args) => _ = mount.InvokeAsync(def["action"]!.AsObject());
            button.Click += Clicked;
            mount.Own(new RendererCleanup(() => button.Click -= Clicked));
            return button;
        });

    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Modal", name));

    private static ContentDialog? FindDialog(DependencyObject start)
    {
        for (var current = VisualTreeHelper.GetParent(start); current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is ContentDialog dialog) return dialog;
        return null;
    }

    internal static async Task<ContentDialog> WaitForDialogAsync(FrameworkElement content)
    {
        ContentDialog? dialog = null;
        await WaitAsync("content hosted in a dialog", () => (dialog = FindDialog(content)) != null);
        return dialog!;
    }

    private static async Task CaptureAsync(FrameworkElement element, string name)
    {
        var scale = element.XamlRoot?.RasterizationScale ?? 1;
        var expectedWidth = (int)Math.Round(element.ActualWidth * scale);
        var expectedHeight = (int)Math.Round(element.ActualHeight * scale);
        Console.WriteLine($"CAPTURE: {name} element={element.GetType().Name} size={element.Width}x{element.Height} " +
            $"actual={element.ActualWidth}x{element.ActualHeight} desired={element.DesiredSize.Width}x{element.DesiredSize.Height} scale={scale}");
        // The composition layer can lag the UI thread layout; retry until the render
        // matches the mounted element's actual size.
        for (var attempt = 1; ; attempt++)
        {
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(element);
            Console.WriteLine($"IMAGE: {name} attempt={attempt} {bitmap.PixelWidth}x{bitmap.PixelHeight} actual={element.ActualWidth}x{element.ActualHeight}");
            if (bitmap.PixelWidth == expectedWidth && bitmap.PixelHeight == expectedHeight)
            {
                if (Environment.GetEnvironmentVariable("A2UI_TEST_IMAGES") is { Length: > 0 } directory)
                {
                    // Only export known synthetic states, never arbitrary model strings or the desktop.
                    var file = Path.Combine(directory, name);
                    using var stream = File.Create(file).AsRandomAccessStream();
                    var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                    encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                        (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
                    await encoder.FlushAsync();
                }
                return;
            }
            if (attempt >= 30) throw new InvalidOperationException($"{name} render mismatch: want {expectedWidth}x{expectedHeight}");
            element.UpdateLayout();
            await Task.Delay(100);
        }
    }

    private static Button FindCloseButton(ContentDialog dialog)
    {
        var close = RendererStrings.Get("A2UI_ModalClose");
        var buttons = Descendants<Button>(dialog).ToArray();
        var names = new List<string>();
        foreach (var button in buttons)
        {
            var name = FrameworkElementAutomationPeer.CreatePeerForElement(button)?.GetName();
            names.Add(name ?? "<null>");
            if (name == close) return button;
        }
        foreach (var button in buttons)
            if (Descendants<TextBlock>(button).Any(text => text.Text == close)) return button;
        throw new InvalidOperationException($"close button not found among {buttons.Length}: {string.Join(",", names)}");
    }

    internal static async Task WaitAsync(string what, Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.Add(Timeout);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new InvalidOperationException("timed out: " + what);
            await Task.Delay(25);
        }
    }

    internal static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }

    private sealed class RecordingPeer : IVersionOnePeer
    {
        private readonly List<JsonObject> _actions = [];
        private TaskCompletionSource<JsonObject>? _pending;
        internal int Count => _actions.Count;
        internal void WaitForAction() => _pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task<JsonObject> ActionAsync() => _pending?.Task ?? throw new InvalidOperationException("no pending action");
        public bool TrySend(JsonObject envelope, JsonObject? metadata)
        {
            if (envelope["action"] is JsonObject action)
            {
                _actions.Add(action);
                _pending?.TrySetResult(action);
            }
            return true;
        }
    }
}