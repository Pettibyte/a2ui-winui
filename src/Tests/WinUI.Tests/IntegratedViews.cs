// Replay original view scenarios with the production router. A2UI_CARD=Integrated selects this lane.
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using static ModalTests;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

internal sealed class IntegratedViews(StackPanel panel) : IVersionOnePeer
{
    private readonly List<JsonObject> _sent = [];
    private readonly List<string> _errors = [];
    private readonly List<Uri> _opens = [];
    private readonly ImageTests.StubServer _images = new();
    private FrameworkElement? _gesture;
    private VersionedSurface? _surface;
    private VersionedSurface Surface => _surface ?? throw new InvalidOperationException("No active surface: " + string.Join(',', _errors));
    private MountedComponent Root => Surface.Tree ?? throw new InvalidOperationException("No root: " + string.Join(',', _errors));
    private string? _callId;

    public bool TrySend(JsonObject envelope, JsonObject? metadata)
    {
        if (envelope["action"] != null && Surface.Context.Sync)
        {
            var model = metadata?["a2uiRendererDataModel"];
            Check((string?)model?["version"] == "1.0" && model!["surfaces"]!.AsObject().Count == 1 &&
                JsonNode.DeepEquals(model["surfaces"]![Surface.Id], Surface.Data.Read("/")), "scoped model disclosure");
        }
        _sent.Add(envelope.DeepClone().AsObject());
        return true;
    }

    [CardTest("Integrated")]
    internal static async Task SelectedAsync(StackPanel panel)
    {
        var corpus = Environment.GetEnvironmentVariable("A2UI_CORPUS") ?? throw new InvalidOperationException("Missing corpus");
        Check(await RunAsync(panel, corpus), "Integrated view failures");
        Check(IntegratedChecks.Run(panel, corpus), "Integrated check failures");
    }

