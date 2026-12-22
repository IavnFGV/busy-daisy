using Xunit;
using HandySteno.Overlay;

public class ScaleZoomTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(95)]
    [InlineData(500)]
    [InlineData(999)]
    [InlineData(1000)]
    public void WarpIsStrictlyIncreasingAndInvertible(double center)
    {
        var zoom = new ScaleZoom(1000, center, 10);
        Assert.Equal(0, zoom.Warp(0));
        Assert.Equal(1, zoom.Warp(1000));
        for (int i = 1; i <= 1000; i++)
        {
            Assert.True(zoom.Warp(i) > zoom.Warp(i - 1));
            Assert.Equal(i, zoom.Unwarp(zoom.Warp(i)), 8);
        }
    }

    [Fact]
    public void WindowAndSizesAreBounded()
    {
        Assert.Equal(10, ScaleZoom.Wheel(10, 120));
        Assert.Equal(600, ScaleZoom.Wheel(600, -120));
        Assert.Equal(48, ScaleZoom.Wheel(60, 120));
        var zoom = new ScaleZoom(3600, 95, 60);
        Assert.Equal(65, zoom.Start);
        Assert.Equal(125, zoom.End);
        Assert.Equal(95, zoom.LoupeTime(.5));
        Assert.Equal(zoom.Start, zoom.LoupeTime(-1));
        Assert.Equal(zoom.End, zoom.LoupeTime(2));
        Assert.Equal(13, zoom.Stretch(95));
        Assert.Equal(2.6, zoom.SignSize(95));
        Assert.InRange(zoom.SignSize(95), 1, 2.6);
        Assert.InRange(zoom.LoupeSize, 1.6, 2.2);
    }
}
