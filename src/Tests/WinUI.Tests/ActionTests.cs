// Replay dispatch_action through production SurfaceActions. Synthetic host, no browser or physical gesture.
using System.Text.Json.Nodes;
using A2UI.WinUI.Actions;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Xaml.Controls;

internal sealed class ActionTests : IVersionOnePeer
{
    private readonly List<JsonObject> _sent = [];
    public bool TrySend(JsonObject envelope, JsonObject? metadata)
    {
        _sent.Add(envelope);
        return true;
    }

    internal static async Task RunAsync(string corpus)
    {
        var rows = JsonNode.Parse(File.ReadAllText(Path.Combine(corpus, "actions.json")))!.AsArray();
        foreach (var row in rows)
        {
            var test = row!["case"]!;
            var key = $"{row["suite"]} {test["name"]}";
            try { await new ActionTests().ReplayAsync(test); }
            catch (Exception ex) { throw new InvalidOperationException(key, ex); }
            NativeEvidence.Emit(new Receipt.Passed((string)row["suite"]!, (string)test["name"]!));
        }
    }

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    internal static void RegisterCounter(NativeCatalog catalog, string id = NativeCatalog.Basic) =>
        catalog.RegisterAction(id, "incrementCounter", (data, args) =>
        {
            var path = (string)args["path"]!;
            Check(data.Write(path, (int)data.Read(path)! + (int)args["step"]!), "counter write");
            return null;
        });

    private static void EvaluateOpenUrl(JsonNode test, UrlSecurityPolicy policy)
    {
        var address = (string)test["args"]!["url"]!;
        var opened = new List<Uri>();
        var info = new UrlCheckInfo { CatalogId = NativeCatalog.Basic, FunctionName = "openUrl", PropertyName = "url" };
        try
        {
            var result = OpenUrlFunction.Invoke(address, policy, info, null,
                uri => { opened.Add(uri); return true; }, CancellationToken.None);
            Check(test["expectError"] == null && result.Succeeded &&
                JsonNode.DeepEquals(test["expect"], result.Value) && opened.Single() == new Uri(address), "link result");
        }
        catch (OpenUrlBlockedException blocked)
        {
            Check((string?)test["expectError"]?["category"] == "ExpressionError" &&
                opened.Count == 0 && blocked.Message == $"URL blocked: {UrlSecurityPolicy.Redact(address)}", "invalid scheme");
        }
    }

    private async Task ReplayAsync(JsonNode test)
    {
        var catalog = NativeCatalog.Create(new(), [BasicCatalog.V1], null);
        if ((string?)test["action"] == "evaluate_function" && (string?)test["function"] == "openUrl")
        {
            EvaluateOpenUrl(test, catalog.UrlPolicy);
            return;
        }
        RegisterCounter(catalog);
        catalog.RegisterAction(NativeCatalog.Basic, "failingAction", (_, _) => throw new InvalidOperationException("private"));
        using var surface = new SurfaceContext((string?)test["surfaceId"] ?? "surface", NativeCatalog.Basic, new(test["dataModel"] as JsonObject), false);
        var source = new Button();
        var opened = new List<Uri>();
        var local = new List<string>();
        using var session = new VersionOneSession(new()
        {
            Peer = this, AllowDisclosure = (_, _) => true,
            HasUserActivation = control => control == source && (bool?)test["userActivation"] == true,
            OpenUrl = url => { opened.Add(url); return true; },
        }, run => { run(); return true; }, () => [surface]);
        session.EvaluationFailed += (code, _) => local.Add(code);
        var id = (string?)test["sourceComponentId"] ?? "probe";
        var path = (string?)test["scope"] ?? "/";
        var scope = new BindingScope(path, int.TryParse(path.Split('/')[^1], out var index) ? index : null);
        var actions = new SurfaceActions(id, surface, scope, catalog, session);
        bool success = await actions.InvokeAsync(test["actionPayload"]!.AsObject(), source, surface.Token, test["metadata"] as JsonObject);
        Check(success == (test["expectError"] == null), "dispatch result");
        if (test["expectDataModel"] is { } model) Check(JsonNode.DeepEquals(model, surface.Data.Read("/")), "model");
        if ((bool?)test["userActivation"] == true)
            Check(opened.Single() == new Uri((string)test["actionPayload"]!["functionCall"]!["args"]!["url"]!), "link");
        else Check(opened.Count == 0, "unexpected navigation");
        if (test["expectError"] is JsonObject error)
        {
            if (error["category"] != null)
                Check(local.Single() == (string?)error["category"] && _sent.Count == 0, "metadata validation");
            else
            {
                var actual = _sent.Single()["error"]!.AsObject();
                Check((string?)actual["surfaceId"] == surface.Id && !actual.ToJsonString().Contains("private"), "error source");
                foreach (var pair in error)
                    Check(pair.Key == "message" ? ((string)actual["message"]!).Contains((string)pair.Value!) :
                        JsonNode.DeepEquals(pair.Value, actual[pair.Key]), pair.Key);
            }
            return;
        }
        Check(local.Count == 0, "unexpected error");
        if (test["expectDispatched"] is not JsonObject expected) { Check(_sent.Count == 0, "unexpected event"); return; }
        var body = _sent.Single()["action"]!.AsObject();
        Check((string?)body["surfaceId"] == surface.Id && (string?)body["sourceComponentId"] == id &&
            DateTimeOffset.TryParseExact((string?)body["timestamp"], "O", null, default, out _), "event identity");
        foreach (var field in new[] { "name", "context", "metadata", "userMessage" })
        {
            var value = expected[field] ?? (field == "context" ? new JsonObject() : null);
            Check(JsonNode.DeepEquals(value, body[field]) && body.ContainsKey(field) == (value != null), field);
        }
    }
}
