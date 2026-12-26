using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class RaySignTests
{
    private static readonly RayPalette Colors = RayPalette.Make(0xfffbfaf8, 0xff635d57, 0xff2b46c4, 0xff00808c, 0xff171513,
        [0xff1f5fd0, 0xff00736a, 0xffad1f69, 0xff805300, 0xff6b3fc4, 0xff9c3a1c]);

    private static readonly RaySignForm[] Icons = [RaySignForm.Phone, RaySignForm.Camera, RaySignForm.Speaker, RaySignForm.Project];

    [Theory]
    [InlineData(12)]
    [InlineData(18)]
    [InlineData(24)]
    [InlineData(48)]
    [InlineData(72)]
    public void EveryShapeHasTheSameRays(int count)
    {
        var total = count + 1;
        Assert.Equal(total, RaySignShape.Ring(count).Length);
        Assert.Equal(total, RaySignShape.Ring(count, 1).Length);
        foreach (var bloom in Enum.GetValues<RayBloom>())
        foreach (var p in new[] { 0, .3, 1 })
            Assert.Equal(total, RaySignShape.Flower(count, bloom, p).Length);
        foreach (var form in Icons)
        {
            var icon = RaySignShape.Icon(form, count);
            Assert.Equal(total, icon.Length);
            Assert.All(icon, ray => Assert.True(ray.Width > 0 && ray.Half > 0 && Math.Abs(ray.X) <= RaySignShape.Reach
                                                && Math.Abs(ray.Y) <= RaySignShape.Reach));
        }
    }

    [Fact]
    public void RingIsTheLogo()
    {
        var rays = RaySignShape.Ring(24);
        for (var i = 0; i < 24; i++)
        {
            var ray = rays[i];
            var outer = Math.Sqrt(ray.X * ray.X + ray.Y * ray.Y) + ray.Half;
            Assert.Equal(1, outer, 9);
            Assert.InRange(ray.Half * 2, .149, .341); // Three crests inside, an even circle outside.
            Assert.Equal(.10, ray.Width, 9);
        }
        // The first ray starts at the tail, as in the logo.
        Assert.Equal(RaySignShape.TailAngle, Math.Atan2(rays[0].X, -rays[0].Y) + Math.Tau, 9);
        Assert.Equal(RaySignShape.Tail, rays[24]);
        // Gathered, 72 rays lie three by three on the 24 of the logo.
        var gathered = RaySignShape.Ring(72, 1);
        for (var i = 0; i < 72; i++)
        {
            Assert.Equal(rays[i / 3].X, gathered[i].X, 9);
            Assert.Equal(rays[i / 3].Y, gathered[i].Y, 9);
        }
    }

    [Fact]
    public void IconsOfThirteenRaysAreTheMockUp()
    {
        // typeShapes.camera in design/recording-window.html, in radiuses of the ring.
        var camera = RaySignShape.Icon(RaySignForm.Camera, 12).OrderBy(ray => ray.X).ToArray();
        Assert.Equal((3 - 12) / 9.6, camera[0].X, 9);
        Assert.Equal(0, camera[0].Y, 9);
        Assert.Equal(Math.PI / 2, camera[0].Angle, 9);
        Assert.Equal(4.6 / 9.6, camera[0].Half, 9);
        Assert.Equal(1.95 / 9.6, camera[0].Width, 9);
        Assert.Equal((17.2 + 1.2 * 4 - 12) / 9.6, camera[^1].X, 9);
        Assert.Equal((.7 + .95 * 4) / 9.6, camera[^1].Half, 9);
        // The phone is one solid curve from 5,5 to 19,19.
        Assert.Contains(RaySignShape.Icon(RaySignForm.Phone, 12), ray =>
            Math.Abs(ray.X - Math.Cos(ray.Angle) * 1.1 / 9.6 + 7 / 9.6) < 1e-6 && Math.Abs(ray.Y - Math.Sin(ray.Angle) * 1.1 / 9.6 + 7 / 9.6) < 1e-6);
    }

    [Fact]
    public void MoreRaysCutTheStrokesOfAnIcon()
    {
        foreach (var form in new[] { RaySignForm.Phone, RaySignForm.Camera, RaySignForm.Speaker })
        {
            var length = RaySignShape.Icon(form, 12).Sum(ray => 2 * ray.Half);
            Assert.Equal(length, RaySignShape.Icon(form, 48).Sum(ray => 2 * ray.Half), 6);
            Assert.Equal(length, RaySignShape.Icon(form, 72).Sum(ray => 2 * ray.Half), 6);
        }
    }

    [Fact]
    public void RaysFlyTheShortWay()
    {
        var a = new RayStroke(0, 0, 0, .1, .1);
        var b = new RayStroke(1, 1, Math.PI * .9, .3, .2);
        Assert.Equal(a, RaySignShape.Blend(a, b, 0));
        Assert.Equal(b, RaySignShape.Blend(a, b, 1));
        // A stroke at .9 π looks the same as one at −.1 π: it turns a little back, not almost half around.
        Assert.Equal(-.1 * Math.PI, RaySignShape.Turn(0, .9 * Math.PI), 9);
        for (var x = -10.0; x < 10; x += .37)
            Assert.InRange(RaySignShape.Turn(.4, x), -Math.PI / 2, Math.PI / 2);
    }

    [Fact]
    public void ChangeOfShapeMovesAndEnds()
    {
        var motion = new RaySignMotion(new RaySignState { Count = 24 }, new RayMotion());
        Assert.False(motion.Moving(10));
        motion.Set(new RaySignState { Count = 24, Form = RaySignForm.Phone }, 10, Colors);
        Assert.True(motion.Moving(10.1));
        var middle = motion.Frame(10.4, Colors);
        Assert.Equal(25, middle.Length);
        Assert.NotEqual(RaySignShape.Ring(24)[0], middle[0].Stroke);
        Assert.NotEqual(RaySignShape.Icon(RaySignForm.Phone, 24)[0], middle[0].Stroke);
        Assert.False(motion.Moving(10 + RaySignMotion.Morph));
        Assert.Equal(RaySignShape.Icon(RaySignForm.Phone, 24), motion.Frame(11, Colors).Select(ray => ray.Stroke));
        Assert.Throws<ArgumentException>(() => motion.Set(new RaySignState { Count = 48 }, 12, Colors));
    }

    [Fact]
    public void OnlyWorkGoingOnMoves()
    {
        var motion = new RaySignMotion(new RaySignState { Count = 48, Progress = 0 }, new RayMotion());
        Assert.False(motion.Moving(0)); // Waiting in the queue.
        motion.Set(new RaySignState { Count = 48, Progress = .4, Working = true }, 0, Colors);
        Assert.True(motion.Moving(0));
        Settle(motion, 0, 5);
        Assert.Equal(.4, motion.Shown);
        Assert.True(motion.Moving(5)); // The edge of the work keeps breathing.
        motion.Set(new RaySignState { Count = 48, Progress = .4 }, 5, Colors);
        Assert.False(motion.Moving(5)); // Paused: not a single frame.
        motion.Set(new RaySignState { Count = 48, Failed = true, Working = true }, 6, Colors);
        Assert.False(motion.Moving(6)); // An error does not move either.
    }

    [Fact]
    public void VoiceStretchesRaysAndCalmsDown()
    {
        var motion = new RaySignMotion(new RaySignState(), new RayMotion());
        var still = motion.Frame(0, Colors);
        motion.Push(1, 0);
        Assert.True(motion.Moving(0));
        Assert.Contains(motion.Frame(0, Colors).Zip(still), pair => pair.First.Stroke.Half > pair.Second.Stroke.Half + .01);
        Settle(motion, 0, 3);
        Assert.False(motion.Moving(3));
        Assert.Equal(still, motion.Frame(3, Colors));
    }

    [Fact]
    public void NoFramesWithoutMotion()
    {
        var policy = new RayMotion();
        var motion = new RaySignMotion(new RaySignState { Count = 72, Progress = .2, Working = true }, policy);
        var (starts, stops) = (0, 0);
        var ticker = new RayTicker(() => starts++, () => stops++);
        var now = 0.0;
        void Run(double seconds)
        {
            for (var end = now + seconds; now < end; now += 1.0 / 30)
            {
                ticker.Want(motion.Moving(now));
                if (!ticker.Running) continue;
                motion.Advance(now);
                ticker.Count();
            }
            ticker.Want(motion.Moving(now));
        }

        Run(2);
        Assert.InRange(ticker.Frames, 55, 61);
        motion.Set(motion.State with { Working = false }, now, Colors);
        var paused = ticker.Frames;
        Run(10);
        Assert.Equal(paused, ticker.Frames);
        Assert.Equal((1, 1), (starts, stops));
        motion.Set(motion.State with { Form = RaySignForm.Camera }, now, Colors);
        Run(3);
        Assert.InRange(ticker.Frames - paused, 26, 29); // About 0,9 s of a change at 30 frames, then still again.
        Assert.False(ticker.Running);
    }

    [Fact]
    public void SwitchedOffSignsShowTheEndAtOnce()
    {
        var policy = new RayMotion { User = false };
        var motion = new RaySignMotion(new RaySignState { Count = 48, Progress = 0 }, policy);
        motion.Set(new RaySignState { Count = 48, Progress = .7, Working = true }, 0, Colors);
        Assert.Equal(.7, motion.Shown);
        Assert.False(motion.Moving(0));
        motion.Set(motion.State with { Form = RaySignForm.Speaker }, 0, Colors);
        Assert.False(motion.Moving(0));
        Assert.Equal(RaySignShape.Icon(RaySignForm.Speaker, 48), motion.Frame(0, Colors).Select(ray => ray.Stroke));
        motion.Push(1, 0);
        Assert.False(motion.Moving(0));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void EitherAnimationSwitchStopsWavesAndMorphs(bool user, bool windows)
    {
        var policy = new RayMotion { User = user, System = windows };
        Assert.False(policy.Allows(RayRole.Wave));
        Assert.False(policy.Allows(RayRole.Morph));
        Assert.False(policy.Allows(RayRole.Flower));
        policy.User = policy.System = true;
        Assert.True(policy.Allows(RayRole.Wave));
        Assert.True(policy.Allows(RayRole.Morph));
    }

    [Fact]
    public void SlowComputerStopsFlowersFirstThenWaves()
    {
        var policy = new RayMotion();
        Assert.Null(policy.Reason);
        var changes = 0;
        policy.Changed += () => changes++;
        policy.Load = RayLoad.NoFlowers;
        Assert.False(policy.Allows(RayRole.Flower));
        Assert.True(policy.Allows(RayRole.Wave));
        Assert.Contains("цветки", policy.Reason);
        var flower = new RaySignMotion(new RaySignState { Form = RaySignForm.Flower, Count = 18, Progress = 0 }, policy);
        flower.Set(flower.State with { Progress = .5 }, 0, Colors);
        Assert.False(flower.Moving(0));
        var ring = new RaySignMotion(new RaySignState { Count = 48, Progress = .5, Working = true }, policy);
        Assert.True(ring.Moving(0));

        policy.Load = RayLoad.NoWaves;
        Assert.False(policy.Allows(RayRole.Wave));
        Assert.True(policy.Allows(RayRole.Morph));
        Assert.Contains("волны", policy.Reason);
        ring.Recheck(0);
        Assert.False(ring.Moving(0));
        policy.User = false;
        Assert.Equal("Анимация выключена в настройках.", policy.Reason);
        policy.User = true;
        policy.System = false;
        Assert.Equal("Анимация выключена в системе.", policy.Reason);
        Assert.Equal(5, changes);
    }

    /// <summary>The animation goes away because of the load or by a choice, and what the sign tells stays.</summary>
    [Theory]
    [InlineData(true, RayLoad.NoFlowers)]
    [InlineData(true, RayLoad.NoWaves)]
    [InlineData(false, RayLoad.Fine)]
    public void ProgressIsSeenWithoutAnimation(bool user, RayLoad load)
    {
        var policy = new RayMotion();
        var ring = new RaySignMotion(new RaySignState { Count = 24, Progress = .25, Working = true }, policy);
        policy.User = user;
        policy.Load = load;
        ring.Recheck(0);
        foreach (var share in new[] { .5, .75 })
        {
            ring.Set(ring.State with { Progress = share }, 1, Colors);
            Settle(ring, 1, 4);
            var rays = ring.Frame(4, Colors);
            Same(Colors.Work(RaySignShape.RingAngle(24, (int)(24 * share) - 2)), rays[(int)(24 * share) - 2].Color);
            Same(Colors.Pale, rays[23].Color);
        }
    }

    [Fact]
    public void RaysTakeTheColorsOfWorkAndSpeakers()
    {
        var motion = new RaySignMotion(new RaySignState { Count = 24, Progress = .5 }, new RayMotion());
        var rays = motion.Frame(0, Colors);
        Same(Colors.Work(RaySignShape.RingAngle(24, 0)), rays[0].Color);
        Same(Colors.Pale, rays[23].Color);
        motion.Set(new RaySignState { Count = 24, Speakers = [new(1, .5), new(0, .25), new(null, .25)] }, 0, Colors);
        Assert.True(motion.Moving(.1));
        Settle(motion, 0, 3);
        rays = motion.Frame(3, Colors);
        Same(Colors.Speaker(1), rays[0].Color);
        Same(Colors.Accent, rays[13].Color);
        Same(Colors.Unknown, rays[22].Color);
        Assert.All(new RaySignMotion(new RaySignState { Count = 24, Failed = true }, new RayMotion()).Frame(0, Colors),
            ray => Same(Colors.Pale, ray.Color));
    }

    [Fact]
    public void SpeakersHaveTheColorsOfTheConversation()
    {
        // The same order as SpeakerBrush.Key: 1 → Speaker1, 7 → Speaker1, -1 → Speaker4.
        Assert.Equal(0, RayPalette.Slot(1));
        Assert.Equal(5, RayPalette.Slot(6));
        Assert.Equal(0, RayPalette.Slot(7));
        Assert.Equal(3, RayPalette.Slot(-1));
        Assert.Equal(Colors.Speakers[1], Colors.Speaker(2));
        Assert.Equal(Colors.Accent, Colors.Speaker(0));
        foreach (var argb in new uint[] { 0xff2b46c4, 0xff000000, 0xffffffff, 0xff63d6d6 })
            Assert.Equal(argb, RayColor.FromArgb(argb).ToArgb());
    }

    [Fact]
    public void FlowerOpensWithTheReply()
    {
        foreach (var bloom in Enum.GetValues<RayBloom>())
        {
            var whole = RaySignShape.Flower(18, bloom, 1);
            Assert.All(whole, ray => Assert.Equal(1, ray.Opacity, 9));
            Assert.All(whole, ray => Assert.Equal(1, ray.Fill, 9));
        }
        var motion = new RaySignMotion(new RaySignState { Form = RaySignForm.Flower, Count = 18, Progress = 0 }, new RayMotion());
        Assert.Equal(1, motion.Dot);
        motion.Set(motion.State with { Progress = 1 }, 0, Colors);
        Settle(motion, 0, 3);
        Assert.Equal(0, motion.Dot);
    }

    private static void Same(RayColor expected, RayColor actual) => Assert.Equal(expected.ToArgb(), actual.ToArgb());

    private static void Settle(RaySignMotion motion, double from, double to)
    {
        for (var now = from; now <= to; now += 1.0 / 30) motion.Advance(now);
        motion.Advance(to);
    }
}
