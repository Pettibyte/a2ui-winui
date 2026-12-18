// One subscription owner per occurrence, not per definition. Use Bind for model-backed properties.
using A2UI.WinUI.Actions;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Expressions;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace A2UI.WinUI.Rendering;

/// <summary>Manages one native view, its child slots and its lifetime-bound callbacks.</summary>
internal sealed class MountedComponent(string id, SurfaceContext surface, BindingScope scope, NativeCatalog catalog, VersionOneSession? session) : IDisposable
{
    private readonly List<IDisposable> _leases = [];
    private readonly List<MountedComponent> _children = [];
    private bool _disposed;
    internal string DefinitionId => id;
    internal Uri? ResolvePlayback(string url) => _disposed ? null : catalog.Media?.TryResolveMediaUri(url);
    internal Task<Microsoft.UI.Xaml.Media.ImageSource?> LoadImageAsync(string url, CancellationToken cancellation) =>
        !_disposed && catalog.Media is { } media ? media.LoadImageAsync(url, cancellation)
            : Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(null);

    // A parent chooses the axis. An unweighted child keeps its natural size.
    internal GridLength SlotLength { get; private set; } = GridLength.Auto;
    internal event Action<int>? SlotFilled;

    internal void SetWeight(JsonNode? weight)
    {
        if (weight is JsonValue number && number.TryGetValue<double>(out var value) &&
            double.IsFinite(value) && value > 0)
            SlotLength = new GridLength(value, GridUnitType.Star);
    }
    internal BindingScope Scope => scope;
    internal JsonObject? Metadata { get; private set; }
    internal event Action? MetadataChanged;
    internal event Action<string>? PropertyChanged;
    private readonly Dictionary<string, JsonNode?> _values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _paths = new(StringComparer.Ordinal);
    internal JsonNode? ValueOf(string name) => _values[name]?.DeepClone();
    internal bool Writable(string name) => !_disposed && _active && _paths.ContainsKey(name);
    internal bool WriteProperty(string name, JsonNode? value) => Writable(name) && Write(_paths[name], value);

    private readonly Dictionary<string, Action<JsonNode?>> _literals = new(StringComparer.Ordinal);

    internal void SetMetadata(JsonObject? metadata)
    {
        if (JsonNode.DeepEquals(Metadata, metadata)) return;
        Metadata = metadata?.DeepClone().AsObject();
        MetadataChanged?.Invoke();
    }

    // Only literal-to-literal replacements can use this fast path. Changes to
    // dependencies, checks, actions or slots must still stage a fresh candidate.
    internal void BindProperty(string name, JsonNode? input, Action<JsonNode?> apply, bool boolean = false)
    {
        if (input is JsonObject { Count: 1 } binding && binding["@path"] is JsonValue path) _paths.Add(name, path.GetValue<string>());
        void Set(JsonNode? result)
        {
            if (boolean) result = JsonValue.Create(ValidationResult.Boolean(result));
            if (_values.TryGetValue(name, out var previous) && JsonNode.DeepEquals(result, previous)) return;
            _values[name] = result?.DeepClone();
            apply(result);
            if (_active) PropertyChanged?.Invoke(name);
        }
        if (input is JsonValue)
        {
            _literals.Add(name, Set);
            Set(input.DeepClone());
        }
        else Bind(input, Set);
    }

    internal bool CanPatch(string key) => _literals.ContainsKey(key);
    internal void Patch(string key, JsonNode value) => _literals[key](value.DeepClone());
    internal FrameworkElement View { get; set; } = new Border();
    internal IReadOnlyList<MountedComponent> Children => _children;
    internal void Add(MountedComponent child) => _children.Add(child);
    internal void StageSlot(int position, MountedComponent replacement)
    {
        ((Border)_children[position].View).Child = replacement.View;
        _children[position] = replacement;
        SlotFilled?.Invoke(position);
    }

    internal void RestoreSlot(int position, MountedComponent placeholder)
    {
        ((Border)placeholder.View).Child = null;
        _children[position] = placeholder;
        SlotFilled?.Invoke(position);
    }
    internal event Action? ChildrenChanged;

