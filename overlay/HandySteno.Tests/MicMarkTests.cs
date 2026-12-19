using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class MicMarkTests
{
    [Theory]
    [InlineData(48, .052)]
    [InlineData(24, .085)]
    public void TheFirstMotionKeepsItsStrokesAndStartsWithOnlyTheSlashRed(int count, double width)
    {
        var crossed = MicMarkShape.Noticed(count, 0, MicMarkVariant.Falling);
        Assert.Equal(count, crossed.Length);
        Assert.Equal(count / 4, crossed.Count(ray => ray.Ink.Cut == 1));
        Assert.All(crossed.Where(ray => ray.Ink.Cut == 1), ray =>
        {
            Assert.Equal(ray.X, ray.Y);
            Assert.Equal(1.32 * width, ray.Width);
        });
        Assert.Equal<MicMarkRay>(crossed, MicMarkShape.Noticed(count, 0, MicMarkVariant.Split));
        Assert.NotEqual<MicMarkRay>(MicMarkShape.Noticed(count, .4, MicMarkVariant.Falling),
            MicMarkShape.Noticed(count, .4, MicMarkVariant.Split));

        var end = MicMarkShape.Noticed(count, MicMarkShape.Notice, MicMarkVariant.Falling);
        Assert.Equal<MicMarkRay>(end, MicMarkShape.Noticed(count, MicMarkShape.Notice, MicMarkVariant.Split));
        Assert.All(end, ray =>
        {
            Assert.Equal(0, ray.Ink.Cut);
            Assert.Equal(width, ray.Width);
            Assert.True(ray.Half > .076);
        });
        Assert.Equal<MicMarkRay>(MicMarkShape.Ring(count), MicMarkShape.Settled(count, MicMarkShape.Settle, end));
    }

    [Theory]
    [InlineData(48)]
    [InlineData(24)]
    public void InterruptionsStartAtTheSampledFrame(int count)
    {
        var motion = new MicMarkMotion(() => MicMarkVariant.Split);
        motion.Set(new(MicMarkKind.Noticed), 0);
        Change(new(MicMarkKind.Synced), .36);
        Change(new(MicMarkKind.Check), .52);
        Change(new(MicMarkKind.Check, Pressed: true), .63);
        Change(new(MicMarkKind.Check, Pressed: true, Reading: true), .89);
        Change(new(MicMarkKind.Check, 1), 1.07);
        Change(new(MicMarkKind.Success), 1.22);
        Change(new(MicMarkKind.Unknown), 1.56);
        Change(new(MicMarkKind.Noticed), 1.7);

        void Change(MicMarkState state, double now)
        {
            var before = motion.Frame(count, now);
            Assert.True(motion.Set(state, now));
            Assert.Equal<MicMarkRay>(before, motion.Frame(count, now));
            var next = motion.Frame(count, now + .00001);
            for (var i = 0; i < count; i++)
            {
                Assert.InRange(Math.Abs(next[i].X - before[i].X), 0, .001);
                Assert.InRange(Math.Abs(next[i].Y - before[i].Y), 0, .001);
                Assert.InRange(Math.Abs(Math.Sin(next[i].Angle - before[i].Angle)), 0, .001);
            }
        }
    }

    [Theory]
    [InlineData(48)]
    [InlineData(24)]
    public void TheWaveFillsOneQuarterAndOutcomesHaveTheirOwnFinalFrames(int count)
    {
        var quiet = MicMarkShape.Checking(count, 1, 0, 0);
        var wave = MicMarkShape.Checking(count, 1, 0, .3);
        var filled = MicMarkShape.Checking(count, 1, 1, MicMarkShape.Wave);
        Assert.Contains(wave, ray => ray.Half > .119);
        Assert.Equal(count, filled.Length);
        for (var i = 0; i < count; i++)
        {
            var lit = i < count / 2;
            Assert.Equal(lit ? 1 : .46, filled[i].Opacity);
            Assert.Equal(lit ? .119 : .055, filled[i].Half, 9);
            if (i < count / 4 || i >= count / 2) Assert.Equal(quiet[i], filled[i]);
        }
        Assert.True(Math.Abs(filled[0].Angle + Math.PI / 2) > 0);

        var success = MicMarkShape.Result(count, MicMarkShape.Finish, false, filled);
        Assert.Equal(count, success.Length);
        Assert.All(success, ray =>
        {
            Assert.Equal(default, ray.Ink);
            Assert.Equal(1, ray.Opacity);
        });
        Assert.Equal(.78, success.Max(ray => ray.Y), 9);

        var failed = MicMarkShape.Result(count, MicMarkShape.Finish, true, filled);
        Assert.Equal(count, failed.Length);
        Assert.All(failed, ray => Assert.Equal((.055, .39, new MicMarkInk(Muted: 1)), (ray.Half, ray.Opacity, ray.Ink)));
        var unknown = MicMarkShape.Unknown(count);
        Assert.Equal(count, unknown.Length);
        Assert.Equal(count / 2, unknown.Count(ray => ray.Opacity == .49));
        Assert.All(unknown, ray => Assert.Equal((.042, new MicMarkInk(Muted: 1)), (ray.Half, ray.Ink)));
    }

    [Fact]
    public void RepeatedCoreMessagesDoNotRestartTheNoticeOrTheStep()
    {
        var motion = new MicMarkMotion(() => MicMarkVariant.Falling);
        var mic = new Microphone(null, false, "heard", Ask: "first");
        Assert.True(motion.Set(MicMarkState.From(mic), 0));
        Assert.False(motion.Set(MicMarkState.From(mic with { Doubt = "unknown" }), .5));
        Assert.False(motion.Moving(1.57));
        Assert.Equal<MicMarkRay>(MicMarkShape.Noticed(48, MicMarkShape.Notice, MicMarkVariant.Falling), motion.Frame(48, 1.6));

        mic = mic with { Ask = null, Check = new(1, 4, ["press"], true, null) };
        Assert.True(motion.Set(MicMarkState.From(mic), 2));
        var at = motion.Frame(48, 2.4);
        Assert.False(motion.Set(MicMarkState.From(mic with { Check = mic.Check! with { Seen = ["field"] } }), 2.4));
        Assert.Equal<MicMarkRay>(at, motion.Frame(48, 2.4));
        Assert.True(motion.Moving(2.6));
        Assert.False(motion.Moving(2.69));
    }

    [Fact]
    public void OneChoicePerNoticeAndAnOverrideForTheNextNotice()
    {
        var choices = 0;
        var motion = new MicMarkMotion(() => ++choices == 1 ? MicMarkVariant.Split : MicMarkVariant.Falling);
        motion.Set(new(MicMarkKind.Noticed), 0);
        Assert.Equal(MicMarkVariant.Split, motion.Variant);
        motion.PreferredVariant = MicMarkVariant.Falling;
        motion.Set(new(MicMarkKind.Check, 0, true, true), .4);
        motion.Set(new(MicMarkKind.NoSignal), .8);
        motion.Set(new(MicMarkKind.Unknown), 1);
        Assert.Equal(MicMarkVariant.Split, motion.Variant);
        Assert.Equal(1, choices);
        motion.Set(default, 1.1);
        motion.Set(new(MicMarkKind.Noticed), 1.2);
        Assert.Equal(MicMarkVariant.Falling, motion.Variant);
        Assert.Equal(1, choices);
        motion.Set(default, 1.3);
        motion.PreferredVariant = null;
        motion.Set(new(MicMarkKind.Noticed), 1.4);
        Assert.Equal(2, choices);
    }

    [Theory]
    [InlineData(48)]
    [InlineData(24)]
    public void NoticeWithoutAnimationKeepsTheRedSlash(int count)
    {
        var motion = new MicMarkMotion();
        motion.Set(new(MicMarkKind.Noticed), 0);
        motion.Finish(0);
        var frame = motion.Frame(count, 1, animate: false);
        Assert.Equal(count / 4, frame.Count(ray => ray.Ink.Cut == 1));
        Assert.Equal<MicMarkRay>(frame, motion.Frame(count, 10, animate: false));
        Assert.False(motion.Moving(1));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void TurningOffAnimationFinishesBothSizesAndDoesNotReplayTheStep(bool user, bool windows)
    {
        var policy = new RayMotion();
        var motion = new MicMarkMotion();
        motion.Set(new(MicMarkKind.Noticed), 0);
        motion.Set(new(MicMarkKind.Check, 2, true, true), .4);
        Assert.True(motion.Recheck(.5, policy));
        policy.User = user;
        policy.Windows = windows;
        Assert.False(motion.Recheck(.5, policy));
        Assert.False(motion.Moving(.501));
        Assert.Equal<MicMarkRay>(MicMarkShape.Checking(48, 2, 1, MicMarkShape.Wave), motion.Frame(48, .5));
        Assert.Equal<MicMarkRay>(MicMarkShape.Checking(24, 2, 1, MicMarkShape.Wave), motion.Frame(24, 1));
        Assert.False(motion.Set(new(MicMarkKind.Check, 2, true, true), .6));
        policy.User = policy.Windows = true;
        Assert.False(motion.Recheck(.6, policy));
        Assert.False(motion.Moving(.6));
    }
}
