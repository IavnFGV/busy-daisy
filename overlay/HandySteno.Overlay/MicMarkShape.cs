namespace HandySteno.Overlay;

internal enum MicMarkVariant { Falling, Split }

// Color weights keep a sampled frame independent of the current palette.
internal readonly record struct MicMarkInk(double Others = 0, double Muted = 0, double Cut = 0)
{
    public MicMarkInk Blend(MicMarkInk to, double p) =>
        new(MicMarkShape.Mix(Others, to.Others, p), MicMarkShape.Mix(Muted, to.Muted, p), MicMarkShape.Mix(Cut, to.Cut, p));
}

internal readonly record struct MicMarkRay(double X, double Y, double Angle, double Half, double Width, MicMarkInk Ink, double Opacity);

/// <summary>Normalized strokes from design/mic-check.html, sampled in seconds.</summary>
internal static class MicMarkShape
{
    public const int Large = 48, Small = 24;
    public const double Notice = 1.56, Settle = .48, Divide = .28, Wave = .68, Fill = .42, Finish = .98;
    private const double Tail = 15.0 / 24;
    private static readonly MicMarkInk Muted = new(Muted: 1), Cut = new(Cut: 1), Others = new(Others: 1);
    private static readonly Outline[] LargeCrossed = Microphone(Large, true), SmallCrossed = Microphone(Small, true);
    private static readonly Outline[] LargeOpen = Microphone(Large, false), SmallOpen = Microphone(Small, false);

    private readonly record struct Outline(double X, double Y, double Angle, double Half, bool Cut, double Order);

    public static MicMarkRay[] Ring(int count) => Rays(count, (a, _) => RingRay(count, a));

    public static MicMarkRay[] Noticed(int count, double t, MicMarkVariant variant)
    {
        var crossed = count == Small ? SmallCrossed : LargeCrossed;
        var split = variant == MicMarkVariant.Split;
        var jitter = Pulse(t / .25) * Math.Sin(8 * Math.PI * t / .25);
        return Rays(count, (a, i) =>
        {
            var q = crossed[i];
            var home = RingRay(count, a, Voice(a, t), i == count * Tail);
            var side = Math.Sign(q.Order - .5);
            var edge = Math.Abs(q.Order - .5) * 2;
            var peel = split ? 1 - edge : 1 - q.Order;
            var lead = split ? .21 + .18 * Math.Abs(Math.Sin(a)) : .26 + .20 * Unit((double)i / count - Tail);
            var start = q.Cut ? .29 + .14 * peel : lead;
            var p = Smooth((t - start) / (q.Cut ? .57 : .63));
            var lift = q.Cut ? Smooth((t - .12 - .08 * peel) / .25) : 0;
            var drop = q.Cut ? Pulse((t - .16 - .07 * peel) / .54) : 0;
            var separation = split ? .23 * side * lift : .07 * Math.Sin(q.Order * 13) * lift;
            var fall = split ? .10 + .12 * edge : .30 + .16 * q.Order;
            var gap = 1 - .92 * Smooth((.145 - Math.Abs(q.X - q.Y) / Math.Sqrt(2)) / .12);
            var ink = q.Cut ? Cut.Blend(home.Ink, Smooth((t - .28 - .07 * peel) / .25)) : default;
            var source = new MicMarkRay(q.X + separation, q.Y + fall * lift, q.Angle,
                Mix(q.Half, .015, drop), Thick(count) * (q.Cut ? 1.32 + .22 * drop : 1.08),
                ink, q.Cut ? 1 : Mix(gap, 1, Smooth((t - .08) / .32)));
            source = Pose(source, .046 * jitter, -.025 * jitter, .062 * jitter + (q.Cut ? .19 * lift * side : 0));
            return Morph(source, home, p, split ? .23 * Math.Sign(q.X) : .15);
        });
    }

