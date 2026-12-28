using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.UI.Dispatching;
using A2UI.WinUI.Actions;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;
using A2UI.WinUI.Telemetry;
using A2UI.WinUI.Theming;

namespace A2UI.WinUI.Hosting;

/// <summary>
/// Stateful per-window router. Parses inbound JSONL, dispatches to surface
/// hosts on the UI thread, and exposes events for the window to react to
/// (surface lifecycle).
///
/// Designed for single-window/multiple-surfaces — the spec leaves room for a
/// future multi-window mode but the v1 host stacks surfaces in TabView slots.
/// </summary>
public sealed class A2UIRouter : IDisposable
{
    /// <summary>
    /// Cap on concurrent surfaces. v0.8 deployments stack a small number of
    /// related surfaces per window; this bound keeps an adversarial agent from
    /// driving the host to OOM by creating unique surface IDs in a loop.
    /// </summary>
    internal const int MaxSurfaces = DataModelStore.MaxSurfaces;

    private readonly DispatcherQueue _dispatcher;
    private readonly DataModelStore _dataModel;
    private readonly ComponentRendererRegistry _registry;
    private readonly IActionSink? _actions;
    private readonly MediaResolver _media;
    private readonly MediaResolver? _ownedMedia;
    private readonly Func<string, string?>? _localize;
    private bool _disposed;

    public DataModelStore DataModel => _dataModel;
    private readonly Action<A2UILogLevel, string>? _logger;
    private readonly IA2UITelemetry _telemetry;
    private readonly Dictionary<string, SurfaceHost> _surfaces = new(StringComparer.Ordinal);
    private readonly Dictionary<string, VersionedSurface> _versioned = new(StringComparer.Ordinal);

    // Standalone opt-in only. Companion's existing action transport is not a 1.0 peer.
    internal NativeCatalog? Catalog { get; private set; }
    /// <summary>Read on the UI thread after enabling version one. Reset does not reclaim IDs.</summary>
    public SessionCapacity Capacity
    {
        get { RequireSession(); return Session!.Capacity; }
    }

    internal VersionOneSession? Session { get; private set; }
    /// <summary>Raised on the UI thread. Mount the supplied root until SurfaceDeleted.</summary>
    public event Action<VersionOneView>? VersionOneCreated;

