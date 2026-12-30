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
using Microsoft.UI.Xaml.Media;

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
    internal DependencyObject? VisualSlotParent { get; set; }
    internal bool SlotReplacedDirectly { get; set; }
    internal UIElement? SlotContentBeforeFill { get; set; }
    internal IReadOnlyList<MountedComponent> Children => _children;
    internal void Add(MountedComponent child) => _children.Add(child);

    private static DependencyObject? SlotParent(FrameworkElement view) =>
        VisualTreeHelper.GetParent(view) ?? view.Parent;

    private static bool Contains(DependencyObject? parent, FrameworkElement view) => parent switch
    {
        Panel panel => panel.Children.Contains(view),
        Border border => ReferenceEquals(border.Child, view),
        ContentPresenter presenter => ReferenceEquals(presenter.Content, view),
        ScrollViewer scroll => ReferenceEquals(scroll.Content, view),
        ContentControl content => ReferenceEquals(content.Content, view),
        _ => false,
    };

    internal void IndexSlotParents()
    {
        var parents = new Dictionary<FrameworkElement, DependencyObject>();
        var visited = new HashSet<DependencyObject>();
        void Walk(DependencyObject current)
        {
            if (!visited.Add(current)) return;
            switch (current)
            {
                case Panel panel:
                    foreach (var element in panel.Children.OfType<FrameworkElement>())
                    {
                        parents.TryAdd(element, panel);
                        Walk(element);
                    }
                    break;
                case Border border when border.Child is FrameworkElement child:
                    parents.TryAdd(child, border);
                    Walk(child);
                    break;
                case ContentPresenter presenter when presenter.Content is FrameworkElement child:
                    parents.TryAdd(child, presenter);
                    Walk(child);
                    break;
                case ScrollViewer scroll when scroll.Content is FrameworkElement child:
                    parents.TryAdd(child, scroll);
                    Walk(child);
                    break;
                case ContentControl content when content.Content is FrameworkElement child:
                    parents.TryAdd(child, content);
                    Walk(child);
                    break;
            }
        }
        Walk(View);
        foreach (var child in _children)
            if (parents.TryGetValue(child.View, out var parent)) child.VisualSlotParent = parent;
    }

    private DependencyObject? ParentOf(FrameworkElement view) =>
        _children.FirstOrDefault(child => ReferenceEquals(child.View, view))?.VisualSlotParent ??
        (Contains(View, view) ? View : null) ?? SlotParent(view);

    private bool CanReplaceView(FrameworkElement view) => ParentOf(view) is Panel or Border or ContentControl or ContentPresenter or ScrollViewer;

    private bool TryReplaceView(FrameworkElement oldView, FrameworkElement newView) =>
        TryReplaceIn(ParentOf(oldView), oldView, newView);

    private static void CopySlotLayout(FrameworkElement oldView, FrameworkElement newView)
    {
        newView.HorizontalAlignment = oldView.HorizontalAlignment;
        newView.VerticalAlignment = oldView.VerticalAlignment;
        Grid.SetRow(newView, Grid.GetRow(oldView));
        Grid.SetColumn(newView, Grid.GetColumn(oldView));
        Grid.SetRowSpan(newView, Grid.GetRowSpan(oldView));
        Grid.SetColumnSpan(newView, Grid.GetColumnSpan(oldView));
    }

    private static bool TryReplaceIn(DependencyObject? parent, FrameworkElement oldView, FrameworkElement newView)
    {
        if (parent is not (Panel or Border or ContentPresenter or ScrollViewer or ContentControl)) return false;
        CopySlotLayout(oldView, newView);
        switch (parent)
        {
            case Panel panel:
                var index = panel.Children.IndexOf(oldView);
                if (index < 0) return false;
                panel.Children.RemoveAt(index);
                panel.Children.Insert(index, newView);
                return true;
            case Border border when ReferenceEquals(border.Child, oldView):
                border.Child = newView;
                return true;
            case ContentPresenter presenter when ReferenceEquals(presenter.Content, oldView):
                presenter.Content = newView;
                return true;
            case ScrollViewer scroll when ReferenceEquals(scroll.Content, oldView):
                scroll.Content = newView;
                return true;
            case ContentControl content when ReferenceEquals(content.Content, oldView):
                content.Content = newView;
                return true;
            default:
                return false;
        }
    }

    internal bool CanStageSlot(int position)
    {
        var child = _children[position];
        // An empty border can still be filled before it is attached. Grid
        // containers skip collapsed children, so only attached ones are indexed.
        if (child.View is Border { Child: null } && child.Omitted)
            return View is not Grid || ((Grid)View).Children.Contains(child.View);
        return CanReplaceView(child.View);
    }

    internal bool StageSlot(int position, MountedComponent replacement)
    {
        var placeholder = _children[position];
        replacement.SlotIndex = placeholder.SlotIndex;
        var slotParent = placeholder.VisualSlotParent ?? ParentOf(placeholder.View);
        Border? container = placeholder.View as Border;
        void UseBorder(Border border)
        {
            // Preserve the original fast path for an empty border. Visible
            // fallbacks use direct visual replacement when their parent is known.
            placeholder.SlotContentBeforeFill = border.Child;
            border.Visibility = Visibility.Visible;
            border.Child = replacement.View;
            replacement.SlotContainer = border;
            replacement.VisualSlotParent = border;
        }
        if (container is { Child: null } && placeholder.Omitted) UseBorder(container);
        else if (TryReplaceView(placeholder.View, replacement.View))
        {
            placeholder.SlotReplacedDirectly = true;
            replacement.SlotContainer = null;
            replacement.VisualSlotParent = slotParent;
        }
        else if (container != null) UseBorder(container);
        else return false;
        _children[position] = replacement;
        replacement.InheritHidden(_hidden || _ancestorHidden);
        SlotFilled?.Invoke(position);
        return true;
    }

    internal void RestoreSlot(int position, MountedComponent placeholder)
    {
        var current = _children[position];
        if (placeholder.SlotReplacedDirectly)
        {
            if (!TryReplaceView(current.View, placeholder.View))
                throw new InvalidOperationException("The replaced slot could not be restored.");
            placeholder.SlotReplacedDirectly = false;
        }
        else if (placeholder.View is Border container)
        {
            container.Child = placeholder.SlotContentBeforeFill;
            placeholder.SlotContentBeforeFill = null;
            if (placeholder.Omitted) placeholder.View.Visibility = Visibility.Collapsed;
        }
        _children[position] = placeholder;
        SlotFilled?.Invoke(position);
    }
    internal event Action? ChildrenChanged;

    // The slot belongs to the original declaration, even if an earlier list
    // was clipped or an earlier child could not be admitted.
    internal int SlotIndex { get; set; }
    internal long MountOrder { get; private set; }
    private IReadOnlyList<ChildPlanEntry>? _plan;
    private Func<string, BindingScope, Func<bool>?, int, MountedComponent?>? _expand;
    private Func<bool>? _admitted;
    private int[] _templateCounts = [];
    internal bool Retained => !_disposed && _admitted?.Invoke() != false;

    internal void SetPlan(IReadOnlyList<ChildPlanEntry> plan,
        Func<string, BindingScope, Func<bool>?, int, MountedComponent?> create, Func<bool>? admitted)
    {
        _plan = plan;
        _expand = create;
        _admitted = admitted;
        if (plan.Any(entry => entry.IsTemplate))
        {
            MountOrder = _budget!.NextOrder();
            _templateCounts = new int[plan.Count];
            Own(surface.Data.WatchExpansion("/", PrepareExpansion));
        }
    }

    private int RowCount(ChildPlanEntry entry) =>
        Math.Min(surface.Data.ListCount(scope.Resolve(entry.ModelPath!)), surface.Limits.MaxDynamicChildListSize);

    // Watchers make reservations only. A removed row's descendants must
    // neither reserve the same capacity twice nor materialize new children.
    private Action<bool>? PrepareExpansion()
    {
        if (!Retained) return null;
        var changed = false;
        int released = 0;
        for (int i = 0; i < _plan!.Count; i++)
        {
            var entry = _plan[i];
            if (!entry.IsTemplate) continue;
            var count = RowCount(entry);
            if (count == _templateCounts[i]) continue;
            changed = true;
            if (count >= _templateCounts[i]) continue;
            foreach (var child in _children)
                if (child.SlotIndex == i && child.Scope.Index >= count)
                    released += child.BudgetedCount();
        }
        if (changed) _budget!.Queue(this, released);
        return null;
    }

    private int BudgetedCount() => (_ownsBudget ? 1 : 0) + _children.Sum(child => child.BudgetedCount());

    // Entries for one static child list are contiguous in the source plan.
    // Preserve the original ordinals and cap each list independently.
    private IEnumerable<int> Slots()
    {
        int start = 0;
        for (int i = 0; i < _plan!.Count; i++)
        {
            if (_plan[i].Pointer != _plan[start].Pointer) start = i;
            if (i - start < surface.Limits.MaxDynamicChildListSize) yield return i;
        }
    }

    // Initial mounting and retries share the same expansion rules. Existing
    // children are ordered by slot and row. Their declaration is immutable
    // for the lifetime of this parent, so a single cursor suffices.
    private bool Expand(List<MountedComponent> result, List<MountedComponent>? added = null)
    {
        var truncated = false;
        int cursor = 0;
        foreach (var slot in Slots())
        {
            var entry = _plan![slot];
            int count = entry.IsTemplate ? RowCount(entry) : 1;
            if (added == null && entry.IsTemplate) _templateCounts[slot] = count;
            while (cursor < _children.Count && _children[cursor].SlotIndex < slot) cursor++;
            for (int row = 0; row < count; row++)
            {
                if (added != null && cursor < _children.Count && _children[cursor].SlotIndex == slot &&
                    (!entry.IsTemplate || _children[cursor].Scope.Index == row))
                {
                    result.Add(_children[cursor++]);
                    continue;
                }
                if (!_budget!.CanAcquire)
                {
                    truncated = true;
                    break;
                }
                var childScope = scope;
                var retained = _admitted;
                if (entry.IsTemplate)
                {
                    int index = row;
                    childScope = scope.Item(entry.ModelPath!, index);
                    retained = () => Retained && index < RowCount(entry);
                }
                var child = _expand!(entry.ComponentId, childScope, retained, slot)!;
                result.Add(child);
                added?.Add(child);
            }
        }
        return truncated;
    }

    internal void MaterializePlan() => _budget!.MarkTruncated(this, Expand(_children));

    internal Action<bool> Reconcile()
    {
        var next = new List<MountedComponent>();
        var added = new List<MountedComponent>();
        try
        {
            _budget!.MarkTruncated(this, Expand(next, added));
        }
        catch
        {
            foreach (var child in added) child.Dispose();
            throw;
        }
        return commit =>
        {
            if (!commit || _disposed)
            {
                foreach (var child in added) child.Dispose();
                return;
            }
            foreach (var slot in Slots())
                if (_plan![slot].IsTemplate) _templateCounts[slot] = RowCount(_plan[slot]);
            if (added.Count == 0 && next.Count == _children.Count) return;
            if (_hidden || _ancestorHidden)
                foreach (var child in added) child.InheritHidden(true);
            if (next.Count - added.Count < _children.Count)
            {
                var kept = next.ToHashSet();
                foreach (var child in _children)
                    if (!kept.Contains(child)) child.Dispose();
            }
            _children.Clear();
            _children.AddRange(next);
            ChildrenChanged?.Invoke();
            if (_active) foreach (var child in added) child.Activate();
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