    public static MicMarkRay[] Settled(int count, double t, MicMarkRay[] from)
    {
        var wobble = Pulse(t / Settle) * Math.Sin(Math.Tau * t / .21);
        return Rays(count, (a, i) => Pose(Morph(from[i], RingRay(count, a), Smooth(t / Settle)), .053 * wobble, 0, -.047 * wobble));
    }

    public static MicMarkRay[] Checking(int count, int step, double fill, double waveTime)
    {
        var quarterSize = count / 4;
        return Rays(count, (a, i) =>
        {
            var quarter = i / quarterSize;
            var slot = (i % quarterSize + .5) / quarterSize;
            var hue = new MicMarkInk(Others: .29 + .25 * Math.Sin(quarter * 1.8 + slot));
            var waveAt = Unit((double)i / count - step / 4.0);
            var wave = Pulse(waveTime / Wave) * Smooth(1 - Math.Abs(waveAt - waveTime / Wave) / .23);
            var filled = Smooth(((quarter < step ? 1 : quarter == step ? fill : 0) - slot * .46) / .54);
            var ink = Muted.Blend(hue, filled).Blend(Others, .55 * wave);
            var partition = a + .069 * (1 - 2 * slot) + Math.Tau / (2 * count);
            return Radial(partition, .86 + .065 * wave, .055 + .064 * filled + .105 * wave,
                Thick(count) * (1 + .21 * filled), ink, Mix(.46, 1, filled) + .19 * wave * (1 - filled));
        });
    }

    public static MicMarkRay[] Result(int count, double t, bool noSignal, MicMarkRay[] from)
    {
        var open = count == Small ? SmallOpen : LargeOpen;
        var wobble = noSignal ? 0 : Pulse((t - .75) / .23) * Math.Sin(Math.Tau * (t - .75) / .115);
        return Rays(count, (a, i) =>
        {
            var q = open[i];
            var target = noSignal ? RingRay(count, a) with { Half = .055, Opacity = .39, Ink = Muted }
                : new MicMarkRay(q.X, q.Y, q.Angle, q.Half, Thick(count) * 1.08, default, 1);
            var p = noSignal ? Smooth(t / Finish) : Smooth((t - .14 * Unit((double)i / count - Tail)) / .61);
            return Pose(Morph(from[i], target, p, noSignal ? 0 : -.14), .041 * wobble, -.026 * wobble, -.034 * wobble);
        });
    }

    public static MicMarkRay[] Unknown(int count) =>
        Rays(count, (a, i) => RingRay(count, a) with { Half = .042, Opacity = i % 2 == 0 ? .49 : 0, Ink = Muted });

    public static MicMarkRay[] Blend(MicMarkRay[] from, MicMarkRay[] to, double p)
    {
        if (p == 1) return to;
        return Rays(to.Length, (_, i) => Morph(from[i], to[i], p));
    }

    private static Outline[] Microphone(int count, bool crossed)
    {
        const double width = .27, side = .5, arc = Math.PI * width;
        var cuts = crossed ? count / 4 : 0;
        var body = (int)Math.Round((count - cuts) * .5);
        var cup = (int)Math.Round((count - cuts) * .31);
        var stem = Math.Max(1, (int)Math.Round((count - cuts) * .08));
        var foot = count - cuts - body - cup - stem;

        return Along(body, 2 * (arc + side), Capsule)
            .Concat(Along(cup, Math.PI * .5, s => (-.5 * Math.Cos(2 * s), -.12 + .5 * Math.Sin(2 * s))))
            .Concat(Along(stem, .29, s => (0, .45 + s)))
            .Concat(Along(foot, .56, s => (-.28 + s, .78)))
            .Concat(Along(cuts, 2.1, s => ((-1.05 + s) / Math.Sqrt(2), (-1.05 + s) / Math.Sqrt(2)), true))
            .OrderBy(q => Unit(Math.Atan2(q.X, -q.Y) / Math.Tau))
            .ToArray();

        static (double, double) Capsule(double s)
        {
            if (s < side) return (width, -.55 + s);
            if (s < side + arc) return (width * Math.Cos((s - side) / width), -.05 + width * Math.Sin((s - side) / width));
            if (s < 2 * side + arc) return (-width, -.05 - (s - side - arc));
            var a = Math.PI + (s - 2 * side - arc) / width;
            return (width * Math.Cos(a), -.55 + width * Math.Sin(a));
        }
    }

