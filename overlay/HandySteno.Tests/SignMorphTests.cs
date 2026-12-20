using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public class SignMorphTests
{
    [Fact]
    public void HoverReturnsToTheIconAfterOneLapAndRepeats()
    {
        SignHoverFrame At(double t) => SignHoverFrame.Cycle(t, false, true);
        Assert.Equal(1, At(.6).Morph);
        Assert.Equal(.5, At(1.8).Life.Phase, 8);
        Assert.Equal(1, At(1.8).Life.Strength);
        Assert.Equal(1, At(3).Morph);
        Assert.Equal(0, At(3.6).Morph);
        Assert.Equal(0, At(4.2).Shake);
        Assert.Equal(.5, At(4.9).Morph, 8);
    }

    [Fact]
    public void ShakeHasDampedOscillationsAndStops()
    {
        double Shake(double t) => SignHoverFrame.Cycle(3.6 + t, false, true).Shake;
        Assert.True(Shake(.04) > 0);
        Assert.True(Shake(.12) < 0);
        Assert.True(Shake(.20) > 0);
        Assert.True(Math.Abs(Shake(.04)) > Math.Abs(Shake(.12)));
        Assert.True(Math.Abs(Shake(.12)) > Math.Abs(Shake(.20)));
        for (var i = 0; i <= 40; i++) Assert.InRange(Shake(i / 100.0), -6, 6);
        Assert.Equal(0, Shake(.4), 8);
    }

    [Theory]
    [InlineData(false, 1.8)]
    [InlineData(false, 3.7)]
    [InlineData(true, .8)]
    [InlineData(true, 3.4)]
    public void LeaveFromAnyPhaseReturnsToRest(bool header, double time)
    {
        var current = SignHoverFrame.Cycle(time, header, true);
        Assert.Equal(current, current.Return(0, header, true));
        var middle = current.Return(.3, header, true);
        Assert.Equal((current.Morph + (header ? 1 : 0)) / 2, middle.Morph, 8);
        Assert.Equal(SignHoverFrame.Rest(header), current.Return(.6, header, true));
        Assert.Equal(SignHoverFrame.Rest(header), current.Return(0, header, false));
        Assert.Equal(SignHoverFrame.Rest(header), SignHoverFrame.Cycle(time, header, false));
    }

    [Fact]
    public void HeaderShowsGearFirstThenDaisyWithOneLap()
    {
        SignHoverFrame At(double t) => SignHoverFrame.Cycle(t, true, true);
        Assert.Equal(0, At(.6).Morph);
        Assert.NotEqual(0, At(.7).Shake);
        Assert.Equal(0, At(1.3).Shake);
        Assert.Equal(1, At(2.2).Morph);
        Assert.Equal(.5, At(3.4).Life.Phase, 8);
        Assert.Equal(0, At(5.2).Morph, 8);
    }

    [Fact]
    public void ButtonHoverEntersLeavesAndReverses()
    {
        var hovering = SignMorph.Icon.Hover(true, true);
        Assert.Equal(SignMorph.Daisy, hovering.Advance(.6));
        var halfway = hovering.Advance(.3);
        var leaving = halfway.Hover(false, true);
        Assert.Equal(halfway.Value, leaving.Value);
        Assert.Equal(SignMorph.Icon, leaving.Advance(.3));
        Assert.Equal(SignMorph.Icon, SignMorph.Daisy.Hover(false, true).Advance(.6));
    }

    [Fact]
    public void ButtonHoverWithAnimationDisabledKeepsIcon()
    {
        Assert.Equal(SignMorph.Icon, SignMorph.Icon.Hover(true, false));
        Assert.Equal(SignMorph.Icon, SignMorph.Daisy.Hover(true, false));
        Assert.Equal(SignMorph.Icon, SignMorph.Icon.Hover(true, true).Advance(.3).Hover(false, false));
    }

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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LifeStartsAtTheTargetAndFadesOnLeave(bool daisy)
    {
        var rest = daisy ? SignMorph.Icon : SignMorph.Daisy;
        var morph = rest.Toggle(true);
        var life = new SignLife();
        Assert.Equal(default, life.Advance(.3, morph, true, true));
        morph = morph.Advance(.6);
        life = life.Advance(.2, morph, true, true);
        life = life.Advance(.6, morph, true, true);
        Assert.Equal(.25, life.Phase, 8);
        Assert.Equal(1, life.Strength);
        Assert.Equal(life.Phase, life.Advance(SignLife.Lap, morph, true, true).Phase, 8);
        var fading = life.Advance(.1, morph.Toggle(true), false, true);
        Assert.Equal(.5, fading.Strength, 8);
        Assert.Equal(life.Phase, fading.Phase);
        Assert.Equal(default, fading.Advance(.1, morph, false, true));
        Assert.Equal(default, life.Advance(0, morph, true, false));
    }
}
