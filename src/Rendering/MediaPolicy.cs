using System;
using System.Collections.Generic;

namespace A2UI.WinUI.Rendering;

/// <summary>Application policy for remote media. The default allows no remote hosts.</summary>
public readonly struct MediaPolicy
{
    private readonly IReadOnlyCollection<string>? _hosts;

    /// <summary>Exact host names, without schemes, ports, paths or wildcards.
    /// The resolver copies these names at construction. Never use agent input here.</summary>
    public IReadOnlyCollection<string> AllowedHosts
    {
        get => _hosts ?? Array.Empty<string>();
        init => _hosts = value ?? throw new ArgumentNullException(nameof(AllowedHosts));
    }

    /// <summary>Allow arbitrary HTTPS hosts. Images still require public addresses.
    /// Windows resolves audio and video hosts independently and can reach private networks.
    /// Use only when the application accepts these risks.</summary>
    public static MediaPolicy AnyPublicHttps { get; } = new() { AllowAnyHost = true };

    internal bool AllowAnyHost { get; private init; }
}