    internal void Repeat(ChildTemplate template, Func<string, BindingScope, Func<bool>, MountedComponent> create,
        Func<bool>? retained)
    {
        var absolute = scope.Resolve(template.Path);
        Action<bool>? Prepare()
        {
            // An absolute inner binding can grow in the same write that removes
            // its enclosing row. Only materialize occurrences admitted by Fits.
            if (_disposed || retained?.Invoke() == false) return null;
            var count = surface.Data.ListCount(absolute);
            var previous = _children.Count;
            if (count == previous) return null;
            var additions = new List<MountedComponent>();
            try
            {
                for (int i = previous; i < count; i++)
                {
                    int row = i;
                    additions.Add(create(template.ComponentId, scope.Item(template.Path, row),
                        () => retained?.Invoke() != false && row < surface.Data.ListCount(absolute)));
                }
            }
            catch
            {
                foreach (var child in additions) child.Dispose();
                throw;
            }
            return commit =>
            {
                if (!commit || _disposed)
                {
                    foreach (var child in additions) child.Dispose();
                    return;
                }
                for (int i = previous - 1; i >= count; i--)
                {
                    _children[i].Dispose();
                    _children.RemoveAt(i);
                }
                _children.AddRange(additions);
                ChildrenChanged?.Invoke();
                if (_active) foreach (var child in additions) child.Activate();
            };
        }
        Own(surface.Data.WatchExpansion(absolute, Prepare));
        Prepare()?.Invoke(true);
    }
    internal bool DependsOn(HashSet<string> changed) => changed.Contains(id) || _children.Any(c => c.DependsOn(changed));
    internal void Own(IDisposable lease) => _leases.Add(lease);

    private readonly List<PropertyBinding> _bindings = [];
    private readonly CancellationTokenSource _detached = new();
    private bool _active;
    internal CheckState Checks { get; private set; } = new(false, []);
    internal event Action<CheckState>? ChecksChanged;

    internal void Activate()
    {
        if (_active || _disposed) return;
        _active = true;
        foreach (var binding in _bindings) binding.Activate();
        foreach (var child in _children) child.Activate();
    }

    internal void Bind(JsonNode? value, Action<JsonNode?> apply) =>
        Observe(value, (resolved, pending) => { if (!pending) apply(resolved); });

    internal PropertyBinding Observe(JsonNode? value, Action<JsonNode?, bool> apply)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var binding = new PropertyBinding(surface, scope, catalog, session, value, apply);
        _bindings.Add(binding);
        if (_active) binding.Activate();
        binding.Refresh(true);
        return binding;
    }

    internal void ApplyChecks(JsonArray? rules)
    {
        if (rules == null) return;
        var results = new ValidationResult?[rules.Count];
        for (var i = 0; i < rules.Count; i++)
        {
            var index = i;
            if (rules[i] is not JsonObject rule || rule["condition"] is not JsonObject condition ||
                rule.Any(p => p.Key is not ("condition" or "message")) ||
                rule.ContainsKey("message") && rule["message"]?.GetValueKind() != System.Text.Json.JsonValueKind.String)
                throw new FormatException("Invalid check.");
            Observe(condition, (value, pending) =>
            {
                results[index] = pending ? null : ValidationResult.From(value, rule["message"]?.GetValue<string>());
                Checks = new(results.Any(r => r == null), results.OfType<ValidationResult>().ToArray());
                ChecksChanged?.Invoke(Checks);
            });
        }
    }

    internal Task<bool> InvokeAsync(JsonObject action, JsonObject? metadata = null, Action<JsonNode?>? completed = null) =>
        !_disposed && _active && Checks.IsValid && session != null
            ? new SurfaceActions(id, surface, scope, catalog, session).InvokeAsync(action, View, _detached.Token, metadata, completed)
            : Task.FromResult(false);

    internal Task WhenSettledAsync() => Task.WhenAll(_bindings.Select(binding => binding.Completion));

    internal bool Write(string path, JsonNode? value) => !_disposed && _active && surface.Data.Write(scope.Resolve(path), value);

    internal static string Display(JsonNode? value) => Evaluation.Display(value);

    internal void ApplyAccessibility(JsonObject? attributes)
    {
        if (attributes is null) return;
        if (attributes["label"] is { } label) Bind(label, v => AutomationProperties.SetName(View, Display(v)));
        if (attributes["description"] is { } description) Bind(description, v => AutomationProperties.SetHelpText(View, Display(v)));
        if (attributes["hidden"] is { } hidden)
            Bind(hidden, v => AutomationProperties.SetAccessibilityView(View,
                ValidationResult.Boolean(v) ? AccessibilityView.Raw : AccessibilityView.Content));
        AutomationProperties.SetLiveSetting(View, attributes["live"]?.GetValue<string>() switch
        {
            "polite" => AutomationLiveSetting.Polite,
            "assertive" => AutomationLiveSetting.Assertive,
            _ => AutomationLiveSetting.Off,
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _detached.Cancel();
        _detached.Dispose();
        ChildrenChanged = null;
        SlotFilled = null;
        ChecksChanged = null;
        MetadataChanged = null;
        PropertyChanged = null;
        _literals.Clear();
        _paths.Clear();
        _values.Clear();
        foreach (var binding in _bindings) binding.Dispose();
        _bindings.Clear();
        foreach (var lease in _leases) lease.Dispose();
        foreach (var child in _children) child.Dispose();
        _leases.Clear();
        _children.Clear();
    }
}
