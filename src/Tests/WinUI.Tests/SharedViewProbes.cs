// A2UI_CARD=SharedViews: replay pinned shared behavior, never a whole native control scenario.
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TextRenderer = A2UI.WinUI.Rendering.Renderers.Text;

internal sealed class SharedViewProbes(StackPanel panel, string name) : IVersionOnePeer
{
    private readonly List<(JsonObject Message, JsonObject? Metadata)> _sent = [];
    private readonly List<SurfaceFault> _faults = [];
    private readonly List<Uri> _opened = [];
    private bool _activated;
    private bool _consent = true;
    private JsonObject? _reviewed;
    private JsonObject? _reviewedMetadata;
    private VersionedSurface? _surface;
    private VersionedSurface Surface => _surface ?? throw new InvalidOperationException($"{name}: no surface ({string.Join(',', _faults.Select(f => f.Code))})");
    private MountedComponent Root => Surface.Tree ?? throw new InvalidOperationException(name + ": no root");

    public bool TrySend(JsonObject envelope, JsonObject? metadata)
    {
        _sent.Add((envelope, metadata));
        return true;
    }

    [CardTest("SharedViews")]
    internal static Task SelectedAsync(StackPanel panel) => RunAsync(panel,
        Environment.GetEnvironmentVariable("A2UI_CORPUS") ?? throw new InvalidOperationException("Missing corpus"));

    internal static async Task RunAsync(StackPanel panel, string corpus)
    {
        var bytes = File.ReadAllBytes(Path.Combine(corpus, "shared_views.json"));
        var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        var rows = JsonNode.Parse(bytes)!.AsArray();
        if (rows.Count != IntegrationEvidence.AcceptedRows("shared_views")) throw new InvalidOperationException("Missing shared view inputs");
        foreach (var row in rows)
        {
            var test = row!["case"]!;
            var probe = new SharedViewProbes(panel, (string)test["name"]!);
            await probe.ReplayAsync(test, digest);
        }
    }

