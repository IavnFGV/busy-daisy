using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public class HeaderBloomTests
{
    [Fact]
    public void RestMatchesRing()
    {
        foreach (var kind in Enum.GetValues<HeaderBloomKind>())
        {
            Assert.Equal(RaySignShape.Ring(RaySignShape.LogoBars), HeaderBloom.Frame(kind, 0, 0, 0));
            Assert.Equal(RaySignShape.Ring(RaySignShape.LogoBars), HeaderBloom.Frame(kind, 0, 3, 1));
        }
    }
    [Fact]
    public void VariantsChangeTheRingAndCycle()
    {
        var rest = RaySignShape.Ring(RaySignShape.LogoBars);
        var variant = HeaderBloomKind.Flower;
        foreach (var expected in Enum.GetValues<HeaderBloomKind>())
        {
            Assert.Equal(expected, variant);
            Assert.False(rest.SequenceEqual(HeaderBloom.Frame(variant, 1, .9, 1)));
            variant = HeaderBloom.Next(variant);
        }
        Assert.Equal(HeaderBloomKind.Flower, variant);
    }

    [Fact]
    public void DetachedPetalFallsAndRegrowsFromCenter()
    {
        var flower = HeaderBloom.Frame(HeaderBloomKind.Flower, 1, 0, 1);
        var early = HeaderBloom.Frame(HeaderBloomKind.Flower, 1, .48, 1);
        var falling = HeaderBloom.Frame(HeaderBloomKind.Flower, 1, 1.2, 1);
        var count = RaySignShape.LogoBars + 1;
        Assert.True(falling.Skip(count).Take(4).Average(r => r.Y) >
            early.Skip(count).Take(4).Average(r => r.Y));
        Assert.True(early.Skip(4).Take(4).Average(r => Math.Sqrt(r.X * r.X + r.Y * r.Y)) <
            flower.Skip(4).Take(4).Average(r => Math.Sqrt(r.X * r.X + r.Y * r.Y)));
        Assert.True(falling[count].Opacity < early[count].Opacity);
    }

    [Fact]
    public void MotionCyclesOnEachEntryAndSettles()
    {
        var motion = new HeaderBloomMotion();
        foreach (var kind in Enum.GetValues<HeaderBloomKind>().Append(HeaderBloomKind.Flower))
        {
            motion.Enter();
            motion.Advance(.6);
            Assert.Equal(HeaderBloom.Frame(kind, 1, .6, 1, Math.Tau * .6 / 2.4), motion.Frame());
            motion.Leave();
            motion.Advance(.6);
            Assert.False(motion.Moving);
            Assert.Equal(RaySignShape.Ring(RaySignShape.LogoBars), motion.Frame());
        }
    }

    [Fact]
    public void HeldHoverChangesAfterTwoPetalsAndThenTwoLaps()
    {
        var motion = new HeaderBloomMotion();
        motion.Enter();
        motion.Advance(1.9);
        Assert.Equal(HeaderBloomKind.Flower, motion.Kind);
        motion.Advance(.7);
        Assert.Equal(HeaderBloomKind.Bud, motion.Kind);
        motion.Advance(4.2);
        Assert.Equal(HeaderBloomKind.Wave, motion.Kind);
        motion.Advance(.6);
        Assert.Equal(HeaderBloom.Frame(HeaderBloomKind.Wave, 1, .6, 1), motion.Frame());
        motion.Advance(4.8);
        Assert.Equal(HeaderBloomKind.Wind, motion.Kind);
        motion.Leave();
        motion.Advance(.6);
        Assert.False(motion.Moving);
        motion.Enter();
        Assert.Equal(HeaderBloomKind.Flower, motion.Kind);
    }

    [Fact]
    public void InterruptedTransitionReturnsToRingAndDisabledMotionStaysThere()
    {
        var motion = new HeaderBloomMotion();
        motion.Enter(false);
        motion.Advance(10, false);
        Assert.False(motion.Moving);
        motion.Enter();
        motion.Advance(2.3);
        var frame = motion.Frame();
        motion.Leave();
        Assert.Equal(frame, motion.Frame());
        motion.Advance(.6);
        Assert.Equal(RaySignShape.Ring(RaySignShape.LogoBars), motion.Frame());
        motion.Enter();
        motion.Advance(.2);
        motion.Advance(0, false);
        Assert.False(motion.Moving);
        Assert.Equal(RaySignShape.Ring(RaySignShape.LogoBars), motion.Frame());
    }
}
