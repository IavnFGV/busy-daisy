using HandySteno.Motion;

namespace HandySteno.Overlay;

/// <summary>A color in linear light, so mixes look even, as in the mock-ups.</summary>
internal readonly record struct RayColor(double R, double G, double B)
{
    public static RayColor FromArgb(uint argb) => new(Linear(argb >> 16), Linear(argb >> 8), Linear(argb));

    public RayColor Mix(RayColor to, double p) =>
        new(R + (to.R - R) * p, G + (to.G - G) * p, B + (to.B - B) * p);

    public uint ToArgb() => 0xff000000u | Srgb(R) << 16 | Srgb(G) << 8 | Srgb(B);

    private static double Linear(uint channel)
    {
        var v = (channel & 255) / 255.0;
        return v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4);
    }

    private static uint Srgb(double v)
    {
        v = Math.Clamp(v, 0, 1);
        return (uint)Math.Round(255 * (v <= .0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - .055));
    }
}

/// <summary>
/// The colors a sign needs. Pale: rays not reached yet. Work: a ramp from the accent to the others, as in all rings.
/// Speakers: 0 is the user in the accent, others as in the conversation, unknown is muted.
/// </summary>
internal sealed record RayPalette(RayColor Pale, RayColor Accent, RayColor Others, RayColor Ink, RayColor Unknown,
    IReadOnlyList<RayColor> Speakers)
{
    /// <param name="pale">High contrast gives its own; otherwise surface and muted are mixed, as in the mock-up.</param>
    public static RayPalette Make(uint surface, uint muted, uint accent, uint others, uint ink, IReadOnlyList<uint> speakers,
        uint? pale = null) =>
        new(pale is { } own ? RayColor.FromArgb(own) : RayColor.FromArgb(surface).Mix(RayColor.FromArgb(muted), .4),
            RayColor.FromArgb(accent), RayColor.FromArgb(others), RayColor.FromArgb(ink), RayColor.FromArgb(muted),
            speakers.Select(RayColor.FromArgb).ToArray());

    public RayColor Work(double angle) => Work(Accent, Others, angle);

    internal static RayColor Work(RayColor accent, RayColor others, double angle) => accent.Mix(others, .5 + .5 * Math.Sin(angle));

    public RayColor Speaker(int? speaker) => speaker switch
    {
        null => Unknown,
        0 => Accent,
        { } id => Speakers.Count == 0 ? Unknown : Speakers[Slot(id) % Speakers.Count],
    };

    /// <summary>The same order as the names in the conversation (SpeakerBrush).</summary>
    public static int Slot(int id) => (Math.Abs(id) - 1 + (id < 0 ? 3 : 0)) % 6;
}

/// <summary>Who spoke how long: shares of the whole, in order.</summary>
public readonly record struct RaySpeakerPart(int? Speaker, double Share);

/// <summary>What a sign shows. The number of rays is set once: a sign never changes it.</summary>
public sealed record RaySignState
{
    public string? WorkStage { get; init; }
    public RaySignForm Form { get; init; }

    /// <summary>Rays besides the tail: 24 in the logo, 48 while a file is recognised in a list, 72 when it is opened.</summary>
    public int Count { get; init; } = RaySignShape.LogoBars;

    /// <summary>Share of the work done, from 0 to 1. Null: nothing is being done. For a flower: how much of the reply is heard.</summary>
    public double? Progress { get; init; }

    /// <summary>Work is going on right now. Paused or waiting work does not move.</summary>
    public bool Working { get; init; }

    public bool Failed { get; init; }

    /// <summary>Known speakers color the rays once the work is done. Shares should add up to 1.</summary>
    public IReadOnlyList<RaySpeakerPart>? Speakers { get; init; }
    public IReadOnlyList<double>? Seams { get; init; }

    /// <summary>Extra rays gather back onto the 24 of the logo once the work is done.</summary>
    public bool Gather { get; init; }

    public RayBloom Bloom { get; init; }

    /// <summary>Phone, camera, speaker and project in the muted color, as inside the sign of a recording.</summary>
    public bool Quiet { get; init; }

    /// <summary>Recordings in a project.</summary>
    public int Parts { get; init; } = 3;

