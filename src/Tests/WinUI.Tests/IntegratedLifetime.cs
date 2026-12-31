// A2UI_CARD=IntegratedLifetime exercises production composition without a network peer.
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;

internal static class IntegratedLifetime
{
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }

    [CardTest("IntegratedLifetime")]
    internal static async Task RunAsync(StackPanel panel)
    {
        using var server = new ImageTests.StubServer { Gate = new() };
        using var media = new MediaResolver(null, server);
        media.AllowHost("example.com");
        using var router = A2UIRouter.CreateWithResolver(panel.DispatcherQueue, media);
        router.EnableVersionOne(new() { ShowInitialFallbacks = true });
        var faults = new List<string>();
        router.VersionedError += faults.Add;
        VersionedSurface? mounted = null;
        router.VersionedCreated += s => { mounted = s; panel.Children.Add(s.Root); };
        router.SurfaceDeleted += (_, _) => { mounted = null; panel.Children.Clear(); };
        void Create(string components, JsonObject? model = null)
        {
            router.Push(new JsonObject { ["version"] = "1.0", ["createSurface"] = new JsonObject
            {
                ["surfaceId"] = "reuse", ["catalogId"] = NativeCatalog.Basic, ["components"] = JsonNode.Parse(components),
                ["dataModel"] = model ?? new(),
            } }.ToJsonString());
            panel.UpdateLayout();
        }
        void Reset()
        {
            var old = mounted!;
            router.ResetAll();
            Check(mounted == null && old.Tree == null && old.Data.SubscriptionCount == 0 && !old.Data.Write("/late", true), "teardown");
        }
        Create("""
            [{"id":"root","component":"Column","children":["photo","bad"]},
             {"id":"photo","component":"Image","url":"https://example.com/slow.png"},
             {"id":"bad","component":"Text","text":{"@call":"formatString","args":{"value":"${"}}}]
            """);
        Check(mounted == null && faults.Single() == "VALIDATION_FAILED" && server.Requests.Count == 0, "uncommitted media");
        faults.Clear();
        Create("""
            [{"id":"root","component":"Modal","trigger":"open","content":"body","@accessibility":{"hidden":{"@path":"/hidden"}}},
             {"id":"open","component":"Button","child":"name","action":{"event":{"name":"open"}}},
             {"id":"name","component":"Text","text":"Open"},{"id":"body","component":"Text","text":"Details"}]
            """, new() { ["hidden"] = false });
        var trigger = (Button)mounted!.Tree!.View;
        Check(trigger.IsTabStop && mounted.Data.Write("/hidden", true) && !trigger.IsTabStop &&
            mounted.Data.Write("/hidden", false) && trigger.IsTabStop &&
            Microsoft.UI.Xaml.Automation.AutomationProperties.GetAccessibilityView(trigger) ==
                Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Content, "shared modal trigger visibility");
        Console.WriteLine("MODAL: shared trigger content and keyboard traversal restored after hide/show");
        Reset();
        var rows = new JsonArray();
        for (int i = 0; i < 129; i++) rows.Add(new JsonObject { ["url"] = $"https://example.com/slow{i}.png" });
        Create("""
            [{"id":"root","component":"List","children":{"path":"/rows","componentId":"photo"}},
             {"id":"photo","component":"Image","url":{"@path":"url"}}]
            """, new() { ["rows"] = rows });
        Check(mounted?.Tree?.Children.Count == 129 && server.Requests.Count == 128, $"shared budget: {server.Requests.Count}");
        Reset();
        Check(server.Tokens.All(token => token.IsCancellationRequested), "pending requests cancelled");
        Console.WriteLine("MEDIA: rejected candidate 0 requests; 129 occurrences, 128 loads, all cancelled");

        Create("""
            [{"id":"root","component":"Column","justify":"stretch","children":["missing","card"]},
             {"id":"missing","component":"Future"},{"id":"card","component":"Card","child":"root"}]
            """);
        var grid = (Grid)mounted!.Tree!.View;
        grid.Height = 120;
        panel.UpdateLayout();
        Check(grid.RowDefinitions.Count == 1 && grid.RowDefinitions[0].ActualHeight >= 119 &&
            faults.SequenceEqual(["UNKNOWN_COMPONENT_TYPE", "CYCLIC_REFERENCE"]), "collapsed fallback track");
        Reset();
        faults.Clear();

        Create("""
            [{"id":"root","component":"List","children":{"path":"/rows","componentId":"field"}},
             {"id":"field","component":"TextField","label":"Name","value":{"@path":"name"}}]
            """, JsonNode.Parse("""{"rows":[{"name":"Ada"},{"name":"Lin"}]}""")!.AsObject());
        var second = mounted!.Tree!.Children[1];
        CardKeyboard.ReplaceText(second.View, "Sam");
        await ModalTests.WaitAsync("relative input", () => (string?)mounted.Data.Read("/rows/1/name") == "Sam");
        router.Push("{bad input");
        router.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"reuse","path":"/rows/0/name","value":"Kim"}}""");
        Check(second == mounted.Tree.Children[1] && ((TextBox)second.View).Text == "Sam" &&
            ((TextBox)mounted.Tree.Children[0].View).Text == "Kim", "malformed input or occurrence identity");
        Reset();
        Check(!second.WriteProperty("value", "late"), "stale relative edit");
        Console.WriteLine("REUSE: 2 rows, second edited by scoped keys; malformed input then first updated; stale edit rejected");

        Create("""
            [{"id":"root","component":"Column","children":["first","choice","last"]},
             {"id":"first","component":"TextField","label":"First","value":{"@path":"/first"}},
             {"id":"choice","component":"ChoicePicker","label":"Select","variant":"mutuallyExclusive","value":["x"],
              "options":[{"label":"Alpha","value":"x"}],"@accessibility":{"hidden":{"@path":"/hidden"}}},
             {"id":"last","component":"TextField","label":"Last","value":{"@path":"/last"}}]
            """, new() { ["first"] = "Ada", ["last"] = "Lin", ["hidden"] = true });
        var root = mounted!.Tree!;
        var radio = ModalTests.Descendants<RadioButton>(root.View).Single();
        var first = root.Children[0].View;
        Check(!radio.IsTabStop && Microsoft.UI.Xaml.Automation.AutomationProperties.GetAccessibilityView(radio) == Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw && first.Focus(FocusState.Keyboard), "hidden composite");
        await CardKeyboard.PressAsync(first, VirtualKey.Tab);
        await ModalTests.WaitAsync("keyboard skips hidden composite", () => ReferenceEquals(FocusManager.GetFocusedElement(panel.XamlRoot), root.Children[2].View));
        Check(mounted.Data.Write("/hidden", false) && radio.IsTabStop, "restore focus policy");
        foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
        {
            root.View.RequestedTheme = theme;
            root.View.Width = theme == ElementTheme.Light ? 240 : 360;
            panel.UpdateLayout();
            await ColumnTests.WaitForFrameAsync();
            await ColumnTests.WaitForFrameAsync();
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(root.View);
            Check(root.View.ActualTheme == theme && bitmap.PixelHeight > 0 && root.View.ActualWidth == root.View.Width, "theme layout");
            if (Environment.GetEnvironmentVariable("A2UI_TEST_IMAGES") is { Length: > 0 } dir)
                await TextTests.SaveAsync(bitmap, Path.Combine(dir, $"integrated-{theme}.png"));
            Console.WriteLine($"LAYOUT: {root.View.ActualTheme} {root.View.ActualWidth} DIP scale={panel.XamlRoot.RasterizationScale} pixels={bitmap.PixelWidth}x{bitmap.PixelHeight}");
        }
        Reset();
        NativeEvidence.Emit(new Receipt.Lifetime());
    }
}
