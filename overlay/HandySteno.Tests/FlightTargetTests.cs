using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class FlightTargetTests
{
    private static readonly FlightBox Tray = new(900, 1000, 20, 20);

    [Fact]
    public void UsesTheButtonWhenItIsOnScreen()
    {
        FlightBox? button = new FlightBox(10, 10, 30, 30);
        Assert.Equal(button, FlightTarget.Choose(button, Tray));
    }

    [Fact]
    public void FallsBackToTheTrayWhenTheButtonIsGoneOrEmpty()
    {
        Assert.Equal(Tray, FlightTarget.Choose(null, Tray));
        Assert.Equal(Tray, FlightTarget.Choose(new FlightBox(0, 0, 0, 0), Tray));
        Assert.Null(FlightTarget.Choose(null, null));
    }
}