    internal int? SpeakerAt(double u)
    {
        if (Speakers is not { Count: > 0 } parts) return null;
        var end = 0.0;
        foreach (var part in parts)
            if ((end += part.Share) > u) return part.Speaker;
        return parts[^1].Speaker;
    }
}

/// <summary>A ray ready to draw: a stroke with its color.</summary>
internal readonly record struct SignRay(RayStroke Stroke, RayColor Color);

/// <summary>
/// Time for one sign, in seconds of any clock. Advance moves the smooth parts, Frame says where every ray is.
/// Moving is false as soon as nothing changes on screen, and then the sign asks for no frames.
/// </summary>
internal sealed class RaySignMotion
{
    public const double GatherWait = .12;
    public static readonly double Morph = MotionTimings.Seconds("morph"), Known = MotionTimings.Seconds("sign-colours"), GatherTime = MotionTimings.Seconds("sign-gather");
    private readonly RayMotion policy;
    private RaySignState state;
    private SignRay[]? from;
    private double entered = double.NegativeInfinity, knownAt = double.NegativeInfinity, advanced = double.NaN;
    private double shown, voice;

    public RaySignMotion(RaySignState first, RayMotion policy)
    {
        this.policy = policy;
        state = first;
        shown = Goal(first);
    }

    public RaySignState State => state;

    /// <summary>The visible share of the work: it follows Progress smoothly.</summary>
    public double Shown => shown;

    public double Voice => voice;

    private RayRole Role => state.Form == RaySignForm.Flower ? RayRole.Flower : RayRole.Morph;
    private bool Smooth => policy.Allows(Role);
    private bool Waves => policy.Allows(state.Form == RaySignForm.Flower ? RayRole.Flower : RayRole.Wave);

    /// <summary>A new state. A new form starts from the current frame, so a change in the middle of another is smooth.</summary>
    public void Set(RaySignState next, double now, RayPalette palette)
    {
        if (next.Count != state.Count) throw new ArgumentException("A sign keeps its number of rays.", nameof(next));
        Advance(now);
        if (next.Form != state.Form)
        {
            from = Frame(now, palette);
            entered = now;
        }
        // The work has ended: speakers take their colors, then extra rays gather.
        if (state.Progress != null && next.Progress == null && !next.Failed) knownAt = now;
        var goal = Goal(next);
        if (goal < shown) shown = goal; // A new start is at once.
        state = next;
        if (!Smooth) Finish(now);
    }

    /// <summary>A peak of sound from 0 to 1. Rays stretch with it and calm down by themselves.</summary>
    public void Push(double level, double now)
    {
        Advance(now);
        if (Waves) voice = Math.Max(voice, Math.Clamp(level, 0, 1));
    }

    public void Advance(double now)
    {
        var passed = double.IsNaN(advanced) ? 0 : Math.Clamp(now - advanced, 0, .1);
        advanced = now;
        var goal = Goal(state);
        shown = Smooth ? shown + (goal - shown) * (1 - Math.Exp(-5 * passed)) : goal;
        if (Math.Abs(goal - shown) < .002) shown = goal;
        voice = Waves ? voice * Math.Exp(-4 * passed) : 0;
        if (voice < .01) voice = 0;
    }

    /// <summary>The switch of animations has changed: what may no longer move comes to its end.</summary>
    public void Recheck(double now)
    {
        if (!Smooth) Finish(now);
        if (!Waves) voice = 0;
    }

    /// <summary>Everything comes to its end at once: animations are off.</summary>
    public void Finish(double now)
    {
        entered = knownAt = double.NegativeInfinity;
        shown = Goal(state);
        voice = 0;
        advanced = now;
    }

    public bool Moving(double now) =>
        now < entered + Morph || shown != Goal(state) || voice > 0 || now < knownAt + GatherWait + GatherTime + Known
        || Swelling || (Waves && state.WorkStage == "working");

    /// <summary>Only work that is going on swells, never a pause, a wait or an error.</summary>
    private bool Swelling => Waves && state is { Working: true, Failed: false, Progress: < 1 }
                             && state.Form is RaySignForm.Ring && shown > 0;

    /// <summary>How visible the dot before a flower is: it gives way to the petals.</summary>
    public double Dot => state.Form == RaySignForm.Flower ? 1 - RaySignShape.Smooth(shown * 6) : 0;

