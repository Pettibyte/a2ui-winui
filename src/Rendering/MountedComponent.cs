// One subscription owner per occurrence, not per definition. Use Bind for model-backed properties.
using A2UI.WinUI.Protocol;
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
internal sealed class MountedComponent(string id, SurfaceContext surface, BindingScope scope, NativeCatalog catalog, VersionOneSession? session,
    string? sourceCatalog = null, ResolverBudget? budget = null, bool counted = false) : IDisposable
{
    private ResolverBudget? _budget = budget;
    private bool _ownsBudget = counted;
    internal bool Disposed => _disposed;
    internal bool BudgetedOccurrence => _ownsBudget;
    internal string? SourceCatalogId { get; } = sourceCatalog ?? surface.Catalog;
    internal JsonObject? Definition { get; set; }
    internal MediaLoadBudget MediaBudget { get; init; } = new();
    internal SurfaceContext SurfaceContext => surface;
    // A pending child occupies its position with an inert view until its definition arrives.
    internal bool Omitted { get; set; }
    internal Action? OnPresentation { get; set; }
    internal Action? OnRetire { get; set; }
    internal bool Pending { get; private set; }
    internal void MarkPending() => Pending = true;
    private Action? _activateMedia;
    private readonly List<IDisposable> _leases = [];
    private readonly List<MountedComponent> _children = [];
    private bool _disposed;
    internal string DefinitionId => id;

    internal void TransferBudgetTo(MountedComponent replacement)
    {
        if (_budget == null || !ReferenceEquals(_budget, replacement._budget) || replacement._ownsBudget) return;
        replacement._budget = _budget;
        replacement._ownsBudget = true;
        _ownsBudget = false;
    }
    internal Uri? ResolvePlayback(string url) => _disposed ? null : catalog.Media?.TryResolveResolvedMediaUri(url);
    internal Task<Microsoft.UI.Xaml.Media.ImageSource?> LoadImageAsync(string url, CancellationToken cancellation) =>
        !_disposed && catalog.Media is { } media ? media.LoadResolvedImageAsync(url, cancellation)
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
    internal bool TryValueOf(string name, out JsonNode? value)
    {
        value = null;
        if (!_values.ContainsKey(name)) return false;
        value = _values[name]?.DeepClone();
        return true;
    }
    internal bool Writable(string name) => !_disposed && _active && _paths.ContainsKey(name);
    internal bool WriteProperty(string name, JsonNode? value) => Writable(name) && Write(_paths[name], value);

    private readonly Dictionary<string, Action<JsonNode?>> _literals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _lastBlockedUrls = new(StringComparer.Ordinal);
    private readonly List<string> _stagedUrlWarnings = [];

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
        if (input is JsonObject { Count: 1 } binding && binding[EnvelopeKeys.Path] is JsonValue path) _paths.Add(name, path.GetValue<string>());
        void Set(JsonNode? result)
        {
            result = FilterUrl(name, result);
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

    // Resolve like any property during staging, but never initiate I/O before commit.
    internal void BindMedia(string name, JsonNode? input, Action<JsonNode?> apply)
    {
        BindProperty(name, input, value => { if (_active) apply(value); });
        _activateMedia += () => { if (_values.TryGetValue(name, out var value)) apply(value); };
    }

    internal bool CanPatch(string key) => _literals.ContainsKey(key);
    internal void Patch(string key, JsonNode value) => _literals[key](value.DeepClone());
    internal FrameworkElement View { get; set; } = new Border();
    // The stable view a parent arranged for this slot when a pending child was later filled.
    // Presenting the container keeps borrowed views addable on every snapshot.
    internal FrameworkElement? SlotContainer { get; set; }
    internal IReadOnlyList<MountedComponent> Children => _children;
    internal void Add(MountedComponent child) => _children.Add(child);
    internal void StageSlot(int position, MountedComponent replacement)
    {
        var container = (Border)_children[position].View;
        container.Visibility = Visibility.Visible;
        container.Child = replacement.View;
        replacement.SlotContainer = container;
        _children[position] = replacement;
        replacement.InheritHidden(_hidden || _ancestorHidden);
        SlotFilled?.Invoke(position);
    }

    internal void RestoreSlot(int position, MountedComponent placeholder)
    {
        ((Border)placeholder.View).Child = null;
        if (placeholder.Omitted) placeholder.View.Visibility = Visibility.Collapsed;
        _children[position] = placeholder;
        SlotFilled?.Invoke(position);
    }
    internal event Action? ChildrenChanged;

    internal void Repeat(ChildTemplate template, Func<string, BindingScope, Func<bool>, MountedComponent?> create,
        Func<bool>? retained)
    {
        var absolute = scope.Resolve(template.Path);
        Action<bool>? Prepare()
        {
            // An absolute inner binding can grow in the same write that removes
            // its enclosing row. Only materialize occurrences admitted by Fits.
            if (_disposed || retained?.Invoke() == false) return null;
            var count = Math.Min(surface.Data.ListCount(absolute), surface.Limits.MaxDynamicChildListSize);
            var previous = _children.Count;
            if (count == previous && _budget?.HasTruncated != true) return null;
            var additions = new List<MountedComponent>();
            var truncated = false;
            try
            {
                for (int i = previous; i < count; i++)
                {
                    int row = i;
                    var child = create(template.ComponentId, scope.Item(template.Path, row),
                        () => retained?.Invoke() != false && row < surface.Data.ListCount(absolute));
                    if (child == null)
                    {
                        truncated = true;
                        _budget?.MarkTruncated(this, true);
                        break;
                    }
                    additions.Add(child);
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
                if (_hidden || _ancestorHidden)
                    foreach (var child in additions) child.InheritHidden(true);
                ChildrenChanged?.Invoke();
                if (_active) foreach (var child in additions) child.Activate();
                if (!truncated) _budget?.MarkTruncated(this, false);
            };
        }
        Own(surface.Data.WatchExpansion(absolute, Prepare));
        Prepare()?.Invoke(true);
    }

    // Host plan expansion. Template slots track their row counts so sibling slots can
    // compute positions. One reconciling commit per model revision keeps sibling slots
    // from staging against a stale child list.
    private IReadOnlyList<ChildPlanEntry>? _plan;
    private Func<string, BindingScope, Func<bool>?, int, MountedComponent?>? _expand;
    private Func<bool>? _admitted;
    private int[] _templateCounts = [];

    internal void SetPlan(IReadOnlyList<ChildPlanEntry> plan,
        Func<string, BindingScope, Func<bool>?, int, MountedComponent?> create, Func<bool>? admitted)
    {
        _plan = plan;
        _expand = create;
        _admitted = admitted;
        _templateCounts = new int[plan.Count];
    }

    internal int TemplateCount(int index) => index < _templateCounts.Length ? _templateCounts[index] : 0;

    // Build the initial child list from the plan. A factory failure propagates so the
    // caller disposes the partially built occurrence before anything is published.
    internal void MaterializePlan()
    {
        if (_plan is not { } plan || _admitted?.Invoke() == false) return;
        for (int i = 0; i < plan.Count; i++)
        {
            var entry = plan[i];
            if (!entry.IsTemplate)
            {
                var child = _expand!(entry.ComponentId, scope, _admitted, i);
                if (child == null) _budget?.MarkTruncated(this, true);
                else _children.Add(child);
                continue;
            }
            var absolute = scope.Resolve(entry.ModelPath!);
            var count = Math.Min(surface.Data.ListCount(absolute), surface.Limits.MaxDynamicChildListSize);
            _templateCounts[i] = count;
            for (int row = 0; row < count; row++)
            {
                int index = row;
                var child = _expand!(entry.ComponentId, scope.Item(entry.ModelPath!, index),
                    () => _admitted?.Invoke() != false && index < surface.Data.ListCount(absolute), i);
                if (child == null)
                {
                    _budget?.MarkTruncated(this, true);
                    break;
                }
                _children.Add(child);
            }
        }
    }

    // Expansion watches prepare on every write, unlike ordinary path-filtered
    // bindings. One lease covers every slot, including a retry after rollback.
    internal void WatchTemplates()
    {
        if (_plan?.Any(entry => entry.IsTemplate) == true)
            Own(surface.Data.WatchExpansion("/", PrepareExpansion));
    }

    internal Action<bool>? PrepareExpansion()
    {
        if (_disposed || _plan is not { } plan) return null;
        if (_admitted?.Invoke() == false) return null;
        var changed = false;
        for (int i = 0; i < plan.Count; i++)
            if (plan[i].IsTemplate && _templateCounts[i] != surface.Data.ListCount(scope.Resolve(plan[i].ModelPath!)))
            {
                changed = true;
                break;
            }
        if (!changed && _budget?.HasTruncated != true) return null;
        return Stage(plan);
    }

    // Reconcile the child list against the plan in one pass. Existing occurrences keep
    // their views; only genuinely new rows are created and only unmatched children are
    // released. A creation failure disposes the staged rows and propagates, so the
    // model write rolls back without publishing a partial surface.
    private Action<bool> Stage(IReadOnlyList<ChildPlanEntry> plan)
    {
        var kept = new List<MountedComponent>();
        var added = new List<MountedComponent>();
        var removed = new List<MountedComponent>();
        var truncated = false;
        var reserved = false;
        try
        {
            // Match existing edges first. Stale subtrees reserve their capacity
            // before any replacement is allocated, so recovery works at the cap.
            var planned = new List<(string Id, BindingScope Scope, Func<bool>? Retained, int Slot,
                MountedComponent? Existing)>();
            var plannedMatched = new HashSet<MountedComponent>();
            var plannedCursor = 0;
            MountedComponent? TakePlanned(string id, BindingScope slotScope)
            {
                for (var i = plannedCursor; i < _children.Count; i++)
                {
                    if (!plannedMatched.Contains(_children[i]) && _children[i].DefinitionId == id &&
                        _children[i].Scope == slotScope)
                    {
                        plannedMatched.Add(_children[i]);
                        plannedCursor = i + 1;
                        return _children[i];
                    }
                }
                return null;
            }
            void Plan(string childId, BindingScope childScope, Func<bool>? retained, int slot)
            {
                var existing = TakePlanned(childId, childScope);
                planned.Add((childId, childScope, retained, slot, existing));
            }
            for (var i = 0; i < plan.Count; i++)
            {
                var entry = plan[i];
                if (!entry.IsTemplate)
                {
                    Plan(entry.ComponentId, scope, _admitted, i);
                    continue;
                }
                var absolute = scope.Resolve(entry.ModelPath!);
                var count = Math.Min(surface.Data.ListCount(absolute), surface.Limits.MaxDynamicChildListSize);
                for (var row = 0; row < count; row++)
                {
                    var index = row;
                    Plan(entry.ComponentId, scope.Item(entry.ModelPath!, index),
                        () => _admitted?.Invoke() != false && index < surface.Data.ListCount(absolute), i);
                }
            }
            removed.AddRange(_children.Where(child => !plannedMatched.Contains(child)));
            int BudgetedCount(MountedComponent node) => (node.BudgetedOccurrence ? 1 : 0) +
                node.Children.Sum(BudgetedCount);
            var reserve = removed.Sum(BudgetedCount);
            if (reserve > 0 && _budget != null)
            {
                _budget.Reserve(reserve);
                reserved = true;
            }

            foreach (var (childId, childScope, retained, slot, existing) in planned)
            {
                var occurrence = existing ?? _expand!(childId, childScope, retained, slot);
                if (occurrence == null)
                {
                    truncated = true;
                    _budget?.MarkTruncated(this, true);
                    continue;
                }
                kept.Add(occurrence);
                if (existing == null) added.Add(occurrence);
            }
        }
        catch
        {
            foreach (var occurrence in added) occurrence.Dispose();
            if (reserved) _budget?.ClearReserve();
            throw;
        }
        return commit =>
        {
            if (!commit || _disposed)
            {
                foreach (var occurrence in added) occurrence.Dispose();
                if (reserved) _budget?.ClearReserve();
                return;
            }
            if (_hidden || _ancestorHidden)
                foreach (var occurrence in added) occurrence.InheritHidden(true);
            _children.Clear();
            _children.AddRange(kept);
            foreach (var child in removed) child.Dispose();
            if (reserved) _budget?.ClearReserve();
            for (var i = 0; i < plan.Count; i++)
                if (plan[i].IsTemplate) _templateCounts[i] = Math.Min(
                    surface.Data.ListCount(scope.Resolve(plan[i].ModelPath!)), surface.Limits.MaxDynamicChildListSize);
            ChildrenChanged?.Invoke();
            if (_active) foreach (var occurrence in added) occurrence.Activate();
            if (!truncated) _budget?.MarkTruncated(this, false);
        };
    }
    internal bool DependsOn(HashSet<string> changed) => changed.Contains(id) || _children.Any(c => c.DependsOn(changed));
    internal void Own(IDisposable lease) => _leases.Add(lease);

    private readonly List<PropertyBinding> _bindings = [];
    private readonly CancellationTokenSource _detached = new();
    internal CancellationToken Lifetime => _detached.Token;
    private bool _active;
    internal bool Active => _active && !_disposed;
    internal void ReportCallbackFailure() => session?.LocalError(FaultCode.ValidationFailed, "Host component callback failed.");
    internal CheckState Checks { get; private set; } = new(false, []);
    internal event Action<CheckState>? ChecksChanged;
    internal event Action<RendererDiagnostic>? Diagnostic;
    private List<RendererDiagnostic>? _stagedDiagnostics;

    private void ReportDiagnostic(RendererDiagnostic diagnostic)
    {
        if (_disposed) return;
        // Props and checks can evaluate before the external builder registers its observer.
        if (!_active) (_stagedDiagnostics ??= []).Add(diagnostic);
        else Diagnostic?.Invoke(diagnostic);
    }

    internal void Activate()
    {
        if (_active || _disposed) return;
        _active = true;
        foreach (var warning in _stagedUrlWarnings) session?.LocalWarning(surface.Id, FaultCode.UrlBlocked, warning);
        _stagedUrlWarnings.Clear();
        if (_stagedDiagnostics is { } initial)
        {
            _stagedDiagnostics = null;
            foreach (var diagnostic in initial) ReportDiagnostic(diagnostic);
        }
        OnPresentation?.Invoke();
        OnPresentation = null;
        _activateMedia?.Invoke();
        _activateMedia = null;
        foreach (var binding in _bindings) binding.Activate();
        foreach (var child in _children) child.Activate();
    }

    internal void ObserveProperty(string name, JsonNode? value, Action<JsonNode?, bool> apply) =>
        Observe(value, (resolved, pending) =>
        {
            if (pending) { apply(null, true); return; }
            apply(FilterUrl(name, resolved), false);
        });

    private JsonNode? FilterUrl(string name, JsonNode? value)
    {
        if (value == null) return null;
        var component = Definition?["component"]?.GetValue<string>();
        var plan = catalog.UrlPlan(SourceCatalogId, component, name);
        if (plan == null) return value;
        var info = new UrlCheckInfo
        {
            SurfaceId = surface.Id,
            CatalogId = SourceCatalogId,
            ComponentType = component,
            ComponentId = DefinitionId,
            PropertyName = name,
        };
        return plan.Apply(value, (text, context) => catalog.UrlPolicy.Apply(text, context, info),
            (raw, redacted) => ReportUrlBlocked(name, raw, redacted));
    }

    private void ReportUrlBlocked(string name, string raw, string redacted)
    {
        if (session == null) return;
        // Keep only the latest rejection per property on this occurrence.
        if (_lastBlockedUrls.TryGetValue(name, out var previous) && previous == raw) return;
        _lastBlockedUrls[name] = raw;
        if (_active) session.LocalWarning(surface.Id, FaultCode.UrlBlocked, redacted);
        else _stagedUrlWarnings.Add(redacted);
    }

    internal void Bind(JsonNode? value, Action<JsonNode?> apply) =>
        Observe(value, (resolved, pending) => { if (!pending) apply(resolved); });

    internal PropertyBinding Observe(JsonNode? value, Action<JsonNode?, bool> apply)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var binding = new PropertyBinding(surface, scope, catalog, session, value, apply, ReportDiagnostic);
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
            var isFunctionCall = condition.ContainsKey(EnvelopeKeys.Call);
            var ruleMessage = rule["message"]?.GetValue<string>();
            Observe(condition, (value, pending) =>
            {
                results[index] = pending ? null : ValidationResult.From(value, ruleMessage, isFunctionCall);
                Checks = new(results.Any(r => r == null), results.OfType<ValidationResult>().ToArray());
                ChecksChanged?.Invoke(Checks);
            });
        }
    }

    private SurfaceActions? Actions => !_disposed && _active && Checks.IsValid && session != null
        ? new SurfaceActions(id, surface, scope, catalog, session, SourceCatalogId) : null;

    internal bool TryDispatchEvent(string name, JsonObject? context, JsonObject? metadata, string? userMessage)
    {
        if (Actions is not { } actions) return false;
        var result = actions.DispatchEvent(name, context, metadata, userMessage, Lifetime);
        if (result.Reason is { } reason) ReportDiagnostic(new("action", reason));
        return result.Succeeded;
    }

    internal async Task<ComponentActionResult> CallAgentAsync(string name, JsonObject arguments,
        CancellationToken cancellation, string? catalogId)
    {
        if (_disposed || cancellation.IsCancellationRequested)
            return new(ComponentActionStatus.Cancelled, Reason: DiagnosticReason.Cancelled);
        if (Actions is not { } actions) return new(ComponentActionStatus.Failed);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(Lifetime, cancellation);
        var result = await actions.CallAgentAsync(name, arguments, catalogId, View, linked.Token);
        if (linked.IsCancellationRequested) return new(ComponentActionStatus.Cancelled, Reason: DiagnosticReason.Cancelled);
        if (result.Reason is { } reason) ReportDiagnostic(new("action", reason));
        return result;
    }

    internal async Task<ComponentActionResult> InvokeWithResultAsync(JsonObject action, JsonObject? metadata)
    {
        if (Actions is not { } actions)
            return _disposed ? new(ComponentActionStatus.Cancelled, Reason: DiagnosticReason.Cancelled)
                : new(ComponentActionStatus.Failed);
        // Function calls belong to this occurrence. An event already being resolved
        // belongs to the surface so component replacement cannot change its origin.
        var actionLifetime = action["event"] is JsonObject ? surface.Token : Lifetime;
        var result = await actions.InvokeWithResultAsync(action, View, actionLifetime, metadata);
        if (result.Reason is { } reason) ReportDiagnostic(new("action", reason));
        return result;
    }

    internal async Task<bool> InvokeAsync(JsonObject action, JsonObject? metadata = null) =>
        (await InvokeWithResultAsync(action, metadata)).Succeeded;

    internal Task WhenSettledAsync() => Task.WhenAll(_bindings.Select(binding => binding.Completion));

    internal bool Write(string path, JsonNode? value) => !_disposed && _active && surface.Data.Write(scope.Resolve(path), value);

    internal static string Display(JsonNode? value) => Evaluation.Display(value);

    // Raw excludes just one peer, not its descendants. Carry the effective hidden
    // state through occurrence slots and restore each view's original focus policy.
    private bool _hidden, _ancestorHidden, _effectiveHidden;
    private readonly Dictionary<FrameworkElement, (AccessibilityView View, bool TabStop)> _visibleState = [];

    private static IEnumerable<FrameworkElement> OwnedElements(FrameworkElement view, HashSet<FrameworkElement> slots)
    {
        // A Modal can reuse its trigger's native Button. Only its owning slot snapshots it.
        if (slots.Contains(view)) yield break;
        yield return view;
        if (view is Panel panel)
            foreach (var child in panel.Children.OfType<FrameworkElement>())
                foreach (var element in OwnedElements(child, slots)) yield return element;
    }

    private void InheritHidden(bool hidden)
    {
        _ancestorHidden = hidden;
        RefreshHidden();
    }

    private void RefreshHidden()
    {
        bool hidden = _hidden || _ancestorHidden;
        if (hidden == _effectiveHidden) return;
        _effectiveHidden = hidden;
        if (hidden)
        {
            foreach (var element in OwnedElements(View, _children.Select(c => c.View).ToHashSet()))
            {
                _visibleState.Add(element, (AutomationProperties.GetAccessibilityView(element), element.IsTabStop));
                AutomationProperties.SetAccessibilityView(element, AccessibilityView.Raw);
                element.IsTabStop = false;
            }
        }
        else
        {
            foreach (var (element, original) in _visibleState)
            {
                AutomationProperties.SetAccessibilityView(element, original.View);
                element.IsTabStop = original.TabStop;
            }
            _visibleState.Clear();
        }
        foreach (var child in _children) child.InheritHidden(hidden);
    }

    internal void ApplyAccessibility(JsonObject? attributes)
    {
        if (attributes is null) return;
        if (attributes["label"] is { } label) Bind(label, v => AutomationProperties.SetName(View, Display(v)));
        if (attributes["description"] is { } description) Bind(description, v => AutomationProperties.SetHelpText(View, Display(v)));
        if (attributes["hidden"] is { } hidden)
            Bind(hidden, v =>
            {
                _hidden = ValidationResult.Boolean(v);
                RefreshHidden();
            });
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
        if (_ownsBudget)
        {
            _ownsBudget = false;
            _budget?.Release(this);
        }
        _budget = null;
        OnRetire?.Invoke();
        OnRetire = null;
        OnPresentation = null;
        // Cancel without disposing: the token stays queryable for stale-callback checks afterwards.
        try { _detached.Cancel(); }
        catch (AggregateException) { ReportCallbackFailure(); }
        ChildrenChanged = null;
        SlotFilled = null;
        ChecksChanged = null;
        Diagnostic = null;
        _stagedDiagnostics = null;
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
        _activateMedia = null;
        _children.Clear();
    }
}