    private void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException($"{name}: {label}");
    }

    private A2UIRouter Create(JsonNode test)
    {
        var host = new VersionOneHost
        {
            Peer = this, AllowModelSync = id => id is "login" or "newsletter-signup" or "restaurants",
            AllowDisclosure = (message, metadata) =>
            {
                _reviewed = message;
                _reviewedMetadata = metadata;
                return _consent;
            },
            HasUserActivation = view => _activated && view.XamlRoot == panel.XamlRoot,
            OpenUrl = url => { _opened.Add(url); return true; },
        };
        // Inert property sinks, not editors. Only the mounted property API can perform a write.
        var sink = new ComponentFactory(_ => true, _ => [], (def, owner) =>
        {
            foreach (var key in new[] { "value", "url", "name", "badgeText" })
                if (def.ContainsKey(key)) owner.BindProperty(key, def[key], _ => { });
            return new Border();
        });
        var siblings = new[] { "TextField", "CheckBox", "ChoicePicker", "Slider", "DateTimeInput", "Image",
            "AudioPlayer", "Video", "Icon", "Divider" }.ToDictionary(key => key, _ => sink);
        siblings["Column"] = siblings["Row"] = TextScenarios.Container;
        siblings["List"] = SlotTests.Repeater;
        var button = new ComponentFactory(_ => true, d => [(string)d["child"]!],
            (_, owner) => new Border { Child = owner.Children.Single().View });
        siblings["Card"] = button;
        siblings["Button"] = name == "accessibility_attributes_and_implicit_label_override"
            ? A2UI.WinUI.Rendering.Renderers.ButtonAdapter.Factory : button;
        siblings["Tabs"] = TextScenarios.Container with { Children = d => d["tabs"]!.AsArray().Select(t => (string)t!["child"]!) };
        siblings["Modal"] = TextScenarios.Container with { Children = d => [(string)d["trigger"]!, (string)d["content"]!] };
        var router = CardHarness.Create(panel, "Text", TextRenderer.Factory, siblings, host,
            mediaPolicy: name == "media_components_bind_url_and_name" ? MediaPolicy.AnyPublicHttps : default);
        if ((bool?)test["strictMode"] == false) router.Validation = new(IgnoreLegacyTheme: true);
        var catalog = router.Catalog!;
        if (test["catalogs"]?[0] is JsonObject custom)
        {
            var id = (string)custom["catalogId"]!;
            catalog.AddSchema(CatalogSchema.Read(custom));
            if (custom["components"] != null) catalog.Register(id, "StatusBadge", sink);
            else router.DeclareAgentFunction(id, "lookupAccount", args => (string?)args["accountId"] == "acc-123");
        }
        ActionTests.RegisterCounter(catalog, CardHarness.FixtureId);
        catalog.Functions.Register(CardHarness.FixtureId, "email", (_, _) => name == "newsletter_signup_round_trip");
        router.VersionedCreated += s => { _surface = s; panel.Children.Add(s.Root); };
        router.SurfaceDeleted += (_, id) => { if (_surface?.Id == id) { panel.Children.Remove(_surface.Root); _surface = null; } };
        router.Rejected += _faults.Add;
        return router;
    }

    private void Push(A2UIRouter router, JsonNode step)
    {
        foreach (var message in step["messages"]!.AsArray()) router.PushFixture(message!.ToJsonString());
        panel.UpdateLayout();
    }

    private static IEnumerable<MountedComponent> Walk(MountedComponent node) =>
        new[] { node }.Concat(node.Children.SelectMany(Walk));

    private MountedComponent Find(string id) => Walk(Root).First(n => n.DefinitionId == id);

    private void Tree(MountedComponent node, JsonNode expected)
    {
        Check(node.DefinitionId == (string?)expected["id"] && node.View.XamlRoot == panel.XamlRoot, "attached slot " + node.DefinitionId);
        if (expected["text"] is { } text)
        {
            var literal = (string)text!;
            var visible = literal.StartsWith("### ", StringComparison.Ordinal) ? literal[4..] : literal;
            Check(node.View is TextBlock block && block.Text == visible, "Text " + node.DefinitionId);
        }
        foreach (var key in new[] { "value", "url", "name" })
            if (expected[key] is { } value) Check(JsonNode.DeepEquals(value, node.ValueOf(key)), key + " on " + node.DefinitionId);
        if (expected["children"] is not JsonArray children) return;
        Check(node.Children.Count == children.Count, "slot count");
        for (var i = 0; i < children.Count; i++) Tree(node.Children[i], children[i]!);
    }

    private void Edit(JsonNode op)
    {
        var source = Find((string)op["targetNode"]!);
        var before = Surface.Data.Revision;
        var value = op["inputValue"];
        Check(source.WriteProperty("value", value) && Surface.Data.Revision == before + 1 &&
            JsonNode.DeepEquals(source.ValueOf("value"), value), "one typed write and refresh");
    }

    private Task<bool> Invoke(JsonNode op)
    {
        var source = Find((string)op["targetNode"]!);
        _activated = (bool?)op["userActivation"] ?? true;
        return source.InvokeAsync(Surface.Definitions[source.DefinitionId]["action"]!.AsObject());
    }

    private void Event(JsonNode step)
    {
        var expected = step["expectOutbound"]!.AsArray().Single()!.DeepClone();
        var message = _sent.Single().Message;
        var timestamp = (string?)message["action"]?["timestamp"];
        Check(DateTimeOffset.TryParse(timestamp, out _), "action timestamp");
        expected["action"]!["timestamp"] = timestamp;
        Check(JsonNode.DeepEquals(expected, message) && expected["action"]!["context"]!.AsObject().Select(p => p.Key)
            .SequenceEqual(message["action"]!["context"]!.AsObject().Select(p => p.Key)), "ordered action and context");
    }

    private async Task ReplayAsync(JsonNode test, string digest)
    {
        using var router = Create(test);
        string[] assertions;
        if (test["turns"] is JsonArray turns)
        {
            await ConversationAsync(router, turns);
            assertions = ["decoded-state", "scoped-edit", "disclosure", "event", "cleanup"];
        }
        else assertions = await AdapterAsync(router, test["steps"]!.AsArray());
        var previous = _surface;
        router.ResetAll();
        Check(_surface == null && panel.Children.Count == 0 && previous?.Tree == null &&
            (previous == null || previous.Data.SubscriptionCount == 0) && router.Session!.PendingCount == 0 && _faults.Count == 0,
            "teardown or unexpected rejection");
        foreach (var assertion in assertions) NativeEvidence.Emit(new Receipt.Shared(name, assertion, digest));
    }

    private async Task<string[]> AdapterAsync(A2UIRouter router, JsonArray steps)
    {
        var first = steps[0]!;
        if (name == "fallback_states_unknown_type_and_cyclic_diagnostics")
        {
            Diagnostics(router, first);
            return ["unknown-diagnostic", "cycle-rollback"];
        }
        Push(router, first);
        var root = Root;
        var data = Surface.Data;
        Check(root.View.XamlRoot != null && root.View.XamlRoot == panel.XamlRoot, "attached root");
        switch (name)
        {
            case "tree_hierarchy_declared_order":
                Tree(root, first["expectViewTree"]!);
                return ["ordered-child-slots"];
            case "progressive_arrival_placeholder_upgrade_in_place":
                var placeholder = (Border)((Border)root.View).Child;
                Check(placeholder.Child == null, "empty placeholder");
                Push(router, steps[1]!);
                Check(root == Root && ((Border)root.View).Child == placeholder && placeholder.Child is TextBlock { Text: "Arrived Safely" }, "late fill");
                return ["late-fill-retains-parent"];
            case "dynamic_repeater_list_insert_delete_reorder_and_index":
                var original = root.Children[0].View;
                for (int i = 0; i < steps.Count; i++)
                {
                    if (i > 0) Push(router, steps[i]!);
                    Tree(Root, steps[i]!["expectViewTree"]!);
                    Check(Root == root && root.Children[0].View == original && root.Children.Select(n => n.View).Distinct().Count() == root.Children.Count,
                        "distinct occurrences and surviving first slot");
                }
                return ["repeat-identity", "relative-index"];
            case "two_way_binding_control_write_updates_dependents":
            case "two_way_binding_inputs_checkbox_choice_slider_datetime":
                var preview = root.Children.Last().View;
                Tree(root, first["expectViewTree"]!);
                foreach (var step in steps.Skip(1))
                {
                    Edit(step!);
                    Check(JsonNode.DeepEquals(step!["expectDataModel"], data.Read("/")) && Root.Children.Last().View == preview, "model and preview identity");
                    Tree(Root, step["expectViewTree"]!);
                }
                var revision = data.Revision;
                var field = root.Children[0];
                var path = (string)Surface.Definitions[field.DefinitionId]["value"]!["@path"]!;
                var initial = first["expectViewTree"]!["children"]![0]!["value"];
                Check(data.Write(path, initial) && data.Revision == revision + 1 && JsonNode.DeepEquals(field.ValueOf("value"), initial),
                    "model update without feedback");
                return name == "two_way_binding_control_write_updates_dependents"
                    ? ["scoped-write", "dependent-refresh"] : ["typed-write-no-feedback"];
            case "media_components_bind_url_and_name":
                Tree(root, first["expectViewTree"]!);
                foreach (var step in steps.Skip(1)) { Push(router, step!); Tree(Root, step!["expectViewTree"]!); }
                Check(root == Root, "reactive media properties");
                return ["reactive-source"];
            case "divider_and_slider_datetime_render":
                Tree(root, first["expectViewTree"]!);
                return ["ordered-child-slots", "bound-values"];
            case "multi_catalog_mixed_surface_rendering":
                Check(root.Children[0].View is TextBlock { Text: "System Status" } &&
                    (string?)root.Children[1].ValueOf("badgeText") == "Operational" &&
                    (string?)Surface.Definitions["custom_badge"]["@catalogId"] == "https://example.com/catalogs/badges/v1/catalog.json", "custom factory alongside Text");
                return ["component-catalog-override"];
            case "accessibility_attributes_and_implicit_label_override":
                var button = Find("explicit_btn");
                var implicitButton = Find("implicit_btn");
                Check(AutomationProperties.GetName(button.View) == "Close Dialog" && AutomationProperties.GetHelpText(button.View) == "Discards unsaved edits" &&
                    AutomationProperties.GetName(implicitButton.View) == "Save Changes" &&
                    button.Children.Single().View is TextBlock { Text: "X" } && implicitButton.Children.Single().View is TextBlock { Text: "Save Changes" }, "explicit override and child sources");
                return ["explicit-name", "label-source"];
            case "validation_results_error_disables_warning_allows":
                var error = Find("email_input").Checks;
                var action = JsonNode.Parse("""{"event":{"name":"probe"}}""")!.AsObject();
                Check(!await Find("email_input").InvokeAsync(action) && _sent.Count == 0, "invalid source cannot act");
                Check(!error.Pending && !error.IsValid && error.Errors.Single().Message == (string?)first["expectViewTree"]!["children"]![0]!["validationErrors"]![0], "blocking failure");
                foreach (var child in root.Children.Skip(1))
                {
                    var key = child.DefinitionId == "nickname_input" ? "/nicknameWarning" : "/phoneInfo";
                    Check(await child.InvokeAsync(action) && (string?)_sent.Single().Message["action"]?["sourceComponentId"] == child.DefinitionId,
                        "nonblocking source can act");
                    _sent.Clear();
                    Check(child.Checks.IsValid && !child.Checks.Errors.Any() && JsonNode.DeepEquals(child.Checks.Results.Single().Details, data.Read(key)), "nonblocking diagnostics");
                }
                return ["error-blocks", "warning-allows"];
            case "action_execution_event_vs_local_function_call":
                Check(await Invoke(steps[1]!), "event");
                Event(steps[1]!);
                _sent.Clear();
                Check(await Invoke(steps[2]!) && _sent.Count == 0 && JsonNode.DeepEquals(data.Read("/"), steps[2]!["expectDataModel"]), "local only");
                return ["ordered-event", "local-only"];
            case "user_activation_gated_function_gesture_vs_programmatic":
                Check(await Invoke(steps[1]!) && _opened.Single() == new Uri("https://example.com") && _sent.Count == 0,
                    "authorized gesture");
                Check(!await Invoke(steps[2]!) && _opened.Count == 1 && _sent.Single().Message["error"]?["surfaceId"]?.ToString() == Surface.Id &&
                    !_sent.Single().Message.ContainsKey("action"), "programmatic invocation refused");
                return ["gesture-policy"];
            case "agent_function_action_failure_reports_expression_error":
                await FailedActionAsync(router, steps);
                return ["error-payload", "no-event-on-failure"];
            case "teardown_unmount_releases_subscriptions":
            case "delete_surface_unmounts_view":
                Tree(root, first["expectViewTree"]!);
                var host = (Border)Surface.Root;
                Check(data.SubscriptionCount > 0, "live Text subscription");
                if (steps[1]!["op"]!.ToString() == "unmount_surface") router.ResetAll();
                else Push(router, steps[1]!);
                Check(host.Child == null && _surface == null && data.SubscriptionCount == 0, "unmounted");
                return name.StartsWith("delete_", StringComparison.Ordinal) ? ["delete-clears-view"] : ["detach-subscriptions"];
            case "type_change_under_same_id_resets_view_state":
                var editor = Find("field");
                Edit(steps[1]!);
                Push(router, steps[2]!);
                Tree(Root, steps[2]!["expectViewTree"]!);
                Check(editor.View != Find("field").View && !editor.WriteProperty("value", "stale") && JsonNode.DeepEquals(data.Read("/"), steps[1]!["expectDataModel"]), "old editor detached");
                return ["replace-occurrence"];
            case "removed_components_release_subscriptions":
                var old = (TextBlock)Find("old_child").View;
                Check(data.SubscriptionCount == 2, "two subscriptions");
                Push(router, steps[1]!);
                Tree(Root, steps[1]!["expectViewTree"]!);
                Check(data.SubscriptionCount == 1 && data.Write("/old", "stale") && old.Text == "Old" && data.Write("/kept", "new") && Find("kept_child").View is TextBlock { Text: "new" }, "only surviving binding refreshes");
                return ["detach-subscriptions"];
            case "tabs_switch_content":
                var stack = (StackPanel)root.View;
                var inactive = (TextBlock)stack.Children[0];
                var index = (int)steps[1]!["inputValue"]!;
                Check(inactive.Text == "First tab content" && stack.Children[index] is TextBlock { Text: "Second tab content" }, "ordered tab slots");
                var firstSlot = root.Children[0];
                firstSlot.BindProperty("probe", JsonNode.Parse("""{"@path":"/probe"}"""), _ => { });
                stack.Children.RemoveAt(0);
                Check(data.Write("/probe", "updated") && Root.Children[0] == firstSlot && firstSlot.View == inactive &&
                    inactive.Text == "First tab content" && (string?)firstSlot.ValueOf("probe") == "updated", "inactive occurrence still live");
                stack.Children.Insert(0, inactive);
                return ["ordered-child-slots", "retain-inactive-state"];
            case "modal_open_shows_content":
                var body = root.Children[1];
                Check(root.Children[0].DefinitionId == "open_btn" && body.View is TextBlock { Text: "Modal dialog content" }, "trigger then content");
                var updates = 0;
                body.Bind(JsonNode.Parse("""{"@path":"/probe"}"""), _ => updates++);
                Check(data.Write("/probe", "live") && updates == 2 && data.SubscriptionCount > 0, "live content binding");
                router.ResetAll();
                Check(data.SubscriptionCount == 0 && !body.Write("/probe", "late"), "content detached");
                return ["trigger-content-slots", "detach-subscriptions"];
            case "v10_theme_dropped_in_permissive_mode_renders_like_none":
                var themed = (TextBlock)Find("body_text").View;
                var theme = themed.ActualTheme;
                var foreground = themed.Foreground;
                var fontSize = themed.FontSize;
                var plain = first.DeepClone();
                plain["messages"]![0]!["createSurface"]!.AsObject().Remove("theme");
                router.ResetAll();
                Push(router, plain);
                var normal = (TextBlock)Find("body_text").View;
                Check(themed.Text == "Theme Independent v1.0" && normal.Text == themed.Text && normal.ActualTheme == theme &&
                    normal.FontSize == fontSize && normal.Foreground == foreground && _sent.Count == 0, "no theme applied");
                return ["ignore-legacy-theme"];
            default: throw new InvalidOperationException(name);
        }
    }

    private void Diagnostics(A2UIRouter router, JsonNode first)
    {
        // Isolate the two faults: atomic schema rejection of the unknown type precedes graph validation.
        Push(router, first);
        Check(_surface == null && _faults.Single() is { Code: "VALIDATION_FAILED", Path: "/components/1/component" } faultUnknown &&
            faultUnknown.Message.Contains("Unrecognized component") && (string?)_sent.Single().Message["error"]?["surfaceId"] == "adapter_surface", "unknown type rejected");
        _faults.Clear();
        router.PushFixture("""{"version":"1.0","createSurface":{"surfaceId":"adapter_surface","catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","components":[{"id":"root","component":"Text","text":"safe"}]}}""");
        var prior = Root;
        var definitions = first["messages"]![0]!["createSurface"]!["components"]!.DeepClone().AsArray();
        definitions.RemoveAt(1);
        definitions[0]!["children"]!.AsArray().RemoveAt(0);
        router.Push(new JsonObject { ["version"] = "1.0", ["updateComponents"] = new JsonObject { ["surfaceId"] = Surface.Id, ["components"] = definitions } }.ToJsonString());
        Check(_faults.Single() is { Code: "INTEGRITY_ERROR" } fault && fault.Message.Contains("Circular") && Root == prior &&
            prior.View is TextBlock { Text: "safe" } && Surface.Definitions.Count == 1, "cycle rollback");
        _faults.Clear();
    }

    private async Task FailedActionAsync(A2UIRouter router, JsonArray steps)
    {
        var root = Root;
        var invocation = Invoke(steps[1]!);
        var request = _sent.Single().Message["callAgentFunction"]!;
        var id = (string)request["functionCallId"]!;
        Check(id.Length > 0 && !invocation.IsCompleted && JsonNode.DeepEquals(request["callFunction"], steps[1]!["expectOutbound"]![0]!["callAgentFunction"]!["callFunction"]), "nested call");
        var response = steps[2]!.DeepClone();
        response["messages"]![0]!["agentFunctionResponse"]!["functionCallId"] = id;
        Push(router, response);
        Check(!await invocation.WaitAsync(TimeSpan.FromSeconds(5)) && Root == root && JsonNode.DeepEquals(Surface.Data.Read("/"), response["expectDataModel"]), "failed action stopped");
        var error = _sent.Last().Message["error"];
        Check(_sent.Count == 2 && _sent.All(item => !item.Message.ContainsKey("action")) && (string?)error?["code"] == "EXPRESSION_ERROR" &&
            (string?)error?["functionCallId"] == id && (string?)error?["message"] == "Function evaluation failed.", "correlated sanitized error only");
    }

    private async Task ConversationAsync(A2UIRouter router, JsonArray turns)
    {
        MountedComponent? previous = null;
        var edits = 0;
        var events = 0;
        foreach (var turn in turns.OfType<JsonObject>())
        {
            Push(router, turn);
            Check(previous == null || !previous.Write("/stale", true), "prior turn detached");
            previous = Root;
            if (turn["messages"]![0]!["createSurface"] is { } creation)
                Check(JsonNode.DeepEquals(creation["dataModel"], Surface.Data.Read("/")), "initial model");
            Tree(Root, turn["expectViewTree"]![Surface.Id]!);
            foreach (var op in turn["uiOps"]?.AsArray() ?? [])
            {
                Check((string?)op!["surfaceId"] == Surface.Id, "operation scope");
                if ((string?)op["op"] == "user_input") { Edit(op); edits++; continue; }
                Check((string?)op["op"] == "user_gesture", "expected gesture");
                if (turn["expectDataModel"] is { } models) Check(JsonNode.DeepEquals(models[Surface.Id], Surface.Data.Read("/")), "edited model");
                var expected = new JsonObject { ["a2uiRendererDataModel"] = new JsonObject
                {
                    ["version"] = "1.0", ["surfaces"] = new JsonObject { [Surface.Id] = Surface.Data.Read("/") },
                } };
                // Synthetic peer only. Refuse the entire payload first, including the complete login model.
                _consent = false;
                _reviewed = null;
                Check(!await Invoke(op) && _sent.Count == 0 && _reviewed?["action"] != null && JsonNode.DeepEquals(expected, _reviewedMetadata), "denied disclosure");
                _consent = true;
                _reviewed = _reviewedMetadata = null;
                Check(await Invoke(op) && JsonNode.DeepEquals(_reviewedMetadata, expected) && JsonNode.DeepEquals(_sent.Single().Metadata, expected) && JsonNode.DeepEquals(_reviewed, _sent.Single().Message), "approved complete metadata");
                Event(turn);
                events++;
                _sent.Clear();
            }
        }
        Check(edits > 0 && events == turns.Count - 1 && _sent.Count == 0 && Surface.Data.SubscriptionCount == 0, "final confirmation and cleanup");
    }
}
