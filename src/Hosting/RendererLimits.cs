namespace A2UI.WinUI.Hosting;

/// <summary>
/// Router-owned A2UI validation and resolution limits. Defaults match the
/// upstream SDK contracts. Every supplied value must be a positive integer.
/// </summary>
public sealed class RendererLimits
{
    private int _maxExpandedNodes = 10_000;
    private int _maxDepth = 50;
    private int _maxNodes = 10_000;
    private int _maxArrayIndex = 10_000;
    private int _maxDynamicValueDepth = 1_000;
    private int _maxDynamicChildListSize = 10_000;
    private int _maxAgentCallCacheEntries = 256;

    /// <summary>Maximum expanded occurrences in closed topology validation.</summary>
    public int MaxExpandedNodes
    {
        get => _maxExpandedNodes;
        init => _maxExpandedNodes = Positive(value, nameof(MaxExpandedNodes));
    }

    /// <summary>Maximum graph depth in validation and native mounting.</summary>
    public int MaxDepth
    {
        get => _maxDepth;
        init => _maxDepth = Positive(value, nameof(MaxDepth));
    }

    /// <summary>Maximum live resolver occurrences, including placeholders.</summary>
    public int MaxNodes
    {
        get => _maxNodes;
        init => _maxNodes = Positive(value, nameof(MaxNodes));
    }

    /// <summary>Maximum array index used for pointer-driven model growth.</summary>
    public int MaxArrayIndex
    {
        get => _maxArrayIndex;
        init => _maxArrayIndex = Positive(value, nameof(MaxArrayIndex));
    }

    /// <summary>Maximum dynamic-value traversal depth.</summary>
    public int MaxDynamicValueDepth
    {
        get => _maxDynamicValueDepth;
        init => _maxDynamicValueDepth = Positive(value, nameof(MaxDynamicValueDepth));
    }

    /// <summary>Maximum rows expanded by one dynamic child-list template.</summary>
    public int MaxDynamicChildListSize
    {
        get => _maxDynamicChildListSize;
        init => _maxDynamicChildListSize = Positive(value, nameof(MaxDynamicChildListSize));
    }

    /// <summary>Maximum completed entries in the reactive agent-call cache.</summary>
    public int MaxAgentCallCacheEntries
    {
        get => _maxAgentCallCacheEntries;
        init => _maxAgentCallCacheEntries = Positive(value, nameof(MaxAgentCallCacheEntries));
    }

    internal int EffectiveMaxNodes => MaxNodes;

    private static int Positive(int value, string name) => value > 0
        ? value
        : throw new ArgumentOutOfRangeException(name, value, "Renderer limits must be positive integers.");
}
