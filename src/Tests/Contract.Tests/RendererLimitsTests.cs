using A2UI.WinUI.Hosting;
using Xunit;

public sealed class RendererLimitsTests
{
    [Fact]
    public void DefaultsMatchUpstreamContracts()
    {
        var limits = new RendererLimits();
        Assert.Equal(10_000, limits.MaxExpandedNodes);
        Assert.Equal(50, limits.MaxDepth);
        Assert.Equal(10_000, limits.MaxNodes);
        Assert.Equal(10_000, limits.MaxArrayIndex);
        Assert.Equal(1_000, limits.MaxDynamicValueDepth);
        Assert.Equal(10_000, limits.MaxDynamicChildListSize);
        Assert.Equal(256, limits.MaxAgentCallCacheEntries);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void NonPositiveValuesFailAtConfigurationTime(int value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RendererLimits { MaxExpandedNodes = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => new RendererLimits { MaxDepth = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => new RendererLimits { MaxNodes = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => new RendererLimits { MaxArrayIndex = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => new RendererLimits { MaxDynamicValueDepth = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => new RendererLimits { MaxDynamicChildListSize = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => new RendererLimits { MaxAgentCallCacheEntries = value });
    }

    [Fact]
    public void CustomPositiveValuesAreRetained()
    {
        var limits = new RendererLimits
        {
            MaxExpandedNodes = 17,
            MaxDepth = 4,
            MaxNodes = 9,
            MaxArrayIndex = 12,
            MaxDynamicValueDepth = 20,
            MaxDynamicChildListSize = 21,
            MaxAgentCallCacheEntries = 22,
        };
        Assert.Equal(17, limits.MaxExpandedNodes);
        Assert.Equal(4, limits.MaxDepth);
        Assert.Equal(9, limits.MaxNodes);
        Assert.Equal(12, limits.MaxArrayIndex);
        Assert.Equal(20, limits.MaxDynamicValueDepth);
        Assert.Equal(21, limits.MaxDynamicChildListSize);
        Assert.Equal(22, limits.MaxAgentCallCacheEntries);
        Assert.Equal(10_000, new RendererLimits { MaxExpandedNodes = 17 }.MaxNodes);
    }
}
