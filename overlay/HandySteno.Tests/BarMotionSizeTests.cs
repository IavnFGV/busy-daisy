using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class BarMotionSizeTests
{
    [Fact]
    public void InterruptedExpansionRestoresFullPanelSize()
    {
        var size = BarMotionSize.Choose((452, 632), (610, 200));

        Assert.Equal((452d, 632d), size);
    }

    [Fact]
    public void InterruptedCollapseRestoresStripSize()
    {
        Assert.Equal((652d, 86d), BarMotionSize.Choose((652, 86), (500, 400)));
    }

    [Fact]
    public void WithoutMotionKeepsCurrentSize()
    {
        Assert.Equal((500d, 700d), BarMotionSize.Choose(null, (500, 700)));
    }
}
