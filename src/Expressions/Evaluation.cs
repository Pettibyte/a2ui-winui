// Evaluate dynamic properties with a fresh budget and dependency set for each refresh.
// Example: new Evaluation(data, scope, catalogId, functions).Resolve(definition["text"]).
using A2UI.WinUI.Protocol;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;

namespace A2UI.WinUI.Expressions;

/// <summary>Host-provided environment for deterministic, side-effect-free functions.</summary>
internal sealed record FunctionEnvironment(CultureInfo Locale, TimeZoneInfo TimeZone, TimeProvider Clock);

internal enum Callers { RendererOnly, AgentOnly, Both }

// Construct only from local function metadata, never from argument or exception strings.
internal sealed class CallBoundary(string message) : FormatException(message)
{
    internal static CallBoundary Denied(string name, bool agent) => new(agent
        ? $"Function '{Protocol.Identifier.Diagnostic(name)}' cannot be called by agent (allowedCallers is rendererOnly)."
        : $"Function '{Protocol.Identifier.Diagnostic(name)}' cannot be called by renderer (allowedCallers is agentOnly).");
    internal static CallBoundary Activation(string name) => new($"Function '{Protocol.Identifier.Diagnostic(name)}' requires user activation context to execute.");
}

/// <summary>Only pure functions may participate in rendering. Never resolve actions from this table.</summary>
internal sealed class PureFunctions(FunctionEnvironment environment, bool standaloneBuiltins = true)
{
    internal const string Basic = "https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json";
    // Keep the original handler and its argument contract together when copying registrations.
    internal sealed record Binding(Func<FunctionEnvironment, JsonObject, JsonNode?> Handler,
        IReadOnlyList<(string Key, bool Elements)> DynamicBooleans);

    private readonly Dictionary<(string Catalog, string Name), Binding> _entries = [];
    internal Binding? Lookup(string catalog, string name) => _entries.GetValueOrDefault((catalog, name));

    private readonly Dictionary<(string, string), Callers> _permissions = [];
    private readonly HashSet<(string, string)> _activation = [];
    private readonly HashSet<(string, string)> _templates = [];

    internal void RegisterTemplate(string catalog, string name, Callers callers)
    {
        Register(catalog, name, (_, _) => throw new InvalidOperationException("Template requires a scope."), callers);
        _templates.Add((catalog, name));
    }

    internal bool IsTemplate(string catalog, string name) => _templates.Contains((catalog, name)) ||
        name == "formatString" && IsBuiltin(catalog, name);

    private readonly HashSet<(string, string)> _builtins = standaloneBuiltins
        ? [(Basic, "formatString"), (Basic, "regex"), (Basic, "openUrl")] : [];

    internal void ImportExtensions(PureFunctions source)
    {
        foreach (var (key, handler) in source._entries)
            Register(key.Catalog, key.Name, handler.Handler, source._permissions[key],
                source._activation.Contains(key), handler.DynamicBooleans.ToArray());
        _builtins.UnionWith(source._builtins);
        _templates.UnionWith(source._templates);
    }
    internal bool IsBuiltin(string catalog, string name) => _builtins.Contains((catalog, name));

    internal void RegisterBuiltin(string catalog, string name)
    {
        if (name is not ("regex" or "formatString" or "openUrl") || Contains(catalog, name)) throw new ArgumentException(nameof(name));
        _builtins.Add((catalog, name));
    }

    internal IEnumerable<string> Names(string catalog) => _entries.Keys.Where(key => key.Catalog == catalog)
        .Select(key => key.Name).Concat(_builtins.Where(k => k.Item1 == catalog).Select(k => k.Item2));

    internal bool Contains(string catalog, string name) => _entries.ContainsKey((catalog, name)) ||
        _builtins.Contains((catalog, name));

