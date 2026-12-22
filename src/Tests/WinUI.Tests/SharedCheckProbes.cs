// A2UI_CARD=SharedChecks with A2UI_CORPUS: original inputs, injected function results, no whole-case credit.
using System.Text.Json.Nodes;
using A2UI.WinUI.Expressions;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Xaml.Controls;
using TextRenderer = A2UI.WinUI.Rendering.Renderers.Text;

internal sealed class SharedCheckProbes(string name, string digest) : IVersionOnePeer
{
    private const string Recovery = "test_validation_result_reactive_recovery_on_data_update";
    private const string InvalidEmail = """
        {"valid":false,"code":"INVALID_EMAIL","message":"Please enter a valid email address (e.g. user@example.com)."}
        """;
    private readonly Queue<JsonObject> _requests = new();
    private readonly List<string> _calls = [];

    public bool TrySend(JsonObject envelope, JsonObject? metadata)
    {
        _requests.Enqueue(envelope);
        return true;
    }

    [CardTest("SharedChecks")]
    internal static Task SelectedAsync(StackPanel panel) =>
        RunAsync(panel, Environment.GetEnvironmentVariable("A2UI_CORPUS") ?? throw new InvalidOperationException("Missing corpus"));

    internal static async Task RunAsync(StackPanel panel, string corpus)
    {
        var bytes = File.ReadAllBytes(Path.Combine(corpus, "shared_calls.json"));
        var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        var cases = JsonNode.Parse(bytes)!.AsArray()
            .Where(r => (string?)r!["suite"] is "core/expressions.yaml" or "core/validation_result.yaml").ToArray();
        if (cases.Length != IntegrationEvidence.AcceptedRows("shared_checks")) throw new InvalidOperationException("Missing shared check inputs");
        foreach (var row in cases)
        {
            var test = row!["case"]!;
            var probe = new SharedCheckProbes((string)test["name"]!, digest);
            await probe.ReplayAsync(panel, test);
        }
    }

