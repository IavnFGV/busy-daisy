namespace HandySteno.Overlay;

internal readonly record struct SignMorph(double Value, double Target)
{
    internal const double Duration = .6;
    internal static SignMorph Icon => new(0, 0);
    internal SignMorph Hover(bool hovered, bool allowed) => allowed ? this with { Target = hovered ? 1 : 0 } : Icon;
    internal static SignMorph Daisy => new(1, 1);
    internal bool Moving => Value != Target;

    internal SignMorph Toggle(bool allowed) => allowed ? this with { Target = 1 - Target } : Daisy;

    internal SignMorph Advance(double seconds)
    {
        // MenuIconView already eases the rays along this path.
        var step = Math.Max(0, seconds) / Duration;
        return this with { Value = Target == 1 ? Math.Min(1, Value + step) : Math.Max(0, Value - step) };
    }
}

internal readonly record struct SignLife(double Phase, double Strength)
{
    internal const double Lap = 2.4;
    internal const double Fade = .2;

    internal SignLife Advance(double seconds, SignMorph morph, bool hovered, bool allowed)
    {
        if (!allowed) return default;
        var active = hovered && !morph.Moving;
        var strength = Math.Clamp(Strength + (active ? 1 : -1) * seconds / Fade, 0, 1);
        if (strength == 0) return default;
        var phase = active && Strength == 1 ? (Phase + seconds / Lap) % 1 : Phase;
        return new(phase, strength);
    }
}

internal readonly record struct SignHoverFrame(double Morph, SignLife Life = default, double Shake = 0)
{
    internal static SignHoverFrame Rest(bool header) => new(header ? 1 : 0);

    internal static SignHoverFrame Cycle(double seconds, bool header, bool allowed, bool waveAllowed = true)
    {
        if (!allowed) return Rest(header);
        var t = Math.Max(0, seconds) % 4.6;
        if (header)
        {
            if (t < .6) return new(1 - Ease(t / .6));
            if (t < 1.6) return new(0, Shake: ShakeAt(t - .6));
            if (t < 2.2) return new(Ease((t - 1.6) / .6));
            return new(1, LapAt(t - 2.2, waveAllowed));
        }
        if (t < .6) return new(Ease(t / .6));
        if (t < 3) return new(1, LapAt(t - .6, waveAllowed));
        if (t < 3.6) return new(Ease((3.6 - t) / .6));
        return new(0, Shake: ShakeAt(t - 3.6));
    }

    // Slow at both ends, as every change of form.
    private static double Ease(double p) { p = Math.Clamp(p, 0, 1); return p * p * (3 - 2 * p); }

    private static double ShakeAt(double seconds)
    {
        var p = Math.Clamp(seconds / .4, 0, 1);
        return 6 * (1 - p) * (1 - p) * Math.Sin(5 * Math.PI * p);
    }

    private static SignLife LapAt(double seconds, bool allowed)
    {
        if (!allowed) return default;
        var strength = Math.Clamp(Math.Min(seconds, SignLife.Lap - seconds) / SignLife.Fade, 0, 1);
        return new(seconds / SignLife.Lap, strength);
    }

    internal SignHoverFrame Return(double seconds, bool header, bool allowed)
    {
        if (!allowed || seconds >= SignMorph.Duration) return Rest(header);
        var p = Ease(seconds / SignMorph.Duration);
        var rest = Rest(header);
        return new(Morph + (rest.Morph - Morph) * p,
            Life with { Strength = Life.Strength * (1 - p) }, Shake * (1 - p));
    }

    internal SignHoverFrame Enter(double seconds, bool header, bool allowed, bool waveAllowed)
    {
        if (!allowed) return Rest(header);
        if (seconds >= SignMorph.Duration) return Cycle(seconds, header, allowed, waveAllowed);
        var p = Ease(seconds / SignMorph.Duration);
        return new(Morph + ((header ? 0 : 1) - Morph) * p,
            Life with { Strength = waveAllowed ? Life.Strength * (1 - p) : 0 }, Shake * (1 - p));
    }
}