    // Only the trusted registration knows which resolved arguments are DynamicBoolean.
    // Leave untyped objects (including validation metadata) intact for all other handlers.
    internal void Register(string catalog, string name, Func<FunctionEnvironment, JsonObject, JsonNode?> function,
        Callers callers = Callers.RendererOnly, bool requiresActivation = false,
        params (string Key, bool Elements)[] dynamicBooleans)
    {
        if (!ExpressionTemplate.Identifier(name) || IsBuiltin(catalog, name))
            throw new ArgumentException("Invalid or reserved function name.", nameof(name));
        _entries.Add((catalog, name), new(function, Array.AsReadOnly(dynamicBooleans.ToArray())));
        _permissions.Add((catalog, name), callers);
        if (requiresActivation) _activation.Add((catalog, name));
    }

    internal void Require(string? catalog, string name, bool agent, Func<bool>? activated = null)
    {
        if (name == EnvelopeKeys.Index && catalog == null) return;
        if (catalog == null || !Contains(catalog, name) || name == "openUrl" && IsBuiltin(catalog, name))
            throw new FormatException("Function not permitted.");
        if (_permissions.GetValueOrDefault((catalog, name)) == (agent ? Callers.RendererOnly : Callers.AgentOnly))
            throw CallBoundary.Denied(name, agent);
        if (_activation.Contains((catalog, name)) && (agent || activated?.Invoke() != true)) throw CallBoundary.Activation(name);
    }

    internal JsonNode? Invoke(string catalog, string name, JsonObject args)
    {
        var binding = Lookup(catalog, name) ?? throw new FormatException("Unknown function.");
        foreach (var (key, elements) in binding.DynamicBooleans)
        {
            if (!args.TryGetPropertyValue(key, out var value)) continue; // Preserve optional defaults.
            if (!elements) args[key] = ValidationResult.Boolean(value);
            else if (value is JsonArray items)
                for (var i = 0; i < items.Count; i++) items[i] = ValidationResult.Boolean(items[i]);
            else throw new FormatException("Expected an array of boolean operands.");
        }
        return binding.Handler(environment, args);
    }
}

/// <summary>One bounded evaluation. Model reads and peer results are data, never executable expressions.</summary>
internal sealed class Evaluation(SurfaceData data, BindingScope scope, string? defaultCatalog, PureFunctions functions, bool agent = false)
{
    private const int MaxDepth = 64;
    private const int MaxOperations = 4096;
    private const int MaxDependencies = 256;
    internal Func<string, string, JsonObject, Func<bool>?, ValueTask<JsonNode?>>? Remote { get; init; }
    internal IReadOnlySet<string>? AvailableCatalogs { get; init; }
    internal Func<bool>? ActionActivation { get; init; }
    internal bool SequentialArguments { get; init; }
    internal Action? OnMissing { get; init; }
    internal Action<string>? OnRead { get; init; }
    internal Action<string>? TemplateFailure { get; init; }
    private int _remaining = MaxOperations;
    private int _characters = DataModelStore.MaxStringValueLength;
    internal HashSet<string> Dependencies { get; } = new(StringComparer.Ordinal);

    // Only for native display. Wire payloads and size accounting use the default JSON encoder.
    private static readonly JsonSerializerOptions DisplayJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal static string Display(JsonNode? value) => value is null ? string.Empty :
        value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString(DisplayJson);

    private void Charge(int depth)
    {
        if (depth > MaxDepth || --_remaining < 0) throw new FormatException("Expression limit exceeded.");
    }

    private JsonNode? Read(string path)
    {
        var key = scope.Resolve(path);
        Dependencies.Add(key);
        if (Dependencies.Count > MaxDependencies) throw new FormatException("Too many bindings.");
        OnRead?.Invoke(key);
        var value = data.Read(key, out bool found);
        if (!found) OnMissing?.Invoke();
        return value;
    }

    // Preflight the entire static tree before any sibling can run. Template calls
    // resolve at evaluation time against the enclosing function's catalog.
    internal JsonObject Arguments(JsonObject arguments)
    {
        void Check(JsonNode? node, int depth)
        {
            Charge(depth);
            if (node is JsonArray array) foreach (var item in array) Check(item, depth + 1);
            if (node is not JsonObject obj) return;
            if (obj.ContainsKey(EnvelopeKeys.Call))
            {
                if (obj[EnvelopeKeys.Call] is not JsonValue fn || !fn.TryGetValue<string>(out var name) ||
                    obj.ContainsKey("catalogId") && obj["catalogId"]?.GetValueKind() != JsonValueKind.String)
                    throw new FormatException("Invalid function.");
                functions.Require(obj["catalogId"]?.GetValue<string>() ?? (EnvelopeKeys.Reserved(name) ? null : defaultCatalog), name, agent);
            }
            foreach (var field in obj) Check(field.Value, depth + 1);
        }
        foreach (var field in arguments) Check(field.Value, 0);
        var result = new JsonObject();
        foreach (var field in arguments) result.Add(field.Key, Resolve(field.Value));
        return result;
    }

