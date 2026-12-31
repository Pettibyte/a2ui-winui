using System.Text.Json;
using System.Text.Json.Nodes;
using A2UI.WinUI.Protocol;

namespace A2UI.WinUI.Rendering;

/// <summary>A schema-driven projection of URL-marked values after expression resolution.</summary>
internal sealed class UrlResolutionPlan
{
    private sealed class Node
    {
        internal UrlContext? Context;
        internal bool HasContext;
        internal bool UnsupportedReference;
        internal bool UnsupportedShape;
        internal bool UnsupportedLiteral;
        internal string[]? Types;
        internal readonly List<Node> All = [];
        internal readonly List<Node> Any = [];
        internal readonly Dictionary<string, Node> Properties = new(StringComparer.Ordinal);
        internal Node? Items;
        internal Node? Additional;
    }

    private readonly IReadOnlyList<Node> _roots;
    private readonly UrlContext? _hostContext;
    private readonly bool _hasHostOverride;

    private UrlResolutionPlan(IReadOnlyList<Node> roots, UrlContext? hostContext = null)
    {
        _roots = roots;
        _hostContext = hostContext;
        _hasHostOverride = hostContext is not null;
    }

    internal static IReadOnlyList<string> PropertyNames(
        JsonObject component,
        JsonObject root,
        IReadOnlyDictionary<string, UrlContext?>? overrides = null)
    {
        var cache = new Dictionary<JsonObject, Node>(ReferenceEqualityComparer.Instance);
        var node = Build(component, root, cache);
        var names = new SortedSet<string>(StringComparer.Ordinal);
        CollectProperties(node, names, new());
        var result = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var name in names)
            if (ContainsUrl(FindProperties(node, name), new())) result.Add(name);
        if (overrides is not null)
        {
            foreach (var (name, context) in overrides)
            {
                if (context is not (UrlContext.Media or UrlContext.Navigation or UrlContext.Embed)) continue;
                var properties = FindProperties(node, name);
                if (properties.Count > 0 && CanOverride(properties)) result.Add(name);
            }
        }
        return result.ToArray();
    }

    internal static UrlResolutionPlan? Create(
        JsonObject component,
        JsonObject root,
        string property,
        IReadOnlyDictionary<string, UrlContext?>? overrides = null)
    {
        var cache = new Dictionary<JsonObject, Node>(ReferenceEqualityComparer.Instance);
        var node = Build(component, root, cache);
        var roots = FindProperties(node, property);
        UrlContext? overrideContext = null;
        var hasOverride = false;
        if (overrides is not null && overrides.TryGetValue(property, out var configured) &&
            configured is UrlContext.Media or UrlContext.Navigation or UrlContext.Embed)
        {
            hasOverride = true;
            overrideContext = configured;
        }
        if (roots.Count == 0 || hasOverride && !CanOverride(roots)) return null;
        return !ContainsUrl(roots, new()) && !hasOverride ? null : new(roots, overrideContext);
    }

    internal static void ValidateOverrides(
        JsonObject component,
        JsonObject root,
        IReadOnlyDictionary<string, UrlContext?>? overrides)
    {
        if (overrides is null || overrides.Count == 0) return;
        var cache = new Dictionary<JsonObject, Node>(ReferenceEqualityComparer.Instance);
        var node = Build(component, root, cache);
        foreach (var (property, context) in overrides)
        {
            if (property is "id" or "component")
                throw new ArgumentException("URL property overrides cannot target envelope fields.", nameof(overrides));
            var properties = FindProperties(node, property);
            if (properties.Count == 0)
                throw new ArgumentException("URL property override target is not declared.", nameof(overrides));
            if (context is UrlContext.Media or UrlContext.Navigation or UrlContext.Embed && !CanOverride(properties))
                throw new ArgumentException("URL property override target has an unsupported shape.", nameof(overrides));
        }
    }

    internal JsonNode? Apply(JsonNode? value, Func<string, UrlContext, string?> sanitize,
        Action<string, string> blocked)
    {
        if (value == null) return null;
        return _hasHostOverride
            ? ApplyOverrideNodes(_roots, value, _hostContext!.Value, true, true, sanitize, blocked, new())
            : ApplyNodes(_roots, value, UrlContext.None, sanitize, blocked, new());
    }

    private static Node Build(JsonObject schema, JsonObject root, Dictionary<JsonObject, Node> cache)
    {
        if (cache.TryGetValue(schema, out var existing)) return existing;
        var node = new Node();
        cache.Add(schema, node);
        if (schema[UrlCatalog.Keyword] is JsonValue mark && mark.TryGetValue<string>(out var context) &&
            Enum.TryParse<UrlContext>(context, true, out var parsed))
        {
            node.Context = parsed;
            node.HasContext = true;
        }
        if (schema["type"] is JsonValue type && type.TryGetValue<string>(out var typeName)) node.Types = [typeName];
        else if (schema["type"] is JsonArray types)
            node.Types = types.Select(item => item is JsonValue value && value.TryGetValue<string>(out var text) ? text : null)
                .Where(text => text != null).Cast<string>().ToArray();
        if (schema.ContainsKey("const") &&
            (schema["const"]?.GetValueKind() ?? JsonValueKind.Null) != JsonValueKind.String) node.UnsupportedLiteral = true;
        if (schema["enum"] is JsonArray values &&
            (values.Count == 0 || values.Any(item => item?.GetValueKind() != JsonValueKind.String))) node.UnsupportedLiteral = true;
        if (schema["$ref"] is JsonValue reference && reference.TryGetValue<string>(out var target))
        {
            if (target.StartsWith("#/$defs/", StringComparison.Ordinal))
            {
                var name = target[8..];
                if (name is "ComponentId" or "Child" or "ChildList" or "Action" or "FunctionCall")
                    node.UnsupportedReference = true;
                if (root["$defs"]?[name] is JsonObject definition) node.All.Add(Build(definition, root, cache));
            }
            else node.UnsupportedReference = !IsDynamicReference(target);
        }
        if (schema["componentId"] is not null || schema["path"] is not null || schema["@call"] is not null ||
            schema["@path"] is not null || schema["event"] is not null || schema["action"] is not null ||
            schema["children"] is not null || schema["template"] is not null || schema["checks"] is not null ||
            schema["@checks"] is not null) node.UnsupportedShape = true;
        foreach (var key in new[] { "allOf", "anyOf", "oneOf" })
            if (schema[key] is JsonArray parts)
                foreach (var part in parts)
                    if (part is JsonObject partSchema)
                    {
                        var child = Build(partSchema, root, cache);
                        if (key == "allOf") node.All.Add(child); else node.Any.Add(child);
                    }
        if (schema["properties"] is JsonObject properties)
            foreach (var (name, property) in properties)
                if (property is JsonObject propertySchema) node.Properties[name] = Build(propertySchema, root, cache);
        if (schema["items"] is JsonObject items) node.Items = Build(items, root, cache);
        if (schema["additionalProperties"] is JsonObject additional) node.Additional = Build(additional, root, cache);
        return node;
    }

    private static void CollectProperties(Node node, SortedSet<string> names, HashSet<Node> visited)
    {
        if (!visited.Add(node)) return;
        names.UnionWith(node.Properties.Keys);
        foreach (var child in node.All) CollectProperties(child, names, visited);
        foreach (var child in node.Any) CollectProperties(child, names, visited);
    }

    private static List<Node> FindProperties(Node node, string name)
    {
        var result = new List<Node>();
        FindProperties(node, name, result, new());
        return result;
    }

    private static void FindProperties(Node node, string name, List<Node> result, HashSet<Node> visited)
    {
        if (!visited.Add(node)) return;
        if (node.Properties.TryGetValue(name, out var property)) result.Add(property);
        foreach (var child in node.All) FindProperties(child, name, result, visited);
        foreach (var child in node.Any) FindProperties(child, name, result, visited);
    }

    private static bool ContainsUrl(IReadOnlyList<Node> nodes, HashSet<Node> visited)
    {
        foreach (var node in nodes)
        {
            if (!visited.Add(node)) continue;
            if (node.Context is UrlContext context && context != UrlContext.None) return true;
            if (node.Items != null && ContainsUrl([node.Items], visited)) return true;
            if (node.Additional != null && ContainsUrl([node.Additional], visited)) return true;
            foreach (var property in node.Properties.Values)
                if (ContainsUrl([property], visited)) return true;
            foreach (var child in node.All)
                if (ContainsUrl([child], visited)) return true;
            foreach (var child in node.Any)
                if (ContainsUrl([child], visited)) return true;
        }
        return false;
    }

    private static bool IsDynamicReference(string reference)
    {
        const string prefix = "common_types.json#/$defs/";
        if (!reference.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var name = reference[prefix.Length..];
        return name is "DynamicString" or "DynamicValue" or "DynamicStringList";
    }

    private static bool CanOverride(IReadOnlyList<Node> nodes) => CanOverride(nodes, new());

    private static bool CanOverride(IReadOnlyList<Node> nodes, HashSet<Node> visited)
    {
        foreach (var node in nodes)
        {
            if (!visited.Add(node) || node.UnsupportedReference || node.UnsupportedShape || node.UnsupportedLiteral) continue;
            if (node.Types is { Length: > 0 } types)
            {
                if (types.Any(type => type is "string" or "array" or "object")) return true;
                continue;
            }
            if (node.All.Count > 0 || node.Any.Count > 0)
            {
                if (CanOverride(node.All, visited) || CanOverride(node.Any, visited)) return true;
                continue;
            }
            return true;
        }
        return false;
    }

    private static (UrlContext Context, bool FromHost) OverrideContextFor(
        IReadOnlyList<Node> nodes,
        UrlContext inherited,
        bool inheritedFromHost,
        JsonValueKind kind,
        bool isRoot)
    {
        if (isRoot) return (inherited, true);

        UrlContext declared = UrlContext.None;
        var hasDeclaration = false;
        foreach (var node in nodes)
        {
            if (!node.HasContext || !Applies(node, kind)) continue;
            hasDeclaration = true;
            if (node.Context is { } context && context != UrlContext.None)
                declared = Strictest(declared, context);
        }
        if (!hasDeclaration) return (inherited, inheritedFromHost);
        if (declared == UrlContext.None)
            return inheritedFromHost ? (UrlContext.None, false) : (inherited, false);
        return inheritedFromHost ? (declared, false) : (Strictest(inherited, declared), false);
    }

    private static JsonNode? ApplyOverrideNodes(
        IReadOnlyList<Node> roots,
        JsonNode value,
        UrlContext inherited,
        bool inheritedFromHost,
        bool isRoot,
        Func<string, UrlContext, string?> sanitize,
        Action<string, string> blocked,
        HashSet<Node> path)
    {
        if (value == null) return null;
        var nodes = Expand(roots, value, path);
        if (nodes.Count == 0) return value.DeepClone();
        var (context, fromHost) = OverrideContextFor(nodes, inherited, inheritedFromHost, value.GetValueKind(), isRoot);

        if (value is JsonValue scalar && scalar.TryGetValue<string>(out var text))
        {
            if (context == UrlContext.None) return value.DeepClone();
            var result = sanitize(text, context);
            if (result == null)
            {
                blocked(text, UrlSecurityPolicy.Redact(text));
                return null;
            }
            return JsonValue.Create(result);
        }

        if (value is JsonArray array)
        {
            var itemNodes = new List<Node>();
            foreach (var node in nodes)
                if (node.Items != null) itemNodes.Add(node.Items);
            var resultArray = new JsonArray();
            foreach (var item in array)
            {
                if (item == null) { resultArray.Add(null); continue; }
                JsonNode? transformed;
                if (itemNodes.Count == 0)
                {
                    if (item is JsonValue itemScalar && itemScalar.TryGetValue<string>(out var itemText) && context != UrlContext.None)
                    {
                        var allowed = sanitize(itemText, context);
                        if (allowed == null) { blocked(itemText, UrlSecurityPolicy.Redact(itemText)); continue; }
                        transformed = JsonValue.Create(allowed);
                    }
                    else transformed = item.DeepClone();
                }
                else transformed = ApplyOverrideNodes(itemNodes, item, context, fromHost, false, sanitize, blocked, new());
                if (transformed == null && item is JsonValue itemValue && itemValue.TryGetValue<string>(out _)) continue;
                resultArray.Add(transformed);
            }
            return resultArray;
        }

        if (value is JsonObject obj)
        {
            var resultObject = new JsonObject();
            foreach (var (name, child) in obj)
            {
                var propertyNodes = new List<Node>();
                foreach (var node in nodes)
                {
                    if (node.Properties.TryGetValue(name, out var property)) propertyNodes.Add(property);
                    else if (node.Additional != null) propertyNodes.Add(node.Additional);
                }
                resultObject[name] = propertyNodes.Count == 0 || child == null
                    ? child?.DeepClone()
                    : ApplyOverrideNodes(propertyNodes, child, context, fromHost, false, sanitize, blocked, new());
            }
            return resultObject;
        }
        return value.DeepClone();
    }

    private static JsonNode? ApplyNodes(IReadOnlyList<Node> roots, JsonNode value, UrlContext inherited,
        Func<string, UrlContext, string?> sanitize, Action<string, string> blocked, HashSet<Node> path)
    {
        if (value == null) return null;
        var nodes = Expand(roots, value, path);
        if (value is JsonValue scalar && scalar.TryGetValue<string>(out var text))
        {
            var selected = ContextFor(nodes, inherited, JsonValueKind.String);
            if (selected == UrlContext.None) return value.DeepClone();
            var result = sanitize(text, selected);
            if (result == null)
            {
                blocked(text, UrlSecurityPolicy.Redact(text));
                return null;
            }
            return JsonValue.Create(result);
        }
        if (value is JsonArray array)
        {
            var context = ContextFor(nodes, inherited, JsonValueKind.Array);
            var itemNodes = new List<Node>();
            foreach (var node in nodes)
                if (node.Items != null) itemNodes.Add(node.Items);
            var result = new JsonArray();
            foreach (var item in array)
            {
                if (item == null) { result.Add(null); continue; }
                JsonNode? transformed;
                if (itemNodes.Count == 0)
                {
                    if (item is JsonValue itemScalar && itemScalar.TryGetValue<string>(out var itemText) && context != UrlContext.None)
                    {
                        var allowed = sanitize(itemText, context);
                        if (allowed == null) { blocked(itemText, UrlSecurityPolicy.Redact(itemText)); continue; }
                        transformed = JsonValue.Create(allowed);
                    }
                    else transformed = item.DeepClone();
                }
                else transformed = ApplyNodes(itemNodes, item, context, sanitize, blocked, new());
                // A blocked direct string element is omitted; JSON null and other values remain.
                if (transformed == null && item is JsonValue itemValue && itemValue.TryGetValue<string>(out _)) continue;
                result.Add(transformed);
            }
            return result;
        }
        if (value is JsonObject obj)
        {
            var result = new JsonObject();
            foreach (var (name, child) in obj)
            {
                var propertyNodes = new List<Node>();
                foreach (var node in nodes)
                {
                    if (node.Properties.TryGetValue(name, out var property)) propertyNodes.Add(property);
                    // additionalProperties applies independently in each schema branch.
                    else if (node.Additional != null) propertyNodes.Add(node.Additional);
                }
                result[name] = propertyNodes.Count == 0 || child == null
                    ? child?.DeepClone()
                    : ApplyNodes(propertyNodes, child, inherited, sanitize, blocked, new());
            }
            return result;
        }
        return value.DeepClone();
    }

    private static List<Node> Expand(IReadOnlyList<Node> roots, JsonNode value, HashSet<Node> path)
    {
        var result = new List<Node>();
        var visited = new HashSet<Node>();
        foreach (var root in roots) ExpandNode(root, value, result, visited, path);
        return result;
    }

    private static void ExpandNode(Node node, JsonNode value, List<Node> result, HashSet<Node> visited, HashSet<Node> path)
    {
        if (!visited.Add(node)) return;
        result.Add(node);
        foreach (var child in node.All)
            if (CouldMatch(child, value) && !path.Contains(child)) ExpandNode(child, value, result, visited, path);
        foreach (var child in node.Any)
            if (CouldMatch(child, value) && !path.Contains(child)) ExpandNode(child, value, result, visited, path);
    }

    private static bool CouldMatch(Node node, JsonNode value)
    {
        if (node.Types == null || node.Types.Length == 0) return true;
        var kind = value.GetValueKind();
        return node.Types.Any(type => kind switch
        {
            JsonValueKind.String => type == "string",
            JsonValueKind.Number => type is "number" or "integer",
            JsonValueKind.True or JsonValueKind.False => type == "boolean",
            JsonValueKind.Array => type == "array",
            JsonValueKind.Object => type == "object",
            JsonValueKind.Null => type == "null",
            _ => false,
        });
    }

    private static UrlContext ContextFor(IReadOnlyList<Node> nodes, UrlContext inherited, JsonValueKind kind)
    {
        var result = inherited;
        foreach (var node in nodes)
        {
            if (node.Context is not { } context || context == UrlContext.None || !Applies(node, kind)) continue;
            result = Strictest(result, context);
        }
        return result;
    }

    private static bool Applies(Node node, JsonValueKind kind)
    {
        if (node.Types == null || node.Types.Length == 0) return true;
        return node.Types.Any(type => kind switch
        {
            JsonValueKind.String => type == "string",
            JsonValueKind.Array => type == "array",
            JsonValueKind.Object => type == "object",
            JsonValueKind.Number => type is "number" or "integer",
            JsonValueKind.True or JsonValueKind.False => type == "boolean",
            JsonValueKind.Null => type == "null",
            _ => false,
        });
    }

    private static UrlContext Strictest(UrlContext left, UrlContext right)
    {
        if (left == UrlContext.Embed || right == UrlContext.Embed) return UrlContext.Embed;
        if (left == UrlContext.Navigation || right == UrlContext.Navigation) return UrlContext.Navigation;
        if (left == UrlContext.Media || right == UrlContext.Media) return UrlContext.Media;
        return UrlContext.None;
    }
}
