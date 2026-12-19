using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class CallFinaleMotionTests
{
    [Fact]
    public void BothRingsGatherAtTheSavingRing()
    {
        var left = new FlightBox(0, 0, 80, 80);
        var right = new FlightBox(400, 0, 80, 80);
        var saving = new FlightBox(130, 120, 220, 220);
        Assert.Equal(left, CallFinaleMotion.Gather(left, saving, 0));
        Assert.Equal(right, CallFinaleMotion.Gather(right, saving, 0));
        Assert.Equal(saving, CallFinaleMotion.Gather(left, saving, 1));
        Assert.Equal(saving, CallFinaleMotion.Gather(right, saving, 1));
        Assert.Equal(150, CallFinaleMotion.Gather(left, saving, .5).Width);
    }

    [Fact]
    public void TailLeadsTheOtherRaysAndAllLandTogether()
    {
        const int count = 24;
        var row = new FlightBox(0, 0, 60, 60);
        var window = new FlightBox(500, 300, 400, 400);
        var ring = new FlightBox(590, 390, 220, 220);
        var tail = CallFinaleMotion.RayBox(row, window, ring, .5, count, count);
        var body = CallFinaleMotion.RayBox(row, window, ring, .5, 0, count);
        Assert.True(tail.X < body.X);
        Assert.Equal(ring, CallFinaleMotion.RayBox(row, window, ring, 0, count, count));
        Assert.Equal(row, CallFinaleMotion.RayBox(row, window, ring, 1, 0, count));
        Assert.Equal(.5, CallFinaleMotion.RayProgress(.5, count, count));
        Assert.True(CallFinaleMotion.RayProgress(.5, 0, count) < .5);
        Assert.True(CallFinaleMotion.RayProgress(.5, 23, count) < CallFinaleMotion.RayProgress(.5, 0, count));
        for (var i = 0; i <= count; i++)
        {
            Assert.Equal(0, CallFinaleMotion.RayProgress(0, i, count));
            Assert.Equal(1, CallFinaleMotion.RayProgress(1, i, count));
        }
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(.5, .5)]
    [InlineData(2, 0)]
    public void FadeIsClamped(double progress, double opacity) => Assert.Equal(opacity, CallFinaleMotion.Fade(progress));
}