    private static IEnumerable<Outline> Along(int count, double length, Func<double, (double X, double Y)> point, bool cut = false)
    {
        for (var i = 0; i < count; i++)
        {
            var order = (i + .5) / count;
            var s = order * length;
            var (x, y) = point(s);
            var (u, v) = point(s + .001);
            yield return new Outline(x, y, Math.Atan2(v - y, u - x), length / count * .31, cut, order);
        }
    }

    private static MicMarkRay[] Rays(int count, Func<double, int, MicMarkRay> stroke)
    {
        var rays = new MicMarkRay[count];
        for (var i = 0; i < count; i++)
            rays[i] = stroke((double)i / count * Math.Tau, i);
        return rays;
    }

    private static double Voice(double a, double t)
    {
        var arrival = Smooth((t - .47) / .55);
        var rest = Smooth((t - 1.16) / .40);
        var crest = Math.Pow(.5 + .5 * Math.Cos(3 * a + .2), 1.3);
        var speech = .54 + .21 * Math.Sin(22 * t - 3 * a) + .22 * Math.Sin(14 * t - a);
        return arrival * Mix(speech, .24, rest) * (.41 + .59 * crest);
    }

    private static MicMarkRay RingRay(int count, double a, double sound = 0, bool tail = false)
    {
        var extra = tail ? sound * .22 : 0;
        var ink = new MicMarkInk(Others: .37 - .30 * Math.Cos(a + sound * 1.7));
        return Radial(a, .86 + extra, .076 + .19 * sound + extra * .15, Thick(count), ink, .86 + .14 * sound);
    }

    private static MicMarkRay Radial(double a, double r, double h, double w, MicMarkInk ink, double opacity) =>
        new(Math.Sin(a) * r, -Math.Cos(a) * r, a - Math.PI / 2, h, w, ink, opacity);

    private static MicMarkRay Morph(MicMarkRay from, MicMarkRay to, double p, double arc = 0)
    {
        if (p == 0) return from;
        if (p == 1) return to;
        var x = Mix(from.X, to.X, p);
        var y = Mix(from.Y, to.Y, p);
        var curl = arc * Math.Sin(Math.PI * p);
        var turn = (to.Angle - from.Angle) / Math.PI + .5;
        return new MicMarkRay(x - y * curl, y + x * curl, from.Angle + ((turn - Math.Floor(turn)) * Math.PI - Math.PI / 2) * p,
            Mix(from.Half, to.Half, p), Mix(from.Width, to.Width, p), from.Ink.Blend(to.Ink, p), Mix(from.Opacity, to.Opacity, p));
    }

    private static MicMarkRay Pose(MicMarkRay q, double dx, double dy, double a) => q with
    {
        X = q.X * Math.Cos(a) - q.Y * Math.Sin(a) + dx,
        Y = q.X * Math.Sin(a) + q.Y * Math.Cos(a) + dy,
        Angle = q.Angle + a,
    };

    private static double Thick(int count) => count == Small ? .085 : .052;
    private static double Unit(double x) => (x % 1 + 1) % 1;
    private static double Pulse(double x) => x <= 0 || x >= 1 ? 0 : Math.Pow(Math.Sin(Math.PI * x), 2);
    internal static double Mix(double a, double b, double p) => a + (b - a) * p;

    internal static double Smooth(double x)
    {
        var p = Math.Clamp(x, 0, 1);
        return p * p * (3 - 2 * p);
    }
}
