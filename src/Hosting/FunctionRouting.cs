// Example: new VersionOneHost { AgentRouting = AgentRoutingMode.ExplicitOnly }.
namespace A2UI.WinUI.Hosting;

/// <summary>Renderer-initiated calls only. No routing mode authorizes disclosure.</summary>
public enum AgentRoutingMode
{
    /// <summary>Allow unknown or schema-only calls in a resolved catalog on a connected host.</summary>
    ProtocolFallback,
    /// <summary>Require an explicit route or a per-catalog grant.</summary>
    ExplicitOnly
}

internal enum FunctionRoute { Unavailable, Local, ExplicitAgent, ProtocolAgent }
