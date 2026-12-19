using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class SilenceDotsTests
{
    [Fact]
    public void ProgressRunsToTheEndAndBack()
    {
        Assert.Equal(0, SilenceDots.Progress(0, true, 0));
        Assert.Equal(1, SilenceDots.Progress(0, true, SilenceDots.Seconds));
        Assert.Equal(0, SilenceDots.Progress(1, false, SilenceDots.Seconds));
        Assert.Equal(0.5, SilenceDots.Progress(0, true, SilenceDots.Seconds / 2), 6);
    }

    [Fact]
    public void ReversalStartsFromWhereItWas()
    {
        Assert.Equal(0.4, SilenceDots.Progress(0.4, false, 0), 6);
        Assert.Equal(0, SilenceDots.Progress(0.4, false, 10));
    }

    [Fact]
    public void RayShrinksToADotAndDims()
    {
        Assert.Equal(0.2, SilenceDots.Half(0.2, 0.03, 0), 6);
        Assert.Equal(0.03, SilenceDots.Half(0.2, 0.03, 1), 6);
        Assert.Equal(1, SilenceDots.Opacity(0));
        Assert.Equal(SilenceDots.DotOpacity, SilenceDots.Opacity(1), 6);
        Assert.True(SilenceDots.Half(0.2, 0.03, 0.5) < 0.2);
    }
}
