// Isolated Phase 2 CheckBox card checks. Run with A2UI_CARD=CheckBox.
// Subject is the real CheckBoxAdapter factory; Column is a named test substitute and
// Text is the production sibling. Fixtures are read from AppContext.BaseDirectory.
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using A2UI.WinUI.Rendering.Renderers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;

internal static class CheckBoxTests
{
    private static ComponentFactory Column => new(_ => true,
        def => def["children"]!.AsArray().Select(node => node!.GetValue<string>()),
        (_, mount) =>
        {
            var stack = new StackPanel { Orientation = Orientation.Vertical };
            foreach (var child in mount.Children) stack.Children.Add(child.View);
            return stack;
        });

    [CardTest("CheckBox")]
    internal static async Task RunAsync(StackPanel panel)
    {
        var card = JsonNode.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "CheckBox", "checkbox_card.json")))!;
        Check(card["name"]!.GetValue<string>() == "checkbox_isolated_two_way", "fixture identity");
        using var router = CardHarness.Create(panel, "CheckBox", CheckBoxAdapter.Factory,
            new Dictionary<string, ComponentFactory> { ["Column"] = Column });
        var errors = new List<string>();
        router.VersionedError += errors.Add;
        VersionedSurface? surface = null;
        router.VersionedCreated += current => { surface = current; panel.Children.Add(current.Root); };
        router.SurfaceDeleted += (_, id) =>
        {
            if (surface?.Id == id) { panel.Children.Remove(surface.Root); surface = null; }
        };

        router.PushFixture(card["createSurface"]!.ToJsonString());
        Check(errors.Count == 0 && surface != null, "surface created");
        var model = surface!.Data;
        var root = (StackPanel)((Border)surface.Root).Child;
        var agree = (CheckBox)root.Children[0];
        var literal = (CheckBox)root.Children[1];
        var summary = (TextBlock)root.Children[2];
        Check(agree.IsChecked == false && (string?)agree.Content == "Agree"
            && literal.IsChecked == true && summary.Text == "agreed=false", "initial state from bound model");

        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(agree);
        Check(peer.GetAutomationControlType() == AutomationControlType.CheckBox, "checkbox role");
        Check(AutomationProperties.GetName(agree) == "Accept Terms and Conditions", "explicit automation name");
        Console.WriteLine($"CARD CHECKBOX: theme={agree.ActualTheme} " +
            $"scale={surface.Root.XamlRoot?.RasterizationScale} native={agree.GetType().FullName} " +
            $"uia={peer.GetAutomationControlType()} name={AutomationProperties.GetName(agree)}");

        panel.UpdateLayout();
        await CaptureAsync(agree, "initial");

        // A model update applies to the native control and sends no edit back.
        var revision = model.Revision;
        router.PushFixture(card["agree"]!.ToJsonString());
        Check(agree.IsChecked == true && summary.Text == "agreed=true", "model update applied to view");
        Check(model.Revision == revision + 1, "model update sends no edit");

        await CaptureAsync(agree, "before");

        // One user toggle writes once to the originating scope; the dependent view follows.
        revision = model.Revision;
        var toggle = (Microsoft.UI.Xaml.Automation.Provider.IToggleProvider)peer.GetPattern(PatternInterface.Toggle);
        toggle.Toggle();
        var written = model.Read("/form/agreed");
        Check(model.Revision == revision + 1 && written is JsonValue flag && flag.TryGetValue(out bool agreed) && !agreed,
            "one toggle writes false once");
        Check(summary.Text == "agreed=false", "dependent view follows the toggle");

        await CaptureAsync(agree, "after");
        Console.WriteLine($"CHECKBOX: model true no echo; UIA Toggle expected=false observed={written} revisions={model.Revision - revision}");
        // Safety: a literal value is not a live path and never writes.
        revision = model.Revision;
        literal.IsChecked = false;
        Check(model.Revision == revision && literal.IsChecked == false, "literal value is not writable");

        router.Push(card["deleteSurface"]!.ToJsonString());
        Check(surface == null && panel.Children.Count == 0 && model.SubscriptionCount == 0, "teardown releases views and subscriptions");
        agree.IsChecked = true; // A detached control must stay inert.
        Check(model.SubscriptionCount == 0, "detached toggle stays inert");
        Console.WriteLine("TEARDOWN: views=0 subscriptions=0 detached toggle inert");
        Console.WriteLine("PASS: CheckBox role, name, bound label/value, single write, literal safety and teardown");
    }

    private static async Task CaptureAsync(FrameworkElement element, string name)
    {
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        Check(bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0, name + " rendered");
        // Only export known synthetic states of the mounted subject, never the desktop.
        if (Environment.GetEnvironmentVariable("A2UI_TEST_IMAGES") is { Length: > 0 } directory)
        {
            var file = Path.Combine(directory, name + ".png");
            using var stream = File.Create(file).AsRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
            await encoder.FlushAsync();
        }
        Console.WriteLine("PASS: captured " + name);
    }

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }
}