    /// <summary>Opt into local 1.0 rendering on this connection. Call once on the owning UI thread before Push.
    /// Migration: with a peer and disclosure callback, undeclared calls now default to agent fallback.
    /// Set AgentRouting = AgentRoutingMode.ExplicitOnly to retain an allowlist. Review disclosure for every send.
    /// The complete catalog set is built and validated before the session or catalog is published; invalid
    /// input fails synchronously and leaves the router unconfigured for a corrected attempt.</summary>
    public void EnableVersionOne(VersionOneHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_dispatcher.HasThreadAccess || Catalog != null) throw new InvalidOperationException("Configure once on the UI thread.");
        var catalog = NativeCatalog.Create(host, host.Catalogs, _media);
        Session = new(host, Schedule, () => _versioned.Values.Select(surface => surface.Context));
        Catalog = catalog;
    }

    /// <summary>Install a catalog for future and compatible active surfaces.</summary>
    public void AddCatalog(Catalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        RequireSession();
        if (Session!.HasHandlers(catalog.Id))
            throw new ArgumentException("A handler already owns this catalog ID.", nameof(catalog));
        var candidate = NativeCatalog.Create(Session.Host, [catalog], _media, Catalog);
        var updates = CatalogUpdates(candidate, catalog.Id);
        Catalog = candidate;
        foreach (var (surface, captured) in updates) surface.UseCatalog(candidate, captured);
    }

    // Internal schema-driven conformance adapters use the same snapshot refresh as
    // public catalog registration after adding a schema and its inert factories.
    internal void RefreshCatalogSnapshots()
    {
        var catalog = Catalog ?? throw new InvalidOperationException("Enable 1.0 first.");
        foreach (var (surface, captured) in CatalogUpdates(catalog)) surface.UseCatalog(catalog, captured);
    }

    private List<(VersionedSurface Surface, SurfaceCatalogs Catalogs)> CatalogUpdates(NativeCatalog catalog, string? addedId = null)
    {
        var updates = new List<(VersionedSurface, SurfaceCatalogs)>();
        foreach (var surface in _versioned.Values)
        {
            if (addedId != null && !surface.CanUseCatalog(catalog, addedId)) continue;
            updates.Add((surface, surface.CaptureCatalog(catalog)));
        }
        return updates;
    }

    /// <summary>Registered catalogs in registration order, independent of peer capabilities.</summary>
    public IReadOnlyList<Catalog> Catalogs
    {
        get { RequireSession(); return Catalog!.Inventory; }
    }

    /// <summary>Return detached 1.0 capabilities. Request inline documents only for a peer that accepts them.</summary>
    public System.Text.Json.Nodes.JsonObject GetRendererCapabilities(bool includeInlineCatalogs = false)
    {
        RequireSession();
        return Catalog!.Capabilities(Session!, includeInlineCatalogs);
    }

    private void RequireSession()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_dispatcher.HasThreadAccess || Session == null || Catalog == null)
            throw new InvalidOperationException("Enable 1.0 first and use the owning UI thread.");
    }

    /// <summary>Allow an agent function after checking its resolved arguments. A denial never falls through.</summary>
    public void DeclareAgentFunction(string catalog, string name, Func<System.Text.Json.Nodes.JsonObject, bool> validate)
    {
        ArgumentNullException.ThrowIfNull(validate);
        RequireConfiguration();
        Catalog!.DeclareAgentFunction(catalog, name, validate);
    }

    /// <summary>Override the routing default for a trusted local catalog before mounting.
    /// False restricts this catalog to explicit routes. The per-envelope disclosure policy still applies to every request.</summary>
    public void ConfigureAgentRouting(string catalog, System.Text.Json.Nodes.JsonObject? declarations, bool allowUndeclared = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(catalog);
        RequireConfiguration();
        Catalog!.ConfigureRouting(catalog, declarations, allowUndeclared);
    }

    /// <summary>Expose a host operation to this authenticated peer. Validate arguments before running;
    /// return null for void. Honor cancellation and do not block the dispatcher.</summary>
    public void RegisterAgentCallable(string catalog, string name,
        Func<System.Text.Json.Nodes.JsonObject, bool> validate,
        Func<System.Text.Json.Nodes.JsonObject, CancellationToken, ValueTask<System.Text.Json.Nodes.JsonNode?>> execute)
    {
        ArgumentNullException.ThrowIfNull(validate);
        ArgumentNullException.ThrowIfNull(execute);
        RequireConfiguration();
        if (Catalog!.Handler(catalog, name) != null)
            throw new ArgumentException("The catalog already implements this function.", nameof(name));
        Session!.Register(catalog, name, new(validate, execute, AgentAllowed: true));
    }

    private void RequireConfiguration()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_dispatcher.HasThreadAccess || Session == null || _versioned.Count != 0)
            throw new InvalidOperationException("Configure 1.0 before mounting surfaces.");
    }

    internal event Action<VersionedSurface>? VersionedCreated;
    internal event Action<string>? VersionedError;
    internal event Action<SurfaceFault>? Rejected;
    internal ValidationPolicy Validation { get; set; } = new();

    public event EventHandler<SurfaceHost>? SurfaceCreated;
    public event EventHandler<SurfaceHost>? SurfaceRendered;
    public event EventHandler<string>? SurfaceDeleted;

    private A2UIRouter(
        DispatcherQueue dispatcher,
        MediaResolver media,
        bool ownedMedia,
        IActionSink? actions,
        Action<A2UILogLevel, string>? diagnostic,
        Func<string, string?>? localize,
        IA2UITelemetry? telemetry)
    {
        _dispatcher = dispatcher;
        _dataModel = new DataModelStore(Schedule, diagnostic);
        _ownedMedia = ownedMedia ? media : null;
        _media = media;
        _registry = ComponentRendererRegistry.BuildDefault(media);
        _actions = actions;
        _logger = diagnostic;
        _localize = localize;
        _telemetry = telemetry ?? NullA2UITelemetry.Instance;
    }

    /// <summary>
    /// Create on the UI thread. The router creates and owns its MediaResolver;
    /// disposing the router releases it, along with the HttpClient and
    /// connection pool inside. By default remote media is blocked. Supply an
    /// application media policy to authorize HTTPS hosts at creation.
    /// </summary>
    public static A2UIRouter Create(
        DispatcherQueue dispatcher,
        IActionSink? actions = null,
        Action<A2UILogLevel, string>? diagnostic = null,
        Func<string, string?>? localize = null,
        IA2UITelemetry? telemetry = null)
        => Create(dispatcher, default(MediaPolicy), actions, diagnostic, localize, telemetry);

    /// <summary>Create on the UI thread. The router owns the resolver and copies
    /// the application's approved media hosts at creation.</summary>
    public static A2UIRouter Create(
        DispatcherQueue dispatcher,
        MediaPolicy mediaPolicy,
        IActionSink? actions = null,
        Action<A2UILogLevel, string>? diagnostic = null,
        Func<string, string?>? localize = null,
        IA2UITelemetry? telemetry = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        return new(dispatcher, new MediaResolver(mediaPolicy, diagnostic), ownedMedia: true,
            actions, diagnostic, localize, telemetry);
    }

    /// <summary>Create with an explicit URL policy shared by resolution, navigation and native media.</summary>
    public static A2UIRouter CreateWithPolicy(
        DispatcherQueue dispatcher,
        UrlSecurityPolicy urlPolicy,
        IActionSink? actions = null,
        Action<A2UILogLevel, string>? diagnostic = null,
        Func<string, string?>? localize = null,
        IA2UITelemetry? telemetry = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(urlPolicy);
        return new(dispatcher, MediaResolver.Create(urlPolicy, diagnostic), ownedMedia: true,
            actions, diagnostic, localize, telemetry);
    }

    /// <summary>
    /// Create on the UI thread. The router renders through a caller-supplied
    /// MediaResolver and never disposes it: the caller owns it for its whole
    /// lifetime and must dispose it after the router. Allowlist only trusted
    /// HTTPS hosts on a resolver passed here.
    /// </summary>
    public static A2UIRouter CreateWithResolver(
        DispatcherQueue dispatcher,
        MediaResolver media,
        IActionSink? actions = null,
        Action<A2UILogLevel, string>? diagnostic = null,
        Func<string, string?>? localize = null,
        IA2UITelemetry? telemetry = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(media);
        return new(dispatcher, media, ownedMedia: false,
            actions, diagnostic, localize, telemetry);
    }

    /// <summary>
    /// Release all surfaces and stop accepting queued updates. On the UI thread
    /// the cleanup runs synchronously before this call returns. Off the UI thread
    /// the router stops accepting work immediately and the cleanup is enqueued,
    /// completing asynchronously on the UI thread; a rejected enqueue still
    /// releases the owned media resolver from the calling thread. Surfaces may
    /// still enumerate between an off-thread Dispose and its queued cleanup.
    /// </summary>
    public void Dispose()
    {
        if (Volatile.Read(ref _disposed)) return;
        Volatile.Write(ref _disposed, true);
        if (_dispatcher.HasThreadAccess)
        {
            Cleanup();
            return;
        }
        if (!_dispatcher.TryEnqueue(Cleanup))
        {
            // The dispatcher will never run the queued cleanup, so release
            // off-thread what can be released instead of leaking: the owned
            // MediaResolver's HttpClient disposal is thread-safe and cancels
            // in-flight fetches, and the 1.0 session's Dispose cancels its
            // generation CTS and clears its tracking sets. A rejected enqueue
            // means the dispatcher is already shutting down and session entry
            // points guard on the disposed flag, so the only residual race is
            // with a callback already running inline on the UI thread.
            Session?.Dispose();
            _ownedMedia?.Dispose();
        }
    }

    private void Cleanup()
    {
        try { Session?.Dispose(); Clear(); }
        finally { _ownedMedia?.Dispose(); }
    }

    /// <summary>
    /// Live view of the surfaces dictionary. Callers should NOT mutate or
    /// enumerate concurrently with router activity; for stable iteration use
    /// <see cref="SnapshotSurfaces"/>.
    /// </summary>
    public IReadOnlyDictionary<string, SurfaceHost> Surfaces => _surfaces;

    /// <summary>Stable snapshot of currently-known surfaces. Safe to enumerate.</summary>
    public IReadOnlyList<KeyValuePair<string, SurfaceHost>> SnapshotSurfaces()
    {
        var copy = new List<KeyValuePair<string, SurfaceHost>>(_surfaces.Count);
        foreach (var kv in _surfaces) copy.Add(kv);
        return copy;
    }

    /// <summary>Push a JSONL blob. Each line is parsed independently.</summary>
    public void Push(string jsonl)
    {
        foreach (var msg in A2UIMessageParser.ParseForRouter(jsonl, _logger, Session == null ? null :
            error => DispatchToUI(() => Session.Send("error", error)),
            (reason, path) => DispatchToUI(() => Rejected?.Invoke(new SurfaceFault(FaultCode.ValidationFailed, reason, path))),
            _dispatcher.HasThreadAccess && Catalog != null ? Catalog.ProtocolOf : null,
            ignoreLegacyTheme: Catalog != null && Validation is { Strict: false, IgnoreLegacyTheme: true }))
        {
            DispatchOnUI(msg);
        }
    }

    public void ResetAll() => DispatchToUI(Clear);

    private void Clear()
    {
        Session?.Reset();
        var removed = SnapshotSurfaces();
        _surfaces.Clear();
        var versioned = _versioned.Values.ToArray();
        _versioned.Clear();
        foreach (var surface in versioned)
        {
            surface.Dispose();
            _dataModel.Release(surface.Id);
        }
        _dataModel.RemoveAll();
        foreach (var (_, surface) in removed)
        {
            try { surface.Dispose(); }
            catch (Exception) { _logger?.Invoke(A2UILogLevel.Debug, "[A2UI] surface cleanup failed"); }
        }
        foreach (var id in removed.Select(pair => pair.Key).Concat(versioned.Select(surface => surface.Id)))
        {
            try { SurfaceDeleted?.Invoke(this, id); }
            catch (Exception) { _logger?.Invoke(A2UILogLevel.Warning, "[A2UI] surface deletion callback failed"); }
        }
    }

    private void DispatchOnUI(A2UIMessage msg)
    {
        DispatchToUI(() =>
        {
            try { Apply(msg); }
            catch (Exception) { _logger?.Invoke(A2UILogLevel.Error, "[A2UI] Router apply failed"); }
        });
    }

    /// <summary>
    /// Run <paramref name="action"/> on the UI thread, inline when already there.
    /// Returns false when the work was dropped instead: the dispatcher rejected
    /// the enqueue, or the router was disposed before/on the run. Every drop is
    /// counted through <see cref="IA2UITelemetry.DispatchDropped"/>; drops that
    /// happen synchronously are also logged by the caller.
    /// </summary>
    private bool Schedule(Action action)
    {
        if (!_dispatcher.HasThreadAccess)
        {
            if (!_dispatcher.TryEnqueue(() =>
            {
                if (Volatile.Read(ref _disposed))
                {
                    // Queued before Dispose but ran after it. Counted, not logged,
                    // so shutdown races stay quiet in the log.
                    _telemetry.DispatchDropped();
                    return;
                }
                action();
            }))
            {
                _telemetry.DispatchDropped();
                return false;
            }
            return true;
        }
        if (Volatile.Read(ref _disposed))
        {
            _telemetry.DispatchDropped();
            return false;
        }
        action();
        return true;
    }

    private void DispatchToUI(Action action)
    {
        if (!Schedule(action)) _logger?.Invoke(A2UILogLevel.Warning, "[A2UI] Router dispatch dropped");
    }

    private void Apply(A2UIMessage msg)
    {
        var legacyId = msg switch
        {
            SurfaceUpdateMessage update => update.SurfaceId,
            BeginRenderingMessage begin => begin.SurfaceId,
            DataModelUpdateMessage data => data.SurfaceId,
            DeleteSurfaceMessage delete => delete.SurfaceId,
            _ => null,
        };
        if (legacyId != null && _versioned.ContainsKey(legacyId))
        {
            VersionedError?.Invoke(FaultCode.IntegrityError.Wire());
            return;
        }
        switch (msg)
        {
            case SurfaceUpdateMessage su:
            {
                var host = GetOrCreateSurface(su.SurfaceId);
                if (host == null) break; // cap reached; logged inside GetOrCreateSurface
                host.ApplyComponents(su.Components);
                _telemetry.Push(string.Empty, "surfaceUpdate", su.Components.Count);
                break;
            }

            case BeginRenderingMessage br:
            {
                var host = GetOrCreateSurface(br.SurfaceId);
                if (host == null) break;
                host.BeginRendering(br.Root, br.Styles);
                SurfaceRendered?.Invoke(this, host);
                _telemetry.Push(string.Empty, "beginRendering", 1);
                break;
            }

            case DataModelUpdateMessage dmu:
            {
                // Data-only ids are not hosts, so the host count is not the cap.
                if (!_dataModel.TryEnsureSurface(dmu.SurfaceId))
                {
                    _logger?.Invoke(A2UILogLevel.Warning, $"[A2UI] surface cap ({MaxSurfaces}) reached; dropping update");
                    break;
                }
                _dataModel.ApplyDataModelUpdate(dmu.SurfaceId, dmu.Path, dmu.Contents);
                _telemetry.Push(string.Empty, "dataModelUpdate", dmu.Contents.Count);
                break;
            }

            case DeleteSurfaceMessage ds:
            {
                var hadHost = _surfaces.TryGetValue(ds.SurfaceId, out var existing);
                if (hadHost)
                {
                    existing!.Dispose();
                    _surfaces.Remove(ds.SurfaceId);
                    SurfaceDeleted?.Invoke(this, ds.SurfaceId);
                }
                var removedData = _dataModel.Remove(ds.SurfaceId);
                if (!hadHost && !removedData)
                    break;
                _telemetry.Push(string.Empty, "deleteSurface", 1);
                break;
            }

            case VersionedEnvelope envelope:
                if (Catalog is null) _logger?.Invoke(A2UILogLevel.Warning, "[A2UI] Versioned operation unavailable on this host");
                else
                {
                    SurfaceFault? fault = null;
                    try
                    {
                        if (ApplyVersioned(envelope, Catalog, out var detail) is { } error)
                            fault = new SurfaceFault(error, detail ?? "Surface operation rejected.");
                    }
                    catch (SurfaceFault issue) { fault = issue; }
                    if (fault == null) break;
                    if (envelope.Body["surfaceId"] is { } target)
                        Session?.Report(target.GetValue<string>(), fault.Kind, fault.Message, fault.Path);
                    Rejected?.Invoke(fault);
                    VersionedError?.Invoke(fault.Code);
                }
                break;

            case UnknownEnvelopeMessage:
                _logger?.Invoke(A2UILogLevel.Warning, "[A2UI] Unknown envelope kind; skipping");
                break;
        }
    }

    private FaultCode? ApplyVersioned(VersionedEnvelope envelope, NativeCatalog catalog, out string? detail)
    {
        detail = null;
        var body = envelope.Body;
        if (envelope.Operation is EnvelopeOperation.CallRendererFunction or EnvelopeOperation.AgentFunctionResponse)
        {
            if (Session == null) return FaultCode.InvalidFunctionCall;
            if (envelope.Operation == EnvelopeOperation.CallRendererFunction)
            {
                if (body["surfaceId"]?.GetValue<string>() is string target && _versioned.TryGetValue(target, out var owner))
                    catalog = owner.Catalog;
                Session.Dispatch(body, catalog.Functions, catalog);
            }
            else Session.Accept(body);
            return null;
        }
        var id = body["surfaceId"]!.GetValue<string>();
        if (envelope.Operation == EnvelopeOperation.CreateSurface)
        {
            if (_versioned.ContainsKey(id))
            {
                detail = "Surface already exists.";
                return FaultCode.IntegrityError;
            }
            if (_surfaces.ContainsKey(id) || !_dataModel.TryReserve(id)) return FaultCode.IntegrityError;
            VersionedSurface? created = null;
            List<SurfaceFault>? diagnostics = Session?.Host.ShowInitialFallbacks == true ? [] : null;
            try
            {
                if (body["sendDataModel"]?.GetValue<bool>() == true && Session?.CanSync(id) != true)
                    return FaultCode.IntegrityError;
                created = new VersionedSurface(catalog, body, Session);
                if (created.Update(body["components"] as System.Text.Json.Nodes.JsonArray, Validation, diagnostics) is { } invalid) return invalid;
                _versioned.Add(id, created);
            }
            finally
            {
                if (!_versioned.ContainsKey(id))
                {
                    _dataModel.Release(id);
                    created?.Dispose();
                }
            }
            created.Activate();
            VersionedCreated?.Invoke(created);
            VersionOneCreated?.Invoke(new(id, created.Root));
            if (diagnostics != null)
                foreach (var fault in diagnostics)
                {
                    if (!_versioned.TryGetValue(id, out var current) || current != created) break;
                    Session?.Report(id, fault.Kind, fault.Message);
                    VersionedError?.Invoke(fault.Code);
                }
            return null;
        }
        if (!_versioned.TryGetValue(id, out var surface))
        {
            // Do not echo arbitrary surface strings into human-readable diagnostics.
            detail = Identifier.Valid(id) ? $"Surface not found: {id}" : "Surface not found.";
            return envelope.Operation == EnvelopeOperation.DeleteSurface && !_dataModel.ContainsLegacy(id) ? null : FaultCode.IntegrityError;
        }
        switch (envelope.Operation)
        {
            case EnvelopeOperation.UpdateComponents:
                return surface.Update(body["components"]!.AsArray(), Validation);
            case EnvelopeOperation.UpdateDataModel:
                if (surface.Data.Write(body["path"]?.GetValue<string>() ?? "/", body["value"], out var failure)) return null;
                detail = failure?.Message;
                return FaultCode.DataError;
            case EnvelopeOperation.DeleteSurface:
                _versioned.Remove(id);
                _dataModel.Release(id);
                surface.Dispose();
                SurfaceDeleted?.Invoke(this, id);
                return null;
            default:
                return FaultCode.ValidationFailed;
        }
    }

    private SurfaceHost? GetOrCreateSurface(string surfaceId)
    {
        if (_surfaces.TryGetValue(surfaceId, out var existing)) return existing;
        if (_surfaces.Count >= MaxSurfaces || !_dataModel.TryEnsureSurface(surfaceId))
        {
            // Cap reached. The previous "degraded fallback" returned the first
            // existing surface, which corrupted unrelated surface state — a
            // surfaceUpdate aimed at the new id would clobber the components
            // of an entirely different surface. Skip the message instead and
            // let the cap log + telemetry counter signal the misbehavior.
            _logger?.Invoke(A2UILogLevel.Warning, $"[A2UI] surface cap ({MaxSurfaces}) reached; dropping update");
            return null;
        }

        var observable = _dataModel.GetOrCreate(surfaceId);
        var host = new SurfaceHost(surfaceId, observable, _registry, _actions, _logger, _localize);
        _surfaces[surfaceId] = host;
        SurfaceCreated?.Invoke(this, host);
        return host;
    }

}