    internal JsonNode? Expand(string catalog, string name, JsonObject resolved)
    {
        if (!agent || !functions.IsTemplate(catalog, name)) throw new FormatException();
        var result = Invoke(catalog, name, resolved, 0);
        if (!result.IsCompleted) throw new InvalidOperationException("Template execution must be local.");
        return result.GetAwaiter().GetResult();
    }

    internal JsonNode? Resolve(JsonNode? value)
    {
        if (Remote != null) throw new InvalidOperationException("Use ResolveAsync for remote evaluations.");
        // Without a remote resolver the complete tree runs synchronously.
        return ResolveAsync(value).GetAwaiter().GetResult();
    }

    internal async ValueTask<JsonNode?> ResolveAsync(JsonNode? value, int depth = 0)
    {
        Charge(depth);
        if (value is JsonArray array)
        {
            var items = new JsonArray();
            foreach (var item in array) items.Add(await ResolveAsync(item, depth + 1));
            return items;
        }
        if (value is not JsonObject obj) return value?.DeepClone();
        if (obj.Count == 1 && obj[EnvelopeKeys.Path] is JsonValue path && path.TryGetValue<string>(out var key)) return Read(key);
        if (!obj.ContainsKey(EnvelopeKeys.Call))
        {
            var literal = new JsonObject();
            foreach (var field in obj)
            {
                if (EnvelopeKeys.Reserved(field.Key) && !EnvelopeKeys.Escaped(field.Key))
                    throw new FormatException("Reserved property.");
                literal.Add(EnvelopeKeys.Reserved(field.Key) ? field.Key[1..] : field.Key, await ResolveAsync(field.Value, depth + 1));
            }
            return literal;
        }
        if (obj[EnvelopeKeys.Call] is not JsonValue call || !call.TryGetValue<string>(out var name) ||
            obj.Any(p => p.Key is not (EnvelopeKeys.Call or "args" or "catalogId")) ||
            obj.ContainsKey("args") && obj["args"] is not JsonObject ||
            obj.ContainsKey("catalogId") && obj["catalogId"]?.GetValueKind() != JsonValueKind.String)
            throw new FormatException("Invalid dynamic value.");
        var args = new JsonObject();
        if (obj["args"] is JsonObject arguments)
        {
            if (Remote != null && !SequentialArguments && arguments.Count > 1)
                args = await ResolveSiblingsAsync(arguments, depth + 1);
            else foreach (var (arg, item) in arguments) args.Add(arg, await ResolveAsync(item, depth + 1));
        }
        var catalog = obj["catalogId"]?.GetValue<string>() ?? (EnvelopeKeys.Reserved(name) ? null : defaultCatalog);
        return await Invoke(catalog, name, args, depth);
    }

    // Start siblings together, observe every failure, and assemble successful
    // results in declaration order. The first failure stops the enclosing call.
    private async Task<JsonObject> ResolveSiblingsAsync(JsonObject arguments, int depth)
    {
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var remaining = arguments.Count;
        var values = new JsonNode?[remaining];
        async Task RunAsync(int index, JsonNode? arg)
        {
            try { values[index] = await ResolveAsync(arg, depth); }
            catch (Exception ex) { complete.TrySetException(ex); return; }
            if (Interlocked.Decrement(ref remaining) == 0) complete.TrySetResult();
        }
        int index = 0;
        foreach (var field in arguments) _ = RunAsync(index++, field.Value);
        await complete.Task;
        index = 0;
        var result = new JsonObject();
        foreach (var field in arguments) result.Add(field.Key, values[index++]);
        return result;
    }

