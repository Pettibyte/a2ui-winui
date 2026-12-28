// Standalone opt-in: router.EnableVersionOne(new VersionOneHost { Peer = peer }).
// Use one router per authenticated connection. Dispose the router before reconnecting.
using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;

namespace A2UI.WinUI.Hosting;

/// <summary>One connection's outbound queue. A receipt means queued, not delivered or executed.</summary>
public interface IVersionOnePeer
{
    /// <summary>Nonblocking, non-reentrant enqueue. Metadata travels separately from the wire envelope.</summary>
    bool TrySend(JsonObject envelope, JsonObject? metadata);
}

/// <summary>Local outcomes only. No peer text, payload, identifier or model path is included.</summary>
public enum DiagnosticReason
{
    MissingData, Pending, EvaluationFailed, DisclosureDenied, MessageTooLarge, PeerUnavailable,
    PeerRejected, Cancelled, HostFailure, DuplicateId, InvalidId, HistoryFull, CallLimit, Timeout, DispatchFailed
}

/// <summary>Operation is a renderer-defined name, never application data.</summary>
public readonly record struct RendererDiagnostic(string Operation, DiagnosticReason Reason);

/// <summary>Snapshot of session replay protection. Generated outbound IDs use neither history.</summary>
public readonly record struct SessionCapacity(int IncomingRemaining, int AssignedRemaining, int DroppedReplies)
{
    public const int HistoryLimit = 16384;
    public const int MaxIdLength = 256;
    public const int MaxOutboundCharacters = Protocol.A2UIMessageParser.MaxLineLength;
}

/// <summary>Host authority for a single session. No data leaves the renderer by default.</summary>
public sealed record SurfaceWarning(string SurfaceId, string Code, string Message);

public sealed class VersionOneHost
{
    /// <summary>Optional local observer. Must be nonblocking, thread-safe and non-reentrant.</summary>
    public Action<RendererDiagnostic>? Diagnostic { get; init; }
    /// <summary>Local, redacted surface warnings. These are never sent to the peer.</summary>
    public Action<SurfaceWarning>? Warning { get; init; }

    /// <summary>Complete 1.0 catalog set. Omit for Basic only. Include BasicCatalog.V1 explicitly in a mixed set.</summary>
    public IReadOnlyList<Catalog> Catalogs
    {
        get => field ??= Array.AsReadOnly<Catalog>([BasicCatalog.V1]);
        init => field = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Catalog IDs allowed to omit native bindings. Does not register any catalog.</summary>
    public IReadOnlyList<string> PartialCatalogIds { get; init; } = [];
    /// <summary>Admit unknown component types in resolved catalogs in relaxed validation only.</summary>
    public bool AllowUnknownComponents { get; init; }
    /// <summary>Optional presentation of accepted but unavailable occurrences.</summary>
    public A2UIFallbacks? Fallbacks { get; init; }

    /// <summary>Show an inert layout for unknown Basic types or cycles on initial creation.
    /// No rejected definitions are retained. Strict validation and live updates always reject atomically.</summary>
    public bool ShowInitialFallbacks { get; init; }

    /// <summary>Connected hosts default to protocol fallback. Use ExplicitOnly for an allowlist.</summary>
    public AgentRoutingMode AgentRouting { get; init; } = AgentRoutingMode.ProtocolFallback;

    /// <summary>Omit for local rendering without RPC or action delivery.</summary>
    public IVersionOnePeer? Peer { get; init; }
    /// <summary>Approve the complete outbound envelope and metadata. Deny rather than partially synchronize.</summary>
    public Func<JsonObject, JsonObject?, bool>? AllowDisclosure { get; init; }
    /// <summary>Authorize full model synchronization at creation. Every send is also checked separately.</summary>
    public Func<string, bool>? AllowModelSync { get; init; }
    /// <summary>Host must verify a current physical gesture for the source control, not just focus.</summary>
    public Func<FrameworkElement, bool>? HasUserActivation { get; init; }
    /// <summary>Optional absolute base for relative links. No process or browser default is inferred.</summary>
    public Uri? LinkBase { get; init; }
    /// <summary>Host-controlled HTTP(S) navigation. Return false to decline; the renderer never starts a process.</summary>
    public Func<Uri, bool>? OpenUrl { get; init; }
    /// <summary>Upper bound on unresolved calls in either direction combined.</summary>
    public int CallLimit { get; init; } = 64;
    /// <summary>Maximum wait for one call. Expiration never causes replay.</summary>
    public TimeSpan CallTimeout { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Time source used for call deadlines and event timestamps.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;
    /// <summary>Locale for catalog functions.</summary>
    public CultureInfo Locale { get; init; } = CultureInfo.CurrentCulture;
    /// <summary>Time zone for catalog functions.</summary>
    public TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.Local;
}

/// <summary>Mounted 1.0 view. The router owns its lifetime and raises SurfaceDeleted on removal.</summary>
public sealed record VersionOneView(string SurfaceId, FrameworkElement Root);
