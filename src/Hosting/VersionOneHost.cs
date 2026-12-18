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

/// <summary>Host authority for a single session. No data leaves the renderer by default.</summary>
public sealed class VersionOneHost
{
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