    private async ValueTask<JsonNode?> Evaluate(Expression part, string catalog, int depth)
    {
        Charge(depth);
        if (part is Literal literal)
            return literal.Value is null ? null : JsonSerializer.SerializeToNode(literal.Value);
        if (part is Reference path) return Read(path.Path);
        var call = (Invocation)part;
        var args = new JsonObject();
        foreach (var (key, arg) in call.Arguments) args.Add(key, await Evaluate(arg, catalog, depth + 1));
        // Template fragments never route, even on an RPC-enabled host.
        if (!EnvelopeKeys.Reserved(call.Name) && !functions.Contains(catalog, call.Name))
        {
            if (TemplateFailure == null) throw new FormatException($"Unknown function '{call.Name}'.");
            TemplateFailure(call.Name);
            return null;
        }
        return await Invoke(EnvelopeKeys.Reserved(call.Name) ? null : catalog, call.Name, args, depth);
    }

    private async ValueTask<JsonNode?> Invoke(string? catalog, string name, JsonObject args, int depth)
    {
        if (AvailableCatalogs != null && !EnvelopeKeys.Reserved(name))
        {
            if (catalog == null) throw new Protocol.SurfaceFault(FaultCode.CatalogError, "Surface has no default catalogId.");
            if (!AvailableCatalogs.Contains(catalog))
                throw new Protocol.SurfaceFault(FaultCode.CatalogError, "Catalog not found: " + Protocol.Identifier.Diagnostic(catalog));
        }
        if (!agent && Remote != null && !EnvelopeKeys.Reserved(name))
        {
            if (catalog == null) throw new Protocol.SurfaceFault(FaultCode.CatalogError, "Surface has no default catalogId.");
            if (!functions.Contains(catalog, name)) return await Remote(catalog, name, args, depth == 0 ? ActionActivation : null);
        }
        functions.Require(catalog, name, agent, depth == 0 ? ActionActivation : null);
        if (name == EnvelopeKeys.Index && catalog == null && scope.Index == null)
            throw new FormatException("@index function can only be evaluated inside a collection template iteration scope.");
        if (name == EnvelopeKeys.Index && catalog == null && scope.Index is int index)
        {
            if (args.Count == 0) return index;
            if (args.Count == 1 && args["offset"] is JsonValue offset && offset.TryGetValue<double>(out var number)
                && double.IsFinite(number)) return index + number;
        }
        if (catalog == null || EnvelopeKeys.Reserved(name)) throw new FormatException("Invalid function context.");
        if (name == "regex" && functions.IsBuiltin(catalog, name))
        {
            if (args.Count != 2 || args["pattern"] is not JsonValue pattern || !pattern.TryGetValue<string>(out var source)
                || !args.TryGetPropertyValue("value", out var input)
                || input != null && input.GetValueKind() != JsonValueKind.String)
                throw new FormatException("Expected a pattern and a string.");
            // A streamed binding can precede its model. Check the pattern but fail closed until data arrives.
            return new JsonObject { ["valid"] = RestrictedRegex.Matches(source, input?.GetValue<string>()) };
        }
        if (!functions.IsTemplate(catalog, name)) return functions.Invoke(catalog, name, args);
        if (args.Count != 1 || args["value"] is not JsonValue value || !value.TryGetValue<string>(out var template))
            throw new FormatException("Expected a format string.");
        var output = new StringBuilder();
        var parts = ExpressionTemplate.Parse(template);
        if (agent)
        {
            // Inspect all known targets before evaluating any part. An earlier
            // unknown name must not mask a later forbidden invocation.
            void Preflight(Expression part)
            {
                if (part is not Invocation call) return;
                if (functions.Contains(catalog, call.Name)) functions.Require(catalog, call.Name, true);
                foreach (var argument in call.Arguments.Values) Preflight(argument);
            }
            foreach (var part in parts) Preflight(part);
        }
        foreach (var part in parts)
        {
            var text = Display(await Evaluate(part, catalog, depth + 1));
            if ((_characters -= text.Length) < 0) throw new FormatException("Expansion too long.");
            output.Append(text);
        }
        return output.ToString();
    }
}
