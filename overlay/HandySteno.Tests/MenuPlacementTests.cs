using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public class MenuPlacementTests
{
    [Theory]
    [InlineData(100, 100, 200, 0, 800, 100)]
    [InlineData(750, 750, 200, 0, 800, 550)]
    [InlineData(580, 580, 120, 0, 600, 460)]
    [InlineData(580, 540, 120, 0, 600, 420)]
    [InlineData(-300, -300, 200, -800, 0, -300)]
    [InlineData(40, 40, 900, 0, 800, 0)]
    public void PlacesWithinScreenWithoutSystemAlignment(double anchor, double opposite, double size,
        double start, double end, double expected)
    {
        Assert.Equal(expected, MenuPlacement.Axis(anchor, opposite, size, start, end));
    }
}