    public SignRay[] Frame(double now, RayPalette palette)
    {
        var target = Target(now, palette);
        if (from == null || now >= entered + Morph) return target;
        var count = state.Count;
        var rays = new SignRay[target.Length];
        for (var i = 0; i < rays.Length; i++)
        {
            var delay = RaySignShape.Delay(count, i);
            var p = RaySignShape.Smooth((now - entered - delay) / (Morph - .3));
            rays[i] = new SignRay(RaySignShape.Blend(from[i].Stroke, target[i].Stroke, p), from[i].Color.Mix(target[i].Color, p));
        }
        return rays;
    }

    private static double Goal(RaySignState s) => s.Failed ? 0 : Math.Clamp(s.Progress ?? 1, 0, 1);

    private SignRay[] Target(double now, RayPalette palette)
    {
        var count = state.Count;
        var known = state.Failed || state.Speakers == null ? 0 : RaySignShape.Smooth((now - knownAt) / Known);
        var gather = state.Gather && state.Progress == null && !state.Failed
            ? RaySignShape.Smooth((now - knownAt - Known - GatherWait) / GatherTime) : 0;
        var strokes = state.Form switch
        {
            RaySignForm.Ring => RaySignShape.Ring(count, gather),
            RaySignForm.Flower => RaySignShape.Flower(count, state.Bloom, shown),
            _ => RaySignShape.Icon(state.Form, count, state.Parts),
        };
        var rays = new SignRay[strokes.Length];
        for (var i = 0; i < strokes.Length; i++)
        {
            var tail = i == count;
            var u = tail ? .6 : RaySignShape.Place(count, i);
            var stroke = strokes[i];
            RayColor color;
            switch (state.Form)
            {
                case RaySignForm.Ring:
                    if (state.WorkStage is { } stage)
                    {
                        var light = ((u - now * .8) % 1 + 1) % 1;
                        color = stage switch
                        {
                            "done" => palette.Others,
                            "working" when Waves => palette.Unknown.Mix(palette.Accent, Math.Max(.15, 1 - light / .35)),
                            "working" => palette.Accent,
                            _ => palette.Unknown,
                        };
                        break;
                    }
                    var own = palette.Work(RaySignShape.RingAngle(count, i)).Mix(palette.Speaker(state.SpeakerAt(u)), known);
                    var at = shown * count - i;
                    var lit = state.Failed ? 0 : tail ? (shown > 0 || state.Progress == null ? 1 : 0) : RaySignShape.Smooth(at / 2);
                    color = palette.Pale.Mix(own, lit);
                    if (Swelling && !tail) stroke = Swell(stroke, at, now);
                    if (voice > 0) stroke = Stretch(stroke, RaySignShape.RingAngle(count, i), now);
                    break;
                case RaySignForm.Flower:
                    color = palette.Pale.Mix(palette.Speaker(state.SpeakerAt(0)), stroke.Fill);
                    break;
                default:
                    color = state.Failed ? palette.Pale : state.Quiet ? palette.Unknown : palette.Ink;
                    break;
            }
            if (!tail && state.Form == RaySignForm.Ring && state.Seams?.Any(seam => Math.Abs(u - seam) <= .55 / count) == true)
                stroke = stroke with { Opacity = 0 };
            rays[i] = new SignRay(stroke, color);
        }
        return rays;
    }

    // The rays at the edge of the work breathe, as in the opening of a file.
    private static RayStroke Swell(RayStroke s, double at, double now)
    {
        var edge = Math.Exp(-Math.Pow((at - .5) / 5, 2));
        var swell = 1 + .45 * edge * (.5 + .5 * Math.Sin(now * 5));
        var grow = 1 + (swell - 1) * .13;
        return s with { Half = s.Half * swell, X = s.X * grow, Y = s.Y * grow };
    }

    // The voice pulls rays outward from their inner end, crests first.
    private RayStroke Stretch(RayStroke s, double angle, double now)
    {
        var ripple = .6 + .4 * Math.Sin(11 * angle + 6 * now);
        var extra = .22 * voice * ripple * (.4 + .6 * RaySignShape.Crest(angle));
        return s with { Half = s.Half + extra / 2, X = s.X + Math.Sin(angle) * extra / 2, Y = s.Y - Math.Cos(angle) * extra / 2 };
    }
}
