using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class MenuIconMorphTests
{
    private static readonly RayStroke[] Sign = RaySignShape.Ring(RaySignShape.LogoBars);

    [Theory]
    [InlineData(MenuIcon.Settings)]
    [InlineData(MenuIcon.Record)]
    public void StartsAsTheIconAndEndsAsTheSign(MenuIcon icon)
    {
        var shape = MenuIconShape.Strokes(icon);
        var start = MenuIconMorph.Frame(shape, Sign, 0);
        var end = MenuIconMorph.Frame(shape, Sign, 1);
        Assert.Equal(shape[^1], start[^1]);
        Assert.Equal(Sign[^1].X, end[^1].X, 9);
        Assert.Equal(Sign[^1].Y, end[^1].Y, 9);
        Assert.Equal(shape[0], start[0]);
    }

    [Fact]
    public void TheTailNeverFadesAndHopsMidway()
    {
        var shape = MenuIconShape.Strokes(MenuIcon.Settings);
        for (var t = 0.0; t <= 1; t += .1)
        {
            var frame = MenuIconMorph.Frame(shape, Sign, t);
            Assert.Equal(1, frame[^1].Opacity);
            Assert.True(frame[^1].Half > 0);
            Assert.All(frame, s => Assert.True(double.IsFinite(s.X) && double.IsFinite(s.Y) && double.IsFinite(s.Angle)));
        }
        var middle = MenuIconMorph.Frame(shape, Sign, .5)[^1];
        var straight = RaySignShape.Blend(shape[^1], Sign[^1], .5);
        Assert.NotEqual(straight.X, middle.X);
    }

    [Fact]
    public void KeepsTheLargerNumberOfRays()
    {
        Assert.Equal(49, MenuIconMorph.Frame(MenuIconShape.Strokes(MenuIcon.Update), Sign, .4).Length);
        Assert.Equal(25, MenuIconMorph.Frame(MenuIconShape.Strokes(MenuIcon.Record), Sign, .4).Length);
    }
}
