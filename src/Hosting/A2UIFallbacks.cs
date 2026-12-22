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
public sealed record PendingInfo(string SurfaceId, string ComponentId, string? ParentType);

/// <summary>Stable presentation reasons. These never describe rejected messages.</summary>
public enum FallbackReason { UnknownType, MissingImplementation, Cyclic }

/// <summary>Structural identity only. No model, arguments or execution authority.</summary>
public sealed record ErrorInfo(string SurfaceId, string ComponentId, string? ParentType,
    FallbackReason Reason, string ComponentType, string? CatalogId);
