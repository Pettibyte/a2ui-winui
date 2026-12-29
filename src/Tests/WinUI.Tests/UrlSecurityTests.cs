using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Xaml.Controls;

internal static class UrlSecurityTests
{
    internal static void CheckHostProperties(StackPanel panel)
    {
        var options = JsonNode.Parse("""
            {"type":"object","allOf":[
              {"properties":{"src":{"type":"string"}}},
              {"additionalProperties":{"type":"string","x-a2ui-url-context":"media"}}
            ]}
            """)!.AsObject();
        var schema = ComponentSchema.Object([new Property("options", options)]);
        var observed = new List<JsonNode?>();
        var warnings = new List<SurfaceWarning>();
        var catalog = new Catalog("https://example.org/catalog", [new ComponentImplementation("Photo", schema, node =>
        {
            node.Props.Observe("options", observed.Add);
            return new Border();
        })]);
        using var router = A2UIRouter.CreateWithPolicy(panel.DispatcherQueue, new AllowlistUrlSecurityPolicy());
        router.EnableVersionOne(new() { Catalogs = [catalog, BasicCatalog.V1], Warning = warnings.Add });
        router.Push("""
            {"version":"1.0","createSurface":{"surfaceId":"photo","catalogId":"https://example.org/catalog","components":[{"id":"root","component":"Photo","options":{"src":"https://blocked.example/private"}}]}}
            """);
        Check(observed.Single() is JsonObject obj && obj.ContainsKey("src") && obj["src"] == null &&
            warnings.Single().Code == "URL_BLOCKED", "composed schema must protect host properties");

        warnings.Clear();
        router.Push($$$"""
            {"version":"1.0","createSurface":{"surfaceId":"image","catalogId":"{{{NativeCatalog.Basic}}}","dataModel":{"url":"https://a.example/private"},"components":[{"id":"root","component":"Image","url":{"@path":"/url"}}]}}
            """);
        foreach (var host in new[] { "a", "b", "a" })
            router.Push($$$"""
                {"version":"1.0","updateDataModel":{"surfaceId":"image","path":"/url","value":"https://{{{host}}}.example/private"}}
                """);
        Check(warnings.Select(w => w.Message).SequenceEqual(["https://a.example", "https://b.example", "https://a.example"]),
            "only the most recent URL rejection is deduplicated");
    }

    internal static async Task RunAsync(StackPanel panel, string corpus)
    {
        var rows = Read(corpus, "urlSecurity.json").AsArray();
        var only = Environment.GetEnvironmentVariable("A2UI_URL_CASE");
        var failures = 0;
        var executed = 0;
        foreach (var row in rows)
        {
            var test = row!["case"]!;
            var name = (string)row["suite"]! + "/" + (string)test["name"]!;
            if (only != null && !name.EndsWith("/" + only, StringComparison.Ordinal)) continue;
            executed++;
            try
            {
                await new Fixture(panel, corpus).Run(test);
                NativeEvidence.Emit(new Receipt.Passed((string)row["suite"]!, (string)test["name"]!));
            }
            catch (Exception error)
            {
                failures++;
                Console.WriteLine($"FAIL: {name}: {error.Message}");
            }
        }
        Check(executed == (only == null ? 45 : 1) && failures == 0,
            $"URL security: {executed} cases, {failures} failures");
    }