    private void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException($"{name}: {label}");
    }

    private async Task ReplayAsync(StackPanel panel, JsonNode test)
    {
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new() { Peer = this, AllowDisclosure = (message, metadata) =>
            name == Recovery && metadata == null && message.ContainsKey("callAgentFunction") });
        var catalog = router.Catalog!;
        var functions = catalog.Functions;
        catalog.Register("basic", "Text", TextRenderer.Factory);
        catalog.Register("basic", "TextField", TextScenarios.CheckOwner);
        catalog.Register("basic", "Column", TextScenarios.Container);
        functions.RegisterBuiltin("basic", "formatString");
        if (name == Recovery)
            router.DeclareAgentFunction("basic", "email", args => args.Count == 1 && args["value"] is JsonValue);
        else
            functions.Register("basic", "email", (_, args) =>
            {
                _calls.Add("email:" + (string?)args["value"]);
                return JsonNode.Parse(name == "test_validation_result_dynamic_object_return" ? InvalidEmail :
                    """{"valid":false,"code":"INVALID_EMAIL"}""");
            });
        functions.Register("basic", "formatCurrency", (_, args) =>
        {
            _calls.Add("currency:" + args.ToJsonString());
            return "recorded";
        });
        foreach (var fn in new[] { "length", "numeric", "and", "or", "not" })
            functions.Register("basic", fn, (_, args) =>
            {
                _calls.Add(fn + ":" + args.ToJsonString());
                return false; // Sentinel only. Do not evaluate the predicate.
            }, dynamicBooleans: fn switch
            {
                "and" or "or" => [("values", true)],
                "not" => [("value", false)],
                _ => [],
            });

        VersionedSurface? surface = null;
        router.VersionedCreated += s => { surface = s; panel.Children.Add(s.Root); };
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        var errors = new List<string>();
        router.Rejected += error => errors.Add(error.Code);
        MountedComponent? root = null;
        var stepNumber = 0;
        foreach (var step in test["steps"]!.AsArray())
        {
            foreach (var message in step!["payload"]!.AsArray()) router.Push(message!.ToJsonString());
            panel.UpdateLayout();
            root ??= surface?.Tree;
            Check(root != null && root == surface!.Tree && root.View.XamlRoot == panel.XamlRoot, "mounted identity");
            if (name == Recovery)
                await ReplyAsync(router, root!, stepNumber);
            if (name is not ("test_expression_parser_nested_function_call" or "test_validation_result_coercion_in_logical_and_or_not"))
            {
                Check(root!.Children.Count == 0, "single check owner");
                VerifyRules(root.Checks, (step["expect"] ?? test["expect"])!["surfaces"]!["form_surface"]!);
            }
            stepNumber++;
        }
        Check(errors.Count == 0 && _requests.Count == 0 && router.Session!.PendingCount == 0, "unexpected error or call");
        void Trace(params string[] expected) => Check(_calls.SequenceEqual(expected), "calls: " + string.Join(", ", _calls));
        string[] assertions;
        switch (name)
        {
            case "test_expression_parser_nested_function_call":
                Trace("""currency:{"value":49.99,"currency":"USD"}""");
                Check(root!.View is TextBlock { Text: "Total: recorded" }, "template result");
                assertions = ["nested-arguments"];
                break;
            case "test_validation_result_dynamic_object_return":
                Trace("email:invalid-email-address");
                assertions = ["typed-result"];
                break;
            case "test_validation_result_boolean_fallback":
                Trace("""numeric:{"value":15,"min":18}""");
                assertions = ["message-fallback"];
                break;
            case "test_validation_result_multiple_rules_preserve_order":
                Trace("email:bad", """length:{"value":"bad","min":10}""");
                assertions = ["rule-order", "severity-blocking"];
                break;
            case Recovery:
                Trace();
                Check(stepNumber == 2, "both updates");
                assertions = ["pending-blocks", "recovery"];
                break;
            case "test_validation_result_coercion_in_logical_and_or_not":
                Trace("email:invalid-email", """and:{"values":[false,true]}""",
                    "email:invalid-email", """or:{"values":[false,true]}""", "email:invalid-email", """not:{"value":false}""");
                assertions = ["boolean-operands"];
                break;
            default: throw new InvalidOperationException(name);
        }
        router.ResetAll();
        Check(panel.Children.Count == 0 && surface!.Data.SubscriptionCount == 0, "teardown");
        foreach (var assertion in assertions) NativeEvidence.Emit(new Receipt.Shared(name, assertion, digest));
    }

    private void VerifyRules(CheckState state, JsonNode expected)
    {
        Check(!state.Pending && state.IsValid == (bool)expected["isValid"]!["root"]!, "validity");
        Check(JsonNode.DeepEquals(expected["validationErrors"]!["root"],
            new JsonArray(state.Errors.Select(e => JsonValue.Create(e.Message)).ToArray())), "blocking messages");
        // The internal snapshot retains successful checks. Only failed rules are presented.
        if (state.IsValid) Check(state.Results.Single().Valid, "successful rule");
        Check(JsonNode.DeepEquals(expected["validationResults"]!["root"],
            new JsonArray(state.Results.Where(r => !r.Valid).Select(r => r.Details.DeepClone()).ToArray())), "ordered failures");
    }

    private async Task ReplyAsync(A2UIRouter router, MountedComponent root, int step)
    {
        Check(root.Checks.Pending && !root.Checks.IsValid, "pending blocks");
        var request = _requests.Dequeue()["callAgentFunction"]!;
        var call = request["callFunction"]!;
        Check((string?)call["@call"] == "email" && (string?)call["catalogId"] == "basic" &&
            (string?)call["args"]!["value"] == (step == 0 ? "not-an-email" : "user@example.com"), "bound email");
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed(CheckState state) { if (!state.Pending) settled.TrySetResult(); }
        root.ChecksChanged += Changed;
        try
        {
            var reply = new JsonObject
            {
                ["functionCallId"] = request["functionCallId"]!.DeepClone(),
                ["value"] = JsonNode.Parse(step == 0 ? InvalidEmail : """{"valid":true}"""),
            };
            router.Push(new JsonObject { ["version"] = "1.0", ["agentFunctionResponse"] = reply }.ToJsonString());
            await settled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { root.ChecksChanged -= Changed; }
    }
}
