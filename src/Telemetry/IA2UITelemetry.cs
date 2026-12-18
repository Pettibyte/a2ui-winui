using System;

namespace A2UI.WinUI.Telemetry;

/// <summary>
/// Optional host diagnostics, not part of the v0.8 wire protocol. Calls come from the
/// hot paths so a downstream telemetry adapter can emit per-event records
/// without scraping flat log lines. Default implementation is a no-op so the
/// renderer ships gateway-less without an extra dependency.
/// </summary>
public interface IA2UITelemetry
{
    /// <summary>An A2UI JSONL push was applied. <paramref name="kind"/> is the envelope discriminator (e.g. "surfaceUpdate", "beginRendering").</summary>
    /// <param name="surfaceId">Reserved. Always empty because wire identifiers can contain private data.</param>
    /// <param name="kind">Fixed operation name, never a custom wire identifier.</param>
    /// <param name="messageCount">Number of entries applied.</param>
    void Push(string surfaceId, string kind, int messageCount);

    /// <summary>A user-originated action was raised on a surface. Does not carry the action context (which can include PII).</summary>
    void Action(string surfaceId, string actionName, string? sourceComponentId);

    /// <summary>A componentName fell through to <c>UnknownRenderer</c> (catalog drift signal).</summary>
    void UnknownComponent(string surfaceId, string componentName, string componentId);

    /// <summary>Media URL blocked by the resolver allowlist or scheme/size policy. <paramref name="reason"/> is one of "scheme", "host", "size", "decode".</summary>
    void MediaBlocked(string surfaceId, string url, string reason);

    /// <summary>
    /// A queued update was dropped: the dispatcher rejected the work item, or the
    /// router was disposed before the queued update ran. Counter only; never
    /// carries wire data. Hosts can use it to surface degraded state without
    /// scraping flat log lines.
    /// </summary>
    void DispatchDropped();
}

/// <summary>No-op default. Renderer code calls into this safely when no adapter is wired.</summary>
public sealed class NullA2UITelemetry : IA2UITelemetry
{
    public static readonly NullA2UITelemetry Instance = new();
    private NullA2UITelemetry() { }
    public void Push(string surfaceId, string kind, int messageCount) { }
    public void Action(string surfaceId, string actionName, string? sourceComponentId) { }
    public void UnknownComponent(string surfaceId, string componentName, string componentId) { }
    public void MediaBlocked(string surfaceId, string url, string reason) { }
    public void DispatchDropped() { }
}
