// Example: host.Fallbacks = new() { Error = info => MakeUnavailableView(info.Reason) };
using Microsoft.UI.Xaml;

namespace A2UI.WinUI.Hosting;

/// <summary>Optional native presentations. Return a fresh element or null to omit the occurrence.</summary>
public sealed class A2UIFallbacks
{
    public Func<PendingInfo, FrameworkElement?>? Pending { get; init; }
    public Func<ErrorInfo, FrameworkElement?>? Error { get; init; }
}

/// <summary>A referenced component has not arrived yet.</summary>
public sealed record PendingInfo(string SurfaceId, string ComponentId, string? ParentType)
{
    /// <summary>Upstream-shaped name for the immediate rendering parent.</summary>
    public string? ParentComponentType => ParentType;
}

/// <summary>Stable presentation reasons. These never describe rejected messages.</summary>
public enum FallbackReason { UnknownType, MissingImplementation, Cyclic }

/// <summary>Upstream-shaped error identity supplied to an error fallback builder.</summary>
public sealed record FallbackError(string Type, string? ComponentType = null);

/// <summary>Structural identity only. No model, arguments or execution authority.</summary>
public sealed record ErrorInfo(string SurfaceId, string ComponentId, string? ParentType,
    FallbackReason Reason, string ComponentType, string? CatalogId)
{
    /// <summary>Upstream-shaped name for the immediate rendering parent.</summary>
    public string? ParentComponentType => ParentType;

    /// <summary>
    /// Upstream-shaped error payload. WinUI's partial-catalog missing-implementation kind
    /// uses the additional <c>missing-implementation</c> type; cyclic errors have no declared type.
    /// </summary>
    public FallbackError Error => new(Reason switch
    {
        FallbackReason.UnknownType => "unknown-type",
        FallbackReason.MissingImplementation => "missing-implementation",
        FallbackReason.Cyclic => "cyclic",
        _ => throw new InvalidOperationException(),
    }, Reason is FallbackReason.UnknownType or FallbackReason.MissingImplementation ? ComponentType : null);
}
