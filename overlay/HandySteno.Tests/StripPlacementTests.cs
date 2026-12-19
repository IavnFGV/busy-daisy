using System.Drawing;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public class StripPlacementTests
{
    [Theory]
    [InlineData(1920, 40, 2560, 144, 2711)]
    [InlineData(-1920, -100, 1920, 96, -1286)]
    [InlineData(0, 0, 600, 192, 0)]
    public void StripUsesTheCallMonitorsWorkAreaAndDpi(int left, int top, int width, uint dpi, int expectedX)
    {
        var work = new Rectangle(left, top, width, 1080);
        Assert.Equal(new Point(expectedX, top), StripPlacement.AtTop(work, 652, dpi));
    }
}
