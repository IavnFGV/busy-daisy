using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public class SignMorphTests
{
    [Fact]
    public void EachHoverTogglesTheTarget()
    {
        var gear = SignMorph.Daisy.Toggle(true).Advance(SignMorph.Duration);
        Assert.Equal(0, gear.Value);
        Assert.False(gear.Moving);
        var daisy = gear.Toggle(true).Advance(SignMorph.Duration);
        Assert.Equal(SignMorph.Daisy, daisy);
    }

    [Fact]
    public void ReverseContinuesFromTheCurrentFrame()
    {
        var halfway = SignMorph.Daisy.Toggle(true).Advance(SignMorph.Duration / 2);
        Assert.Equal(.5, halfway.Value);
        var reverse = halfway.Toggle(true);
        Assert.Equal(halfway.Value, reverse.Value);
        Assert.True(reverse.Moving);
        Assert.Equal(.75, reverse.Advance(SignMorph.Duration / 4).Value);
        Assert.Equal(SignMorph.Daisy, reverse.Advance(SignMorph.Duration / 2));
    }

    [Fact]
    public void DisabledAnimationKeepsTheDaisy()
    {
        Assert.Equal(SignMorph.Daisy, SignMorph.Daisy.Toggle(false));
        var moving = SignMorph.Daisy.Toggle(true).Advance(.1);
        Assert.Equal(SignMorph.Daisy, moving.Toggle(false));
    }

    [Fact]
    public void LateFrameStopsAtTheTarget()
    {
        var gear = SignMorph.Daisy.Toggle(true).Advance(2);
        Assert.Equal(0, gear.Value);
        Assert.False(gear.Moving);
        Assert.Equal(SignMorph.Daisy, gear.Toggle(true).Advance(2));
    }
}