    private static JsonNode Read(string corpus, string path) => JsonNode.Parse(
        File.ReadAllText(Path.Combine(corpus, path)), documentOptions: new() { MaxDepth = 128 })!;
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Fixture(StackPanel panel, string corpus) : IVersionOnePeer
    {
        private readonly List<JsonObject> _sent = [];
        private readonly List<SurfaceFault> _rejected = [];
        private readonly List<SurfaceWarning> _warnings = [];
        private readonly List<(string Code, string Message)> _localErrors = [];
        private readonly List<string> _opened = [];
        private readonly Dictionary<(string Id, string Name), JsonNode?> _values = [];
        private A2UIRouter? _router;
        private VersionedSurface? _surface;
        private bool _activation;

        public bool TrySend(JsonObject envelope, JsonObject? metadata) { _sent.Add(envelope); return true; }

        internal async Task Run(JsonNode test)
        {
            switch ((string)test["action"]!)
            {
                case "url_policy_check": CheckPolicy(test); return;
                case "url_policy_entries": CheckEntries(test); return;
                case "url_redact": CheckRedaction(test); return;
                case "url_policy_catalog": CheckCatalog(test); return;
                case "url_policy_resolution": await CheckResolution(test); return;
                default: throw new InvalidOperationException("Unknown URL action.");
            }
        }

        private void CheckPolicy(JsonNode test)
        {
            var policy = Policy(test["policy"]);
            foreach (var step in (test["steps"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var expected = step["expect"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
                var actual = policy.Apply(Text(step["url"]!), Context(step["context"]!));
                Check(actual == expected, $"{Text(step["url"]!)}: expected {expected ?? "blocked"}, got {actual ?? "blocked"}");
            }
        }

        private static void CheckEntries(JsonNode test)
        {
            foreach (var step in (test["steps"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var entry = Text(step["entry"]!);
                var valid = (bool)step["valid"]!;
                try
                {
                    _ = new AllowlistUrlSecurityPolicy(media: [entry]);
                    Check(valid, $"entry accepted unexpectedly: {entry}");
                }
                catch (ArgumentException) when (!valid) { }
            }
        }

        private static void CheckRedaction(JsonNode test)
        {
            foreach (var step in (test["steps"] as JsonArray ?? []).OfType<JsonObject>())
                Check(UrlSecurityPolicy.Redact(Text(step["url"]!)) == (string)step["expect"]!,
                    $"redaction: {Text(step["url"]!)}");
        }

        private static void CheckCatalog(JsonNode test)
        {
            foreach (var step in (test["steps"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var valid = (bool)step["valid"]!;
                try
                {
                    _ = CatalogSchema.Read(step["catalog"]!.AsObject());
                    Check(valid, $"catalog accepted unexpectedly: {step["description"]}");
                }
                catch (Exception error) when (!valid && error is FormatException or ArgumentException)
                {
                    Check(error.Message.Contains("URL", StringComparison.OrdinalIgnoreCase) ||
                        error.Message.Contains("annotation", StringComparison.OrdinalIgnoreCase) ||
                        error.Message.Contains("string or array", StringComparison.OrdinalIgnoreCase),
                        $"wrong catalog rejection: {error.Message}");
                }
            }
        }

        private async Task CheckResolution(JsonNode test)
        {
            var policy = Policy(test["policy"]);
            using var media = MediaResolver.Create(policy);
            using var router = A2UIRouter.CreateWithResolver(panel.DispatcherQueue, media);
            _router = router;
            router.EnableVersionOne(new()
            {
                Peer = this,
                AllowDisclosure = (_, _) => true,
                AllowModelSync = _ => true,
                HasUserActivation = _ => _activation,
                OpenUrl = uri => { _opened.Add(uri.OriginalString); return true; },
                Warning = warning => _warnings.Add(warning),
            });
            router.Rejected += _rejected.Add;
            router.VersionedCreated += surface => _surface = surface;
            router.Session!.EvaluationFailed += (code, message) => _localErrors.Add((code, message));
            foreach (var custom in test["catalogs"] as JsonArray ?? [])
            {
                var schema = CatalogSchema.Read(custom!.AsObject());
                router.Catalog!.AddSchema(schema);
                foreach (var (name, declaration) in schema.Components)
                    router.Catalog.Register(schema.Id, name, Recording(schema, declaration!.AsObject()));
            }
            foreach (var path in test["catalogPaths"] as JsonArray ?? [])
            {
                var value = path!.GetValue<string>();
                if (value == "catalogs/basic/v1/catalog.json") continue;
                var schema = CatalogSchema.Read(Read(corpus, value).AsObject());
                router.Catalog!.AddSchema(schema);
                foreach (var (name, declaration) in schema.Components)
                    router.Catalog.Register(schema.Id, name, Recording(schema, declaration!.AsObject()));
            }

            if (test["messages"] is { } initial)
            {
                Push(initial);
                Verify(test["expect"]);
            }
            if (test["steps"] is not JsonArray steps) return;
            foreach (var step in steps)
            {
                if (step!["messages"] is { } messages) Push(messages);
                if (step["dispatchAction"] is { } action) await Dispatch(action);
                if (step["expect"] is { } expected) Verify(expected);
            }
        }

        private ComponentFactory Recording(CatalogSchema schema, JsonObject declaration) => new(
            _ => true,
            _ => [],
            (definition, mount) =>
            {
                foreach (var (name, _) in CatalogSchema.Fields(declaration))
                    if (definition.ContainsKey(name)) mount.BindProperty(name, definition[name], _ => { });
                return new Border();
            });

        private void Push(JsonNode messages)
        {
            if (messages is JsonObject wrapper) messages = wrapper["messages"]!;
            foreach (var message in messages.AsArray()) _router!.Push(message!.ToJsonString());
        }

        private async Task Dispatch(JsonNode action)
        {
            _activation = (bool?)action["userActivation"] == true;
            _opened.Clear();
            _localErrors.Clear();
            _sent.Clear();
            var id = (string)action["componentId"]!;
            var mount = Find(_surface?.Tree, id) ?? throw new InvalidOperationException(
                $"Missing component {id}; rejected={string.Join("; ", _rejected.Select(error => error.Message))}; " +
                $"local={string.Join("; ", _localErrors)}; sent={string.Join("; ", _sent.Select(error => error.ToJsonString()))}");
            var definition = mount.Definition ?? throw new InvalidOperationException("Missing definition");
            await mount.InvokeAsync(definition["action"]!.AsObject());
            if (action is { } step && step["expect"] is { } expected)
            {
                if (expected["openedUrls"] is JsonArray opened)
                    Check(opened.Select(Text).SequenceEqual(_opened), "opened URLs");
                if (expected["errors"] is JsonArray errors) VerifyErrors(errors);
                if (errorsHasUrlBlocked(expected["errors"]))
                {
                    var local = _localErrors.Single(error => error.Code == "URL_BLOCKED");
                    var peer = _sent.Single()["error"];
                    Check((string?)peer?["code"] == "EXECUTION_ERROR" && (string?)peer?["message"] == local.Message,
                        "blocked openUrl must forward the redacted message as EXECUTION_ERROR");
                }
            }
        }

        private static bool errorsHasUrlBlocked(JsonNode? errors) => errors is JsonArray array &&
            array.Any(error => (string?)error!["code"] == "URL_BLOCKED");

        private void Verify(JsonNode? expected)
        {
            if (expected == null) return;
            if (expected["components"] is JsonObject components)
            {
                var snapshot = Snapshot();
                foreach (var (id, fields) in components)
                    foreach (var (name, value) in fields!.AsObject())
                    {
                        _values.TryGetValue((id, name), out var actual);
                        Check(JsonNode.DeepEquals(value, actual),
                            $"{id}/{name}: expected {value?.ToJsonString() ?? "null"}, got {actual?.ToJsonString() ?? "null"}");
                    }
            }
            if (expected["warnings"] is JsonArray warnings) VerifyWarnings(warnings);
        }

        private void VerifyWarnings(JsonArray expected)
        {
            var remaining = _warnings.ToList();
            foreach (var item in expected)
            {
                var index = remaining.FindIndex(warning => Matches(warning.Code, warning.SurfaceId, warning.Message, item));
                Check(index >= 0, $"missing warning: {item}");
                remaining.RemoveAt(index);
            }
            Check(remaining.Count == 0, $"unexpected warnings: {string.Join("; ", remaining)}");
        }

        private void VerifyErrors(JsonArray expected)
        {
            var remaining = _localErrors.ToList();
            foreach (var item in expected)
            {
                var index = remaining.FindIndex(error => Matches(error.Code, null, error.Message, item));
                Check(index >= 0, $"missing error: {item}");
                remaining.RemoveAt(index);
            }
            Check(remaining.Count == 0, $"unexpected errors: {string.Join("; ", remaining)}");
        }

        private static bool Matches(string code, string? surface, string message, JsonNode? expected)
        {
            if ((string?)expected?["code"] is { } expectedCode && code != expectedCode) return false;
            if ((string?)expected?["surfaceId"] is { } expectedSurface && surface != null && surface != expectedSurface) return false;
            return (string?)expected?["message"] is not { } pattern || Regex.IsMatch(message, pattern);
        }

        private Dictionary<(string Id, string Name), JsonNode?> Snapshot()
        {
            _values.Clear();
            Visit(_surface?.Tree);
            return new(_values);
        }

        private void Visit(MountedComponent? mount)
        {
            if (mount == null) return;
            if (mount.Definition != null)
                foreach (var (name, _) in mount.Definition)
                    if (mount.TryValueOf(name, out var value)) _values[(mount.DefinitionId, name)] = value;
            foreach (var child in mount.Children) Visit(child);
        }

        private static MountedComponent? Find(MountedComponent? mount, string id)
        {
            if (mount == null) return null;
            if (mount.DefinitionId == id) return mount;
            foreach (var child in mount.Children)
                if (Find(child, id) is { } found) return found;
            return null;
        }

        private static UrlSecurityPolicy Policy(JsonNode? node)
        {
            var type = (string?)node?["type"] ?? "permissive";
            var dataTypes = Strings(node?["allowedMediaDataTypes"]);
            var relative = Contexts(node?["allowRelative"]);
            if (type == "permissive") return new PermissiveUrlSecurityPolicy(dataTypes, relative);
            var rewrite = new Dictionary<UrlContext, UrlRewriteHook>();
            if (node?["rewrite"] is JsonObject rewrites)
                foreach (var (name, specification) in rewrites)
                {
                    var context = Context(JsonValue.Create(name));
                    var prefix = (string?)specification!["prefix"] ?? throw new InvalidOperationException("rewrite prefix");
                    rewrite[context] = (url, _, _) => url.StartsWith("http:", StringComparison.OrdinalIgnoreCase) ||
                        url.StartsWith("https:", StringComparison.OrdinalIgnoreCase) ? prefix + Encode(url) : url;
                }
            return new AllowlistUrlSecurityPolicy(
                Strings(node?["media"]), Strings(node?["navigation"]), Strings(node?["embed"]),
                dataTypes, relative, Contexts(node?["allowHttp"]), rewrite);
        }

        private static IEnumerable<string> Strings(JsonNode? node) => node is JsonArray array
            ? array.Select(Text) : [];
        private static IEnumerable<UrlContext> Contexts(JsonNode? node) => Strings(node).Select(text =>
            Enum.Parse<UrlContext>(text, true));
        private static UrlContext Context(JsonNode node) => Enum.Parse<UrlContext>(Text(node), true);
        private static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text)
            ? text : node?.ToJsonString() ?? string.Empty;
        private static string Encode(string value) => Uri.EscapeDataString(value)
            .Replace("%21", "!", StringComparison.Ordinal).Replace("%27", "'", StringComparison.Ordinal)
            .Replace("%28", "(", StringComparison.Ordinal).Replace("%29", ")", StringComparison.Ordinal)
            .Replace("%2A", "*", StringComparison.Ordinal);
    }
}