    internal static async Task<bool> RunAsync(StackPanel panel, string corpus)
    {
        var wire = File.ReadAllBytes(System.IO.Path.Combine(corpus, "conversations.json"));
        var transcripts = JsonNode.Parse(wire)!["conversations"]!;
        bool passed = true;
        foreach (var (ordinal, digest, suite, test) in IntegrationEvidence.Cases(corpus, "mounted"))
        {
            if ((string?)test["action"] == "validate") continue;
            try
            {
                if (test["turns"] != null)
                {
                    foreach (var mode in new[] { "direct_json/single", "direct_json/stream", "express/single", "express/stream" })
                    {
                        await new IntegratedViews(panel).ReplayAsync(test, transcripts[suite]!["parsed"]![mode]!.AsArray());
                        NativeEvidence.Emit(new Receipt.Transcript((string)test["name"]!, mode, test["turns"]!.AsArray().Count));
                    }
                }
                else await new IntegratedViews(panel).ReplayAsync(test, null);
                NativeEvidence.Emit(new Receipt.Whole(ordinal, digest, "passed"));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"VIEW FAILURE: {test["name"]}: {ex}");
                NativeEvidence.Emit(new Receipt.Whole(ordinal, digest, "failed"));
                passed = false;
                if (panel.Children.Count != 0) throw;
            }
        }
        NativeEvidence.Emit(new Receipt.Conversations(Convert.ToHexStringLower(SHA256.HashData(wire))));
        return passed;
    }

    private static void Check(bool ok, string context)
    {
        if (!ok) throw new InvalidOperationException(context);
    }

    private async Task ReplayAsync(JsonObject test, JsonArray? transcript)
    {
        using var handler = _images;
        var mediaCase = (string?)test["name"] == "media_components_bind_url_and_name";
        if (mediaCase)
        {
            // Distinct decoded widths detect stale pixels even if the right URL was requested.
            handler.Colors["https://example.com/banner-v1.png"] = await ImageTests.PngAsync(40, 120, 180, 64);
            handler.Colors["https://example.com/banner-v2.png"] = await ImageTests.PngAsync(180, 120, 40, 48);
        }
        using var media = mediaCase
            ? MediaResolver.Create(new PermissiveUrlSecurityPolicy(), null, handler)
            : new MediaResolver(null, handler);
        using var router = A2UIRouter.CreateWithResolver(panel.DispatcherQueue, media);
        router.EnableVersionOne(new()
        {
            ShowInitialFallbacks = true,
            Peer = this, AllowDisclosure = (_, _) => true, AllowModelSync = _ => transcript != null,
            HasUserActivation = view => view == _gesture && view.XamlRoot == panel.XamlRoot,
            OpenUrl = uri => { _opens.Add(uri); return true; },
        });
        if ((bool?)test["strictMode"] == false) router.Validation = new(IgnoreLegacyTheme: true);
        var catalog = router.Catalog!;
        if (test["catalogs"]?[0] is JsonObject extra)
        {
            var id = (string)extra["catalogId"]!;
            catalog.AddSchema(CatalogSchema.Read(extra));
            if (extra["components"] != null)
                catalog.Register(id, "StatusBadge", new(d => d.ContainsKey("badgeText"), _ => [], (def, mount) =>
                {
                    var badge = new TextBlock();
                    mount.BindProperty("badgeText", def["badgeText"], v => badge.Text = MountedComponent.Display(v));
                    return badge;
                }));
            else router.DeclareAgentFunction(id, "lookupAccount", args => (string?)args["accountId"] == "acc-123");
        }
        ActionTests.RegisterCounter(catalog);
        router.VersionedCreated += view => { _surface = view; panel.Children.Add(view.Root); };
        router.SurfaceDeleted += (_, _) => { panel.Children.Clear(); _surface = null; };
        router.VersionedError += _errors.Add;
        router.Session!.EvaluationFailed += (code, message) => _errors.Add(code + ":" + message);
        try
        {
            if (transcript != null) await ConversationAsync(router, test["turns"]!.AsArray(), transcript);
            else if (test["assertions"] != null)
            {
                foreach (var step in test["steps"] as JsonArray ?? new JsonArray(test.DeepClone()))
                {
                    Push(router, step!["messages"]!.AsArray());
                    Accessibility(step["assertions"]!["accessibilityTree"]!.AsObject());
                }
            }
            else foreach (var step in test["steps"]!.AsArray()) await StepAsync(router, step!);
            Check(_errors.Count == 0 && _sent.Count == 0, "unexpected errors or messages: " + string.Join(',', _errors));
        }
        finally
        {
            var previous = _surface;
            router.ResetAll();
            Check(_surface == null && panel.Children.Count == 0 && previous?.Tree == null &&
                previous?.Data.SubscriptionCount is null or 0 && router.Session!.PendingCount == 0, "teardown");
        }
    }

    private void Push(A2UIRouter router, IEnumerable<JsonNode?> messages)
    {
        foreach (var message in messages)
        {
            var copy = message!.DeepClone();
            if (copy["agentFunctionResponse"] is JsonObject reply)
            {
                Check(_callId != null && (string?)reply["functionCallId"]?["$ref"] == "lastCallId", "missing correlation");
                reply["functionCallId"] = _callId;
            }
            router.Push(copy.ToJsonString());
        }
        panel.UpdateLayout();
    }

    private async Task ConversationAsync(A2UIRouter router, JsonArray turns, JsonArray transcript)
    {
        Check(turns.Count == transcript.Count, "turn count");
        for (int i = 0; i < turns.Count; i++)
        {
            var turn = turns[i]!;
            Check(JsonNode.DeepEquals(turn["expectWire"], transcript[i]), "parsed wire");
            Push(router, transcript[i]!.AsArray().SelectMany(part => part!["a2ui"]?.AsArray() ?? []));
            await TreeAsync(Root, turn["expectViewTree"]![Surface.Id]!);
            foreach (var op in turn["uiOps"]?.AsArray() ?? [])
            {
                Check((string?)op!["surfaceId"] == Surface.Id, "operation target");
                await InteractAsync(op);
            }
            if (turn["expectDataModel"] is { } models)
                Check(JsonNode.DeepEquals(models[Surface.Id], Surface.Data.Read("/")), "edited model");
            Outbound(turn["expectOutbound"]?.AsArray() ?? []);
            Check(_errors.Count == 0, "unexpected conversation errors");
        }
    }

    private async Task StepAsync(A2UIRouter router, JsonNode step)
    {
        var previous = _surface;
        var prior = previous?.Tree;
        var first = prior?.Children.FirstOrDefault();
        var old = prior?.Children.FirstOrDefault(c => c.DefinitionId == "old_child");
        switch ((string?)step["op"])
        {
            case "process_messages":
                Push(router, step["messages"]!.AsArray());
                if (_surface?.Tree?.View is TabView)
                    await WaitAsync("first tab loaded", () => Root.Children[0].View.IsLoaded);
                if (step["messages"]![0]!["agentFunctionResponse"] != null)
                    await WaitAsync("correlated failure", () => _sent.Count == 1);
                break;
            case "unmount_surface": router.ResetAll(); break;
            default: await InteractAsync(step); break;
        }
        if (step["expectSameViewIdentity"] is JsonArray same)
        {
            foreach (var path in same)
                Check((string?)path switch
                {
                    "root" => prior?.View == Root.View,
                    "root/children/0" => first?.View == Root.Children[0].View,
                    _ => false,
                }, "view identity " + path);
        }
        if (step["expectNewViewIdentity"] != null)
            Check(first!.View != Root.Children[0].View && !first.WriteProperty("value", "stale"), "replacement");
        if (step["expectDisposedNodes"] != null)
        {
            Check(old != null && !old.Write("/old", "late") && !Visit(Root).Contains(old), "old node detached");
            await WaitAsync("old node unloaded", () => !old!.View.IsLoaded);
        }
        if (step["expectActiveSubscriptions"] is { } count)
            Check(_surface == null && previous!.Tree == null && previous.Data.SubscriptionCount == (int)count && panel.Children.Count == 0, "unmount");
        if (step["expectViewTree"] is { } tree) await TreeAsync(Root, tree);
        if (step["expectDataModel"] is { } model) Check(JsonNode.DeepEquals(model, Surface.Data.Read("/")), "model");
        if (step["expectAccessibilityTree"] is JsonObject accessibility) Accessibility(accessibility);
        if (step["expectThemeAbsent"] != null)
        {
            var before = Find("body_text").View;
            var plain = step["messages"]!.DeepClone().AsArray();
            plain[0]!["createSurface"]!.AsObject().Remove("theme");
            var theme = before.ActualTheme;
            router.ResetAll();
            Push(router, plain);
            await TreeAsync(Root, step["expectViewTree"]!);
            Check(Find("body_text").View.ActualTheme == theme, "legacy theme changed rendering");
        }
        if (step["expectActions"] is JsonArray actions)
        {
            var actual = new JsonArray();
            foreach (var item in _sent.Where(x => x["action"] != null))
            {
                var body = item["action"]!.DeepClone().AsObject();
                Check(DateTimeOffset.TryParse((string?)body["timestamp"], out _), "timestamp");
                body.Remove("timestamp");
                actual.Add(body);
            }
            Check(JsonNode.DeepEquals(actions, actual), "action payload");
        }
        if (step["expectOutbound"] is JsonArray envelopes) Outbound(envelopes);
        else if (step["expectActions"] != null && Root.View is Button && Root.Children.Count == 2)
        {
            Check(_sent.Count == 1 && _sent.Single().ContainsKey("action"), "modal event");
            _sent.Clear();
        }
        if (step["expectErrors"] is JsonArray faults)
        {
            Check(faults.Count == _errors.Count, "error count");
            for (var i = 0; i < faults.Count; i++)
            {
                var error = faults[i]!;
                Check((string?)error["surfaceId"] == Surface.Id &&
                    (error["code"] == null || _errors[i].Split(':')[0] == (string?)error["code"]) &&
                    (error["message"] == null || _errors[i].Contains((string)error["message"]!)), "local diagnostic");
            }
            _errors.Clear();
        }
        if (step["expectErrors"] is JsonArray { Count: > 0 } expectedErrors &&
            (string?)expectedErrors[0]!["code"] == "UNKNOWN_COMPONENT_TYPE")
            VerifyRecovery(router, step);
    }

    private void VerifyRecovery(A2UIRouter router, JsonNode step)
    {
        Check(Surface.Definitions.Count == 0 && Surface.Data.SubscriptionCount == 0 && !Root.Write("/late", true),
            "inert layout granted state");
        var update = new JsonObject { ["version"] = "1.0", ["updateComponents"] = new JsonObject
        {
            ["surfaceId"] = Surface.Id,
            ["components"] = JsonNode.Parse("""[{"id":"root","component":"Text","text":"Recovered"}]"""),
        } };
        Push(router, [update]);
        var recovered = Root;
        Check(recovered.View is TextBlock { Text: "Recovered" }, "valid update after fallback");
        var bad = step["messages"]![0]!["createSurface"]!["components"]!.DeepClone().AsArray();
        update["updateComponents"]!["components"] = bad;
        foreach (var code in new[] { "VALIDATION_FAILED", "INTEGRITY_ERROR" })
        {
            Push(router, [update]);
            Check(Root == recovered && Surface.Definitions.Count == 1 && _errors.Single() == code &&
                (string?)_sent.Single()["error"]?["code"] == code, "atomic rollback " + code);
            _errors.Clear();
            _sent.Clear();
            if (code == "VALIDATION_FAILED")
            {
                bad.RemoveAt(1);
                bad[0]!["children"]!.AsArray().RemoveAt(0);
            }
        }
        Console.WriteLine("RECOVERY: inert placeholders, valid mount, unknown and cycle replacements rolled back");
    }

    private void Outbound(JsonArray envelopes)
    {
        Check(_sent.Count == envelopes.Count, $"expected {envelopes.Count} messages, got {_sent.Count}");
        for (int i = 0; i < envelopes.Count; i++)
        {
            var expected = envelopes[i]!.DeepClone();
            var actual = _sent[i];
            if (expected["action"]?["timestamp"] != null)
            {
                Check(DateTimeOffset.TryParse((string?)actual["action"]?["timestamp"], out _), "action timestamp");
                expected["action"]!["timestamp"] = actual["action"]!["timestamp"]!.DeepClone();
            }
            if (expected["callAgentFunction"] != null)
            {
                _callId = (string?)actual["callAgentFunction"]?["functionCallId"];
                Check(!string.IsNullOrEmpty(_callId), "request correlation");
                expected["callAgentFunction"]!["functionCallId"] = _callId;
            }
            if (expected["error"] is JsonObject error)
            {
                if (error.ContainsKey("functionCallId")) error["functionCallId"] = _callId;
                if (error["message"] is JsonObject)
                    error["message"] = (string?)error["code"] switch
                    {
                        "CYCLIC_REFERENCE" => "Circular component reference.",
                        "UNKNOWN_COMPONENT_TYPE" => "Unrecognized component type.",
                        _ => _callId == null ? "openUrl requires user activation." : "Function evaluation failed.",
                    };
                Console.WriteLine("SCOPED ERROR: " + actual.ToJsonString());
            }
            Check(JsonNode.DeepEquals(expected, actual), "outbound payload mismatch");
        }
        _sent.Clear();
    }

    private static IEnumerable<MountedComponent> Visit(MountedComponent node) =>
        new[] { node }.Concat(node.Children.SelectMany(Visit));

    private MountedComponent Find(string id) => Visit(Root).First(node => node.DefinitionId == id);

    private static AutomationPeer Peer(FrameworkElement view) =>
        FrameworkElementAutomationPeer.CreatePeerForElement(view) ?? throw new InvalidOperationException("missing UIA peer " + view.GetType().Name);

    private async Task InteractAsync(JsonNode op)
    {
        var node = Find((string)op["targetNode"]!);
        if ((string?)op["op"] is "user_gesture" or "programmatic_invoke")
        {
            var button = (Button)node.View;
            _gesture = (string?)op["op"] == "user_gesture" && ((bool?)op["userActivation"] ?? true) ? button : null;
            try
            {
                var before = Surface.Data.Revision;
                var opened = _opens.Count;
                ButtonTests.Click(button);
                await WaitAsync("button dispatch", () => _sent.Count > 0 || _opens.Count > opened ||
                    Surface.Data.Revision != before);
                var link = Surface.Definitions[node.DefinitionId]["action"]?["functionCall"];
                if ((string?)link?["@call"] == "openUrl" && _gesture != null)
                    Check(_opens.Count == opened + 1 && _opens.Last() == new Uri((string)link!["args"]!["url"]!), "navigation target");
                else Check(_opens.Count == opened, "unauthorized navigation");
                if ((string?)Surface.Definitions["root"]["component"] == "Modal")
                {
                    var content = Root.Children[1].View;
                    await WaitAsync("modal body", () => content.IsLoaded);
                    Check(ReferenceEquals((await WaitForDialogAsync(content)).Content, content), "modal body host");
                }
            }
            finally { _gesture = null; }
            return;
        }
        Check((string?)op["op"] == "user_input", "unknown operation");
        var input = op["inputValue"]!;
        var revision = Surface.Data.Revision;
        switch (node.View)
        {
            case TextBox or PasswordBox:
                CardKeyboard.ReplaceText(node.View, (string)input!);
                break;
            case CheckBox check:
                ((IToggleProvider)Peer(check).GetPattern(PatternInterface.Toggle)).Toggle();
                break;
            case Slider slider:
                ((IRangeValueProvider)Peer(slider).GetPattern(PatternInterface.RangeValue)).SetValue((double)input);
                break;
            case TabView tabs:
                var tab = (TabViewItem)tabs.TabItems[(int)input];
                ((ISelectionItemProvider)Peer(tab).GetPattern(PatternInterface.SelectionItem)).Select();
                await WaitAsync("selected tab", () => ReferenceEquals(tabs.SelectedItem, tab) && node.Children[(int)input].View.IsLoaded);
                return;
            case StackPanel picker when input is JsonArray:
                var radio = picker.Children.OfType<RadioButton>().Single(r => (string?)r.Tag == (string?)input[0]);
                ((ISelectionItemProvider)Peer(radio).GetPattern(PatternInterface.SelectionItem)).Select();
                break;
            case StackPanel picker:
                var date = Descendants<CalendarDatePicker>(picker).Single();
                var clock = Descendants<TimePicker>(picker).Single();
                var moment = DateTime.Parse((string)input!, CultureInfo.InvariantCulture);
                await PickAsync(date, clock, moment);
                break;
            default: throw new InvalidOperationException("No native input for " + node.DefinitionId);
        }
        await WaitAsync("input " + node.DefinitionId, () => Surface.Data.Revision > revision &&
            JsonNode.DeepEquals(node.ValueOf("value"), input));
        panel.UpdateLayout();
    }

    private static async Task PickAsync(CalendarDatePicker date, TimePicker clock, DateTime moment)
    {
        // CalendarDatePicker exposes Value but its SetValue returns E_NOTIMPL.
        Check(date.Focus(FocusState.Keyboard), "calendar focus");
        await CardKeyboard.PressAsync(date, VirtualKey.Space);
        IEnumerable<T> PopupItems<T>() where T : DependencyObject =>
            VisualTreeHelper.GetOpenPopupsForXamlRoot(date.XamlRoot).SelectMany(p => Descendants<T>(p.Child));
        CalendarViewDayItem? Day() => PopupItems<CalendarViewDayItem>().FirstOrDefault(d => d.Date.Date == moment.Date);
        await WaitAsync("calendar day", () => Day() != null);
        var day = Day()!;
        Check(day.Focus(FocusState.Keyboard), "day focus");
        await CardKeyboard.PressAsync(day, VirtualKey.Enter);
        await WaitAsync("day committed", () => date.Date?.Date == moment.Date && !date.IsCalendarOpen);

        var button = Descendants<Button>(clock).First();
        Check(button.Focus(FocusState.Keyboard), "time focus");
        ButtonTests.Click(button);
        await WaitAsync("time flyout", () => FocusManager.GetFocusedElement(clock.XamlRoot) is LoopingSelector);
        var hour = (LoopingSelector)FocusManager.GetFocusedElement(clock.XamlRoot);
        var initial = hour.SelectedIndex;
        await CardKeyboard.PressAsync(hour, VirtualKey.Down);
        await WaitAsync("hour", () => hour.SelectedIndex != initial);
        var minute = PopupItems<LoopingSelector>().Single(s => s.Items.Count == 60);
        Check(minute.Focus(FocusState.Keyboard), "minute focus");
        for (int i = 0; i < 60 && minute.SelectedIndex != moment.Minute; i++)
        {
            int before = minute.SelectedIndex;
            await CardKeyboard.PressAsync(minute, VirtualKey.Down);
            await WaitAsync("minute", () => minute.SelectedIndex != before);
        }
        await CardKeyboard.PressAsync(minute, VirtualKey.Enter);
        await WaitAsync("time committed", () => clock.Time == moment.TimeOfDay);
    }

    private async Task TreeAsync(MountedComponent node, JsonNode expected)
    {
        var id = node.DefinitionId;
        var view = node.View;
        Check(id == (string?)expected["id"], "slot " + id);
        if ((string?)expected["state"] is "unknown-type" or "cyclic")
        {
            Check(view.Visibility == Visibility.Collapsed && view.ActualWidth == 0 && view.ActualHeight == 0 &&
                node.Children.Count == 0 && !(bool)expected["occupiesLayout"]!, "non-layout placeholder");
            return;
        }
        Check(view.XamlRoot == panel.XamlRoot && panel.XamlRoot != null, "visible slot " + id);
        if ((string?)expected["state"] == "pending")
        {
            Check(view is Border { Child: null }, "pending slot");
            return;
        }
        var type = (string?)expected["type"];
        Check((Surface.Definitions.Count == 0 || type == (string?)Surface.Definitions[id]["component"]) && type switch
        {
            "Column" or "Row" => view is Grid,
            "List" => view is ScrollViewer,
            "Card" => view is Border { Child: not null },
            "Button" or "Modal" => view is Button,
            "Tabs" => view is TabView,
            "Text" or "StatusBadge" => view is TextBlock,
            "TextField" => view is TextBox or PasswordBox,
            "DateTimeInput" or "ChoicePicker" or "AudioPlayer" => view is StackPanel,
            "Slider" => view is Slider,
            "CheckBox" => view is CheckBox,
            "Divider" => view is Rectangle line && ((string?)expected["axis"] == "vertical" ? line.Width == 1 : line.Height == 1),
            "Image" => view is Image or Border,
            "Video" => view is Grid grid && grid.Children.OfType<MediaPlayerElement>().Any(),
            "Icon" => view is FontIcon or Border,
            _ => false,
        }, $"native {id}: {type} vs {view.GetType().Name}");
        if ((expected["text"] ?? expected["badgeText"]) is { } literal)
        {
            var text = (string)literal!;
            Check(view is TextBlock label && label.Text == (text.StartsWith("### ", StringComparison.Ordinal) ? text[4..] : text), "text " + id);
        }
        if (expected["label"] is { } caption)
            Check(view switch
            {
                TextBox field => (string?)field.Header == (string)caption!,
                PasswordBox secret => (string?)secret.Header == (string)caption!,
                _ => Descendants<TextBlock>(view).Any(t => t.Text == (string)caption!),
            }, "label " + id);
        foreach (var key in new[] { "value", "url", "name" })
            if (expected[key] is { } value) Check(JsonNode.DeepEquals(value, node.ValueOf(key)), key + " on " + id);
        // CalendarDatePicker applies its initial date in the mounted Loaded handler.
        if (type == "DateTimeInput") await WaitAsync("loaded " + id, () => view.IsLoaded);
        if (expected["value"] is { } display)
            Check(view switch
            {
                TextBox field => field.Text == (string)display!,
                PasswordBox secret => secret.Password == (string)display!,
                CheckBox box => box.IsChecked == (bool)display,
                Slider slider => slider.Value == (double)display,
                StackPanel picker when type == "ChoicePicker" => picker.Children.OfType<RadioButton>()
                    .Where(r => r.IsChecked == true).Select(r => (string?)r.Tag)
                    .SequenceEqual(display.AsArray().Select(v => (string?)v)),
                StackPanel picker when type == "DateTimeInput" => DateMatches(picker, (string)display!),
                _ => false,
            }, "displayed value on " + id);
        if (expected["name"] is { } iconName)
            Check((string?)iconName == "check" && view is FontIcon { Glyph: "\uE73E" }, "icon glyph on " + id);
        if (expected["url"] is { } imageUrl && type == "Image")
        {
            var image = view as Image ?? Descendants<Image>(view).Single();
            var width = (string?)imageUrl == "https://example.com/banner-v1.png" ? 64 : 48;
            await WaitAsync("image source " + id, () => image.Source is Microsoft.UI.Xaml.Media.Imaging.BitmapImage bitmap &&
                bitmap.PixelWidth == width &&
                _images.Requests.LastOrDefault() == (string)imageUrl!);
        }
        if (expected["url"] is { } url && type is "Video" or "AudioPlayer")
            Check(Descendants<MediaPlayerElement>(view).Single().Source is Windows.Media.Core.MediaSource source &&
                source.Uri == new Uri((string)url!), "player source on " + id);
        if (expected["isValid"] is { } valid)
        {
            Check(!node.Checks.Pending && node.Checks.IsValid == (bool)valid, "validity");
            Check(JsonNode.DeepEquals(expected["validationErrors"], new JsonArray(node.Checks.Errors.Select(e => JsonValue.Create(e.Message)).ToArray())), "blocking errors");
            if (expected["validationResults"] is { } results)
                Check(JsonNode.DeepEquals(results, new JsonArray(node.Checks.Results.Select(r => r.Details.DeepClone()).ToArray())), "results");
            if (expected["hints"] is { } hints)
                Check(JsonNode.DeepEquals(hints, new JsonArray(node.Checks.Results.Where(r => r.Severity == "info").Select(r => JsonValue.Create(r.Message)).ToArray())), "hints");
        }
        if (expected["children"] is not JsonArray children) return;
        var visible = view is TabView tabs ? new[] { node.Children[tabs.SelectedIndex] } :
            node.Children.Where(child => type != "Modal" || child.View.XamlRoot != null).ToArray();
        Check(visible.Length == children.Count, "children " + id);
        for (var i = 0; i < visible.Length; i++) await TreeAsync(visible[i], children[i]!);
    }

    private static bool DateMatches(StackPanel picker, string value)
    {
        var expected = DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);
        return Descendants<CalendarDatePicker>(picker).Single().Date?.Date == expected.Date &&
            (!value.Contains('T') || Descendants<TimePicker>(picker).Single().SelectedTime == expected.TimeOfDay);
    }

    private void Accessibility(JsonObject expectations)
    {
        foreach (var (id, expected) in expectations)
        {
            var node = Find(id);
            var view = node.View;
            Check(view.XamlRoot == panel.XamlRoot, "attached " + id);
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(view);
            var role = peer?.GetAutomationControlType();
            var label = peer?.GetName() ?? AutomationProperties.GetName(view);
            Console.WriteLine($"AUTOMATION: {id} {role} name={label} accessibility={AutomationProperties.GetAccessibilityView(view)}");
            if (expected!["label"] is { } name) Check(label == (string)name!, "name " + id);
            if (expected["description"] is { } help) Check(AutomationProperties.GetHelpText(view) == (string)help!, "help " + id);
            if (expected["live"] is { } live) Check(AutomationProperties.GetLiveSetting(view).ToString().ToLowerInvariant() == (string)live!, "live " + id);
            if (expected["hidden"] is { } hidden)
            {
                Check(AutomationProperties.GetAccessibilityView(view) == ((bool)hidden ? AccessibilityView.Raw : AccessibilityView.Content), "hidden " + id);
                if ((bool)hidden) Check(Visit(node).All(n => AutomationProperties.GetAccessibilityView(n.View) == AccessibilityView.Raw && !n.View.IsTabStop), "hidden focus " + id);
            }
            if (expected["role"] is { } kind)
                Check((string?)kind switch
                {
                    "button" => role == AutomationControlType.Button,
                    "textbox" => role == AutomationControlType.Edit,
                    "checkbox" => role == AutomationControlType.CheckBox,
                    "radiogroup" => role == AutomationControlType.Group && view is StackPanel group &&
                        group.Children.OfType<RadioButton>().Any() && group.Children.OfType<RadioButton>().All(r =>
                            Peer(r).GetAutomationControlType() == AutomationControlType.RadioButton &&
                            Peer(r).GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider),
                    _ => false,
                }, "role " + id);
            if (expected["checked"] is { } state)
                Check(((IToggleProvider)Peer(view).GetPattern(PatternInterface.Toggle)).ToggleState.ToString() == ((bool)state ? "On" : "Off"), "toggle state");
        }
    }
}
