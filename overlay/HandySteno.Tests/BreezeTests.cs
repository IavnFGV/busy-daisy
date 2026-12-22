using HandySteno.Motion;
using Xunit;

namespace HandySteno.Tests;

public class BreezeTests
{
    private const double Frame = 1 / 60.0;

    // The largest bend at a distance while the hand moves for half a second, and the time of its last move.
    private static (Breeze Wind, double Largest, double Now) Wave(double speed, double distance = 0, double reach = 1)
    {
        var wind = new Breeze();
        double now = 5, largest = 0;
        for (int i = 0; i < 30; i++)
        {
            now += Frame;
            wind.Move(100 + i * speed * Frame, 90, reach, now);
            wind.Advance(now);
            largest = Math.Max(largest, Math.Abs(wind.At(distance, distance, 80)));
        }
        return (wind, largest, now);
    }

    [Fact]
    public void FasterAndCloserIsStronger()
    {
        double quick = Wave(900).Largest;
        Assert.InRange(quick, .5, 1);
        Assert.True(quick > Wave(150).Largest * 1.5);
        Assert.True(Wave(150).Largest > .1, "A slow hand is still seen");
        Assert.True(quick > Wave(900, distance: 80).Largest * 1.5);
        Assert.True(Wave(900, distance: 300).Largest < .001);
        Assert.True(quick > Wave(900, reach: .3).Largest * 1.5);
        Assert.Equal(0, Wave(900, reach: 0).Largest);
    }

    [Fact]
    public void SettlesInASecondWithoutAJump()
    {
        var (wind, _, now) = Wave(900);
        double stop = now + 1, before = wind.At(0, 0, 80);
        while (now < stop - Frame)
        {
            now += Frame;
            wind.Advance(now);
            double bend = wind.At(0, 0, 80);
            Assert.InRange(Math.Abs(bend - before), 0, .2);
            before = bend;
        }
        Assert.InRange(Math.Abs(before), 0, .02);
        wind.Advance(stop + Frame);
        Assert.False(wind.Blowing(stop + Frame));
        Assert.Equal(0, wind.At(0, 0, 80));
    }

    [Fact]
    public void RepeatedPositionDoesNotKeepItBlowing()
    {
        var (wind, _, now) = Wave(900);
        for (int i = 0; i < 80; i++)
        {
            now += Frame;
            wind.Move(100 + 29 * 900 * Frame, 90, 1, now);
            wind.Advance(now);
        }
        Assert.False(wind.Blowing(now));
    }

    [Fact]
    public void CalmStopsAtOnce()
    {
        var (wind, _, now) = Wave(900);
        wind.Calm();
        Assert.False(wind.Blowing(now));
        Assert.Equal(0, wind.At(0, 0, 80));
    }

    [Fact]
    public void WhereTheWindIsCutOffNothingWasSeen()
    {
        var (wind, _, _) = Wave(900);
        double edge = 80 * Breeze.Edge;
        Assert.Equal(0, wind.At(edge, edge, 80));
        Assert.Equal(0, wind.At(-edge, edge, 80));
        // The tallest blade is 20 px and bends by 0.8 of its height in full wind.
        Assert.InRange(Math.Exp(-Breeze.Edge * Breeze.Edge) * 20 * .8, 0, .03);
    }

    [Fact]
    public void PlayedPlaceSwaysLightlyAllTheTimeAndThenSettles()
    {
        var wind = new Breeze();
        double now = 5, late = 0;
        for (int i = 0; i < 600; i++)
        {
            now += Frame;
            wind.Hold(.35, now);
            wind.Advance(now);
            if (i > 540) late = Math.Max(late, Math.Abs(wind.At(0, 0, 80)));
        }
        Assert.InRange(late, .1, .35);
        now += 1.1;
        wind.Advance(now);
        Assert.False(wind.Blowing(now));
        Assert.Equal(0, wind.At(0, 0, 80));
    }
}
