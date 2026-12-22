// Phase 2 TextField card proof. Select with A2UI_CARD=TextField through the coordinator wrapper,
// which also points A2UI_TEST_IMAGES at the evidence run directory. The subject is the real
// production factory. Column and Card are named test substitutes; Text stays the production
// reference. Inputs come from the private fixture under Fixtures/TextField/card.json.
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;

internal static class TextFieldTests
{
    private static readonly TimeSpan ProofTimeout = TimeSpan.FromSeconds(30);

    [CardTest("TextField")]
    internal static async Task RunAsync(StackPanel panel)
    {
        var fixture = JsonNode.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "TextField", "card.json")))!;
        // The capture host renders the TextBox text in the theme text color over a white
        // surface; a light theme keeps the mounted value legible in the bitmap.
        Application.Current.RequestedTheme = ApplicationTheme.Light;
        LogHost(panel);
        Variants(panel, fixture);
        await SnapshotsAsync(panel, fixture);
        await BindingAsync(panel, fixture);
        await NumberAsync(panel, fixture);
        await ChecksAsync(panel);
        await PendingRecoveryAsync(panel);
        await ObscuredAsync(panel);
        await TypeChangeAsync(panel);
        Check(panel.Children.Count == 0, "teardown leaves no mounted views");
    }

    private static void LogHost(StackPanel panel)
    {
        Console.WriteLine($"HOST: theme={panel.ActualTheme} requested={Application.Current.RequestedTheme}");
    }

    private static Dictionary<string, ComponentFactory> Siblings() => new()
    {
        ["Card"] = new(d => d["child"] is JsonValue, d => [d["child"]!.GetValue<string>()],
            (_, mount) => new Border { Child = mount.Children.Single().View }),
        ["Column"] = new(_ => true, d => d["children"]!.AsArray().Select(n => (string)n!), (_, mount) =>
        {
            var stack = new StackPanel();
            foreach (var child in mount.Children) stack.Children.Add(child.View);
            return stack;
        }, ChildTemplate.FromChildren),
    };

    private static string CreateMessage(string surfaceId, JsonNode? dataModel, JsonObject root, string catalog)
    {
        var create = new JsonObject
        {
            ["surfaceId"] = surfaceId,
            ["catalogId"] = catalog,
            ["components"] = new JsonArray(root.DeepClone()),
        };
        if (dataModel != null) create["dataModel"] = dataModel.DeepClone();
        return new JsonObject { ["version"] = "1.0", ["createSurface"] = create }.ToJsonString();
    }

    private static string Delete(string surfaceId) =>
        "{\"version\":\"1.0\",\"deleteSurface\":{\"surfaceId\":\"" + surfaceId + "\"}}";

    private static void Variants(StackPanel panel, JsonNode fixture)
    {
        Console.WriteLine("CARD: variants, placeholder, label and native input scope");
        using var router = CardHarness.Create(panel, "TextField", A2UI.WinUI.Rendering.Renderers.TextField.Factory, Siblings());
        var catalog = (string)fixture["catalogId"]!;
        VersionedSurface? surface = null;
        router.VersionedCreated += s => { surface = s; panel.Children.Add(s.Root); };
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        foreach (var row in fixture["variants"]!.AsArray())
        {
            var name = (string)row!["name"]!;
            router.PushFixture(CreateMessage("variants", null, row["definition"]!.AsObject(), catalog));
            var field = (FrameworkElement)surface!.Tree!.View;
            var expect = row["expect"]!;
            Check(field.GetType().Name == (string?)expect["native"], name + ": native type");
            if (field is TextBox box)
            {
                Check(box.AcceptsReturn == (bool)expect["acceptsReturn"]!, name + ": acceptsReturn");
                Check(box.TextWrapping == Enum.Parse<TextWrapping>((string)expect["wrapping"]!), name + ": wrapping");
                var scope = box.InputScope is { Names.Count: > 0 } ? box.InputScope.Names[0].NameValue.ToString() : "None";
                Check(scope == (string?)expect["scope"], name + ": input scope");
                if (expect["text"] != null)
                {
                    // The WinUI text control normalizes embedded newlines (observed \r\n and \r).
                    // The card still must show the bound value modulo that platform fact.
                    Check(Normalize(box.Text) == Normalize((string?)expect["text"]),
                        name + ": literal value shown");
                }
            }
            var header = field is TextBox headerBox ? headerBox.Header : ((PasswordBox)field).Header;
            Check((string?)header == (string?)expect["header"], name + ": header");
            var placeholder = field is TextBox placeholderBox
                ? placeholderBox.PlaceholderText : ((PasswordBox)field).PlaceholderText;
            Check(expect["placeholderText"] == null
                ? string.IsNullOrEmpty(placeholder)
                : placeholder == (string?)expect["placeholderText"], name + ": placeholder");
            Check(AutomationProperties.GetName(field) == (string?)expect["header"], name + ": automation name from label");
            Console.WriteLine($"PASS: variant {name} native={field.GetType().Name}");
            router.PushFixture(Delete("variants"));
            Check(panel.Children.Count == 0, name + ": teardown");
        }
        router.ResetAll();
    }

    private static async Task NumberAsync(StackPanel panel, JsonNode fixture)
    {
        using var router = CardHarness.Create(panel, "TextField", A2UI.WinUI.Rendering.Renderers.TextField.Factory, Siblings());
        VersionedSurface? surface = null;
        router.VersionedCreated += s => { surface = s; panel.Children.Add(s.Root); };
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        var definition = JsonNode.Parse("""
            {"id":"root","component":"TextField","label":"Amount","variant":"number","value":{"@path":"/amount"},
             "@checks":[{"condition":{"@call":"numeric","args":{"value":{"@path":"/amount"},"min":-10}},"message":"Enter a number."}]}
            """)!.AsObject();
        // Use the complete Basic catalog here: the isolated card catalog omits numeric.
        var errors = new List<string>();
        router.Rejected += fault => errors.Add(fault.Message);
        router.Push(CreateMessage("number", new JsonObject { ["amount"] = "" }, definition, (string)fixture["catalogId"]!));
        if (surface == null) throw new InvalidOperationException("Number rejected: " + string.Join(", ", errors));
        var field = (TextBox)surface.Tree!.View;
        panel.UpdateLayout();
        foreach (var edit in new[] { "-", "-1.", "-1.25", "abc" })
        {
            CardKeyboard.ReplaceText(field, edit);
            Check(await EventuallyAsync(() => (string?)surface.Data.Read("/amount") == edit), "typed string " + edit);
            if (edit is "-1.25" or "abc")
                Check(surface.Tree.Checks.IsValid == (edit == "-1.25"), "numeric validation independent of writing");
        }
        // Exercise a single replacement without taking ownership of the user's clipboard.
        field.SelectAll();
        field.SelectedText = "12x";
        Check(await EventuallyAsync(() => (string?)surface.Data.Read("/amount") == "12x"), "unfiltered replacement");
        await CardKeyboard.PressAsync(field, Windows.System.VirtualKey.Enter);
        Check((string?)surface.Data.Read("/amount") == "12x" && !surface.Tree.Checks.IsValid, "invalid commit preserves the string");
        field.SelectAll();
        await CardKeyboard.PressAsync(field, Windows.System.VirtualKey.Back);
        Check(await EventuallyAsync(() => (string?)surface.Data.Read("/amount") == ""), "clear writes empty string");
        router.PushFixture(Delete("number"));
        Console.WriteLine("PASS: numeric input preserves prefixes, invalid replacements, commit and clear");
    }

    private static async Task BindingAsync(StackPanel panel, JsonNode fixture)
    {
        Console.WriteLine("CARD: two-way binding, dependent refresh, edits without feedback");
        var binding = fixture["binding"]!;
        using var router = CardHarness.Create(panel, "TextField", A2UI.WinUI.Rendering.Renderers.TextField.Factory, Siblings());
        VersionedSurface? surface = null;
        router.VersionedCreated += s => { surface = s; panel.Children.Add(s.Root); };
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        var message = binding["messages"]!.AsArray().Single();
        var surfaceId = message!["createSurface"]!["surfaceId"]!.GetValue<string>();
        router.PushFixture(message.ToJsonString());
        var data = surface!.Data;
        var stack = (StackPanel)((Border)surface.Root).Child;
        var field = (TextBox)stack.Children[0];
        var preview = (TextBlock)stack.Children[1];
        Check(field.Text == "Ada" && preview.Text == "Ada", "initial model and dependent text");
        Check(AutomationProperties.GetName(field) == "Username", "label is the automation name");
        Console.WriteLine("OBSERVE: mounted TextField shows the model value and a dependent Text refreshes");
        var revision = data.Revision;
        var fieldMount = surface.Tree!.Children[0];
        Check(fieldMount.Writable("value"), "bound path is writable");
        field.Text = (string)binding["userInput"]!;
        Check(await EventuallyAsync(() => (string?)data.Read("/username") == binding["userInput"]!.GetValue<string>()),
            "user edit wrote the bound path");
        Console.WriteLine($"OBSERVE: automation name=[{AutomationProperties.GetName(field)}] model after edit=[{data.Read("/username")}]");
        Check(preview.Text == field.Text && data.Revision == revision + 1, "dependent refresh, exactly one write");
        Check(data.Write("/username", (string)binding["modelUpdate"]!), "model update");
        Check(await EventuallyAsync(() => preview.Text == "Ada"), "dependent text followed the model");
        Console.WriteLine($"OBSERVE: model after update=[{data.Read("/username")}] field=[{field.Text}]");
        Check(field.Text == "Ada" && ReferenceEquals(field, stack.Children[0])
            && data.Revision == revision + 2, "model refresh reused the view without a feedback write");
        router.PushFixture(Delete(surfaceId));
        Check(panel.Children.Count == 0 && data.SubscriptionCount == 0, "binding teardown");
        router.ResetAll();
    }

    private static async Task SnapshotsAsync(StackPanel panel, JsonNode fixture)
    {
        Console.WriteLine("CARD: before/after snapshots at one fixed viewport");
        using var router = CardHarness.Create(panel, "TextField", A2UI.WinUI.Rendering.Renderers.TextField.Factory, Siblings());
        VersionedSurface? surface = null;
        router.VersionedCreated += s => { surface = s; panel.Children.Add(s.Root); };
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        var catalog = (string)fixture["catalogId"]!;
        router.PushFixture(CreateMessage("snapshot", null, fixture["snapshot"]!["before"]!.AsObject(), catalog));
        var root = (FrameworkElement)surface!.Root;
        root.Width = 480;
        root.Height = 320;
        root.UpdateLayout();
        await CaptureAsync(root, "before.png");
        router.PushFixture(new JsonObject
        {
            ["version"] = "1.0",
            ["updateComponents"] = new JsonObject
            {
                ["surfaceId"] = "snapshot",
                ["components"] = new JsonArray(fixture["snapshot"]!["after"]!.DeepClone()),
            },
        }.ToJsonString());
        panel.UpdateLayout();
        Check(surface.Tree!.View is TextBox { AcceptsReturn: true, TextWrapping: TextWrapping.Wrap },
            "variant change remounts a new field");
        root.UpdateLayout();
        await CaptureAsync(root, "after.png");
        router.PushFixture(Delete("snapshot"));
        Check(panel.Children.Count == 0, "snapshot teardown");
        router.ResetAll();
    }

    private static async Task CaptureAsync(FrameworkElement element, string name)
    {
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        Check(bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0, name + ": rendered pixels");
        if (Environment.GetEnvironmentVariable("A2UI_TEST_IMAGES") is not { Length: > 0 } directory)
        {
            Console.WriteLine("SNAPSHOT SKIPPED: A2UI_TEST_IMAGES is not set");
            return;
        }
        using var stream = File.Create(Path.Combine(directory, name)).AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
        await encoder.FlushAsync();
        Console.WriteLine($"SNAPSHOT: {name} {bitmap.PixelWidth}x{bitmap.PixelHeight} viewport={element.Width}x{element.Height} scale={bitmap.PixelWidth / (double)element.Width:F2}");
    }

    private static async Task ChecksAsync(StackPanel panel)
    {
        Console.WriteLine("CARD: check states, rule order, blocking and action gating");
        var recorder = new TextFieldRecorder();
        using var router = CardHarness.Create(panel, "TextField", A2UI.WinUI.Rendering.Renderers.TextField.Factory, Siblings(),
            new VersionOneHost { Peer = recorder, AllowDisclosure = (_, _) => true });
        VersionedSurface? surface = null;
        var errors = new List<string>();
        router.VersionedError += errors.Add;
        router.VersionedCreated += s => { surface = s; panel.Children.Add(s.Root); };
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        router.PushFixture("""{"version":"1.0","createSurface":{"surfaceId":"checks","catalogId":"CATALOG","dataModel":{"typed":{"valid":false,"code":"INVALID_EMAIL","message":"Please enter a valid email address (e.g. user@example.com).","severity":"error"},"flag":false,"warn":{"valid":false,"code":"DOMAIN_WARNING","message":"External domain requires approval.","severity":"warning"},"r1":{"valid":false,"code":"INVALID_EMAIL"},"note":"synthetic"},"components":[{"id":"root","component":"Column","children":["typed_field","fallback_field","order_field","warn_field"]},{"id":"typed_field","component":"TextField","label":"Typed","value":"","@checks":[{"condition":{"@path":"/typed"},"message":"Use only if the model has no message."}]},{"id":"fallback_field","component":"TextField","label":"Fallback","value":"","@checks":[{"condition":{"@path":"/flag"},"message":"Must be 18 or older."}]},{"id":"order_field","component":"TextField","label":"Ordered","value":"","@checks":[{"condition":{"@path":"/r1"},"message":"Must be a valid email address."},{"condition":{"@path":"/warn"}},{"condition":{"@path":"/flag"},"message":"Email must be at least 10 characters."}]},{"id":"warn_field","component":"TextField","label":"Warned","value":"","@checks":[{"condition":{"@path":"/warn"}}]}]}}""".Replace("CATALOG", CardHarness.FixtureId));
        if (surface == null) throw new InvalidOperationException("checks surface not created: " + string.Join(',', errors));
        var mounts = surface!.Tree!.Children;
        Check(mounts.Count == 4, "four check owners");
        var typed = mounts[0].Checks;
        Check(!typed.Pending && !typed.IsValid, "typed error blocks");
        Check(typed.Results.Single().Details.ToJsonString() ==
            """{"valid":false,"code":"INVALID_EMAIL","message":"Please enter a valid email address (e.g. user@example.com).","severity":"error"}""",
            "typed details retained");
        Check(typed.Errors.Select(r => r.Message).SequenceEqual(
            ["Please enter a valid email address (e.g. user@example.com)."]), "typed blocking message");
        var fallback = mounts[1].Checks;
        Check(!fallback.IsValid && fallback.Results.Single().Details.ToJsonString() ==
            """{"valid":false,"severity":"error","message":"Must be 18 or older."}""", "boolean falls back to the rule message");
        var ordered = mounts[2].Checks;
        Check(!ordered.IsValid, "errors block");
        Check(ordered.Errors.Select(r => r.Message).SequenceEqual(
            ["Must be a valid email address.", "Email must be at least 10 characters."]), "declaration order in validationErrors");
        Check(ordered.Results.Select(r => (string?)r.Details["code"] ?? string.Empty).SequenceEqual(
            ["INVALID_EMAIL", "DOMAIN_WARNING", string.Empty]), "declaration order and severities in validationResults");
        Check(ordered.Results[1].Severity == "warning" && ordered.Results[1].Details["message"]!.GetValue<string>()
            == "External domain requires approval.", "warning diagnostic retained");
        var warned = mounts[3].Checks;
        Check(warned.IsValid && !warned.Errors.Any() && warned.Results.Single().Severity == "warning",
            "warning and info stay valid and enabled");
        Console.WriteLine("OBSERVE: error blocks, warning/info diagnose without blocking");
        var action = new JsonObject
        {
            ["event"] = new JsonObject
            {
                ["name"] = "edit",
                ["context"] = new JsonObject { ["value"] = new JsonObject { ["@path"] = "/note" } },
            },
        };
        Check(!await mounts[0].InvokeAsync(action), "invalid field denies the action");
        Check(recorder.Sent.Count == 0, "no event while invalid");
        Check(await mounts[3].InvokeAsync(action), "warning-only field allows the action");
        var sent = recorder.Sent.Single()["action"]!.AsObject();
        Check((string?)sent["name"] == "edit" && (string?)sent["sourceComponentId"] == "warn_field"
            && (string?)sent["context"]!["value"] == "synthetic", "event identity and scoped context");
        router.PushFixture(Delete("checks"));
        Check(panel.Children.Count == 0 && surface.Data.SubscriptionCount == 0, "checks teardown");
        router.ResetAll();
    }

    private sealed class TextFieldRecorder : IVersionOnePeer
    {
        internal List<JsonObject> Sent { get; } = [];
        public bool TrySend(JsonObject envelope, JsonObject? metadata)
        {
            Sent.Add(envelope);
            return true;
        }
    }

    private static async Task PendingRecoveryAsync(StackPanel panel)
    {
        Console.WriteLine("CARD: pending checks block, a typed reply settles, data update recovers");
        var recorder = new TextFieldRecorder();
        using var router = CardHarness.Create(panel, "TextField", A2UI.WinUI.Rendering.Renderers.TextField.Factory, Siblings(),
            new VersionOneHost { Peer = recorder, AllowDisclosure = (_, _) => true });
        // Sentinel only: the real email/numeric/length cards own their predicates.
        router.DeclareAgentFunction(CardHarness.FixtureId, "pendingCheck", args => args["value"] is JsonValue);
        VersionedSurface? surface = null;
        router.VersionedCreated += s => { surface = s; panel.Children.Add(s.Root); };
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        router.PushFixture(CreateMessage("pending", JsonNode.Parse("""{"email":"not-an-email"}"""),
            new JsonObject
            {
                ["id"] = "root",
                ["component"] = "TextField",
                ["label"] = "Email",
                ["value"] = new JsonObject { ["@path"] = "/email" },
                ["@checks"] = new JsonArray(new JsonObject
                {
                    ["condition"] = new JsonObject
                    {
                        ["@call"] = "pendingCheck",
                        ["args"] = new JsonObject { ["value"] = new JsonObject { ["@path"] = "/email" } },
                    },
                    ["message"] = "Check failed.",
                }),
            }, CardHarness.FixtureId));
        var mount = surface!.Tree!;
        Check(mount.Checks.Pending && !mount.Checks.IsValid, "pending is not a pass");
        var request = await WaitForCallAsync(recorder);
        var faults = new List<string>();
        router.Rejected += fault => faults.Add(fault.Code + ":" + fault.Message);
        var settled = await ReplyAsync(router, mount, request,
            """{"valid":false,"code":"INVALID_EMAIL","message":"Please enter a valid email address (e.g. user@example.com)."}""");
        Console.WriteLine($"OBSERVE: settled={settled} pending={mount.Checks.Pending} faults={string.Join(';', faults)} pendingCount={router.Session?.PendingCount}");
        Check(settled, "typed reply settles the check");
        Check(!mount.Checks.Pending && !mount.Checks.IsValid &&
            (string?)mount.Checks.Results.Single().Details["code"] == "INVALID_EMAIL", "typed result retained");
        Check(surface.Data.Write("/email", "user@example.com"), "valid data update");
        var next = await WaitForCallAsync(recorder, after: request);
        Check(await ReplyAsync(router, mount, next, """{"valid":true}"""), "recovery reply settles");
        Check(!mount.Checks.Pending && mount.Checks.IsValid && !mount.Checks.Errors.Any()
            && !mount.Checks.Results.Any(r => !r.Valid), "reactive recovery on data update");
        Check(((TextBox)mount.View).Text == "user@example.com", "value followed the model");
        router.PushFixture(Delete("pending"));
        Check(panel.Children.Count == 0 && surface.Data.SubscriptionCount == 0, "pending teardown");
        router.ResetAll();
    }

    private static async Task<bool> EventuallyAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + ProofTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            await Task.Delay(50);
        }
        return condition();
    }

    private static async Task<JsonObject> WaitForCallAsync(TextFieldRecorder recorder, JsonObject? after = null)
    {
        var deadline = DateTime.UtcNow + ProofTimeout;
        while (DateTime.UtcNow < deadline)
        {
            foreach (var envelope in recorder.Sent.ToList())
                if (envelope["callAgentFunction"] != null && !ReferenceEquals(envelope, after))
                    return envelope;
            await Task.Delay(25);
        }
        throw new InvalidOperationException("No agent call observed");
    }

    private static async Task<bool> ReplyAsync(A2UIRouter router, MountedComponent mount, JsonObject call, string value)
    {
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed(A2UI.WinUI.Expressions.CheckState state)
        {
            if (!state.Pending) settled.TrySetResult();
        }
        mount.ChecksChanged += Changed;
        try
        {
            router.PushFixture(new JsonObject
            {
                ["version"] = "1.0",
                ["agentFunctionResponse"] = new JsonObject
                {
                    ["functionCallId"] = call["callAgentFunction"]!["functionCallId"]!.DeepClone(),
                    ["value"] = JsonNode.Parse(value),
                },
            }.ToJsonString());
            return await Task.WhenAny(settled.Task, Task.Delay(ProofTimeout)) == settled.Task;
        }
        finally { mount.ChecksChanged -= Changed; }
    }

    private static async Task ObscuredAsync(StackPanel panel)
    {
        Console.WriteLine("CARD: obscured masks the display without disclosing the secret");
        using var router = CardHarness.Create(panel, "TextField", A2UI.WinUI.Rendering.Renderers.TextField.Factory, Siblings());
        VersionedSurface? surface = null;
        router.VersionedCreated += s => { surface = s; panel.Children.Add(s.Root); };
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        router.PushFixture(CreateMessage("secret", JsonNode.Parse("""{"pin":""}"""),
            new JsonObject
            {
                ["id"] = "root",
                ["component"] = "TextField",
                ["label"] = "Password",
                ["placeholder"] = "Enter password",
                ["variant"] = "obscured",
                ["value"] = new JsonObject { ["@path"] = "/pin" },
            }, CardHarness.FixtureId));
        var field = (PasswordBox)surface!.Tree!.View;
        Console.WriteLine("OBSERVE: obscured field mounted");
        Check(AutomationProperties.GetName(field) == "Password"
            && string.IsNullOrEmpty(AutomationProperties.GetHelpText(field)),
            "the label is the only automation name, never the secret");
        var revision = surface.Data.Revision;
        field.Password = "synthetic";
        // PasswordBox raises PasswordChanged on the dispatcher; poll before asserting.
        Check(await EventuallyAsync(() => (string?)surface.Data.Read("/pin") == "synthetic"),
            "masked edit still binds once to the model");
        Check(surface.Data.Revision == revision + 1, "exactly one write for the masked edit");
        Check(surface.Data.Write("/pin", "fresh"), "model update");
        // A deferred feedback write would surface on the dispatcher; give it a chance, then prove none came.
        await Task.Delay(200);
        Check(surface.Data.Revision == revision + 2, "model refresh never writes the masked value back");
        Check(panel.Children.Count == 1 && Descendants(panel).OfType<PasswordBox>().Count(box => box == field) == 1,
            "one obscured field mounted");
        router.PushFixture(Delete("secret"));
        Check(panel.Children.Count == 0 && surface.Data.SubscriptionCount == 0, "obscured teardown");
        router.ResetAll();
    }

    private static async Task TypeChangeAsync(StackPanel panel)
    {
        Console.WriteLine("CARD: a type change under one id creates a new view identity");
        using var router = CardHarness.Create(panel, "TextField", A2UI.WinUI.Rendering.Renderers.TextField.Factory, Siblings());
        VersionedSurface? surface = null;
        router.VersionedCreated += s => { surface = s; panel.Children.Add(s.Root); };
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        router.PushFixture(new JsonObject
        {
            ["version"] = "1.0",
            ["createSurface"] = new JsonObject
            {
                ["surfaceId"] = "replace",
                ["catalogId"] = NativeCatalog.Basic,
                ["dataModel"] = JsonNode.Parse("""{"note":"Initial"}"""),
                ["components"] = new JsonArray(
                    new JsonObject { ["id"] = "root", ["component"] = "Card", ["child"] = "field" },
                    new JsonObject { ["id"] = "field", ["component"] = "TextField", ["label"] = "Note",
                        ["value"] = new JsonObject { ["@path"] = "/note" } }),
            },
        }.ToJsonString());
        var oldCard = (Border)((Border)surface!.Root).Child;
        var oldField = (TextBox)oldCard.Child;
        Check((string?)surface.Data.Read("/note") == "Initial" && oldField.Text == "Initial", "initial card field");
        oldField.Text = "Typed in TextField";
        Check(await EventuallyAsync(() => (string?)surface.Data.Read("/note") == "Typed in TextField"),
            "typed before the replace");
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"replace","components":[{"id":"field","component":"Text","text":"Now a static label"}]}}""");
        var newCard = (Border)((Border)surface.Root).Child;
        Check(!ReferenceEquals(newCard, oldCard) && !ReferenceEquals(newCard.Child, oldField)
            && newCard.Child is TextBlock { Text: "Now a static label" }, "new view identity replaces the old field");
        Check(!Descendants(panel).Contains(oldCard) && !Descendants(panel).Contains(oldField), "old views detached");
        Check((string?)surface.Data.Read("/note") == "Typed in TextField" && surface.Data.SubscriptionCount == 0,
            "model kept, stale subscriptions gone");
        router.PushFixture(Delete("replace"));
        Check(panel.Children.Count == 0, "replace teardown");
        router.ResetAll();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static string Normalize(string? text) =>
        text?.Replace("\r\n", "\n").Replace('\r', '\n') ?? string.Empty;

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }
}