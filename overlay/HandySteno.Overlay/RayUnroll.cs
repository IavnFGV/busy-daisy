namespace HandySteno.Overlay;

/// <summary>Three ways the ring of a recording turns into the line of the player.</summary>
public enum RayTurn { Open, Roll, Wave }

/// <summary>
/// Where the flight goes, in pixels of the layer that draws it. X and Cy: the center of the ring at the start.
/// Y: the line the rays land on, 8 pixels above its middle. Start and Span: the line from left to right. Height: the whole layer.
/// </summary>
internal readonly record struct UnrollPlace(double X, double Cy, double Y, double Height, double Start, double Span, int Count, double Thin,
    double? Knob = null);

/// <summary>One frame of the flight. U: the place of each ray along the recording, from 0 to 1.</summary>
internal sealed record UnrollFrame(RayStroke[] Rays, double[] U, RayStroke Tail, double Progress);

/// <summary>
/// The ring of a recording leaves its row and unrolls straight into the line of the player, without a stop in the middle:
/// raysAt, unroll and roll from design/recording-window.html. The whole way takes 0.85 s.
/// </summary>
internal static class RayUnroll
{
    private const double OpenAge = 2.03, Pace = 2.6, Fade = .16, Flying = 70;

    /// <summary>How long the opening goes.</summary>
    public static double Seconds => (OpenAge + Fade) / Pace;

    /// <summary>The player shows only after the rays have landed on its line, while they fade (author, 19 December 2026).</summary>
    public static double PlayerShown(double raw) => RaySignShape.Smooth(Clamp((raw - .9) / .1));

    /// <summary>Not the same way twice in a row.</summary>
    public static RayTurn Choose(RayTurn? previous, Random random)
    {
        var choices = Enum.GetValues<RayTurn>().Where(turn => turn != previous).ToArray();
        return choices[random.Next(choices.Length)];
    }

    /// <summary>Whole groups of 24 rays that fit the line, with even gaps; the line is trimmed on both sides.</summary>
    public static (double Inset, double Span, int Count) Track(double width)
    {
        var span = Math.Max(1, width - 20);
        var count = RaySignShape.LogoBars * Math.Max(1, Math.Min((int)Math.Floor(span / (5 * RaySignShape.LogoBars)),
            (int)Math.Round(span / (6 * RaySignShape.LogoBars))));
        var length = Math.Min(span, count * 7);
        return ((width - length) / 2, length, count);
    }

    /// <summary>Radius of the ring in a row whose sign is this wide: the ring there takes part of the box.</summary>
    public static double RowRadius(double size) => size / 2 / RaySignShape.Reach;

    /// <param name="raw">Time from 0 to 1.</param>
    /// <param name="from">The radius of the ring where it starts.</param>
    /// <param name="height">How tall a ray stands at its place on the line, half of it, in pixels.</param>
    public static UnrollFrame At(RayTurn mode, double raw, UnrollPlace l, double from, Func<double, double> height)
    {
        raw = Clamp(raw);
        var age = raw * (OpenAge + Fade);
        var r = Mix(from, Flying, RaySignShape.Smooth(Clamp(age / .8)));
        if (mode == RayTurn.Wave)
        {
            // Its ends land at different times, so the whole ring drifts along or it would fold.
            var f = RaySignShape.Smooth(Clamp(age / 1.25));
            l = l with { X = Mix(l.X, l.Start + l.Span / 2, f), Cy = Mix(l.Cy, l.Y - 60, f) };
        }
        var p = RaySignShape.Smooth(raw);
        var rolling = mode == RayTurn.Roll;
        var spread = RaySignShape.Smooth(Clamp(raw / .32));
        var groupSize = l.Count / RaySignShape.LogoBars;
        var lead = Math.Min(1, groupSize - 1);
        var rays = new RayStroke[l.Count];
        var landed = new double[l.Count];
        var places = new double[l.Count];
        for (var i = 0; i < l.Count; i++)
        {
            var group = (Math.Floor((double)i / groupSize) + .5) / RaySignShape.LogoBars;
            var slot = (i + .5) / l.Count;
            var u = Mix(group, slot, spread);
            var a = LogoAngle(group, rolling ? -1 : 1);
            var homeH = r * (.15 + .19 * RaySignShape.Crest(a)) / 2;
            var width = Mix(.10 * r, l.Thin, RaySignShape.Smooth(Clamp(raw / .15)));
            var landing = mode == RayTurn.Wave ? RaySignShape.Smooth(Clamp((raw - .38 * (u - .5 / RaySignShape.LogoBars)) / .62)) : p;
            var size = rolling ? RaySignShape.Smooth(Clamp(raw / .33)) : landing;
            var bend = mode == RayTurn.Wave ? 4 * landing * (1 - landing) : 0;
            var h = Mix(homeH, height(slot), size) * (1 - .30 * bend);
            var q = rolling ? Roll(l, r, u, raw, h, width) : Unroll(l, r, u, landing, h, width);
            q = q with
            {
                X = q.X - Math.Sin(q.Angle + Math.PI / 2) * homeH * (1 - size),
                Y = q.Y + Math.Cos(q.Angle + Math.PI / 2) * homeH * (1 - size) - 42 * bend,
                Opacity = i % groupSize == lead ? 1 : RaySignShape.Smooth(Clamp((spread - .30) / .45)),
            };
            rays[i] = q;
            landed[i] = landing;
            places[i] = slot;
        }
        if (!rolling)
        {
            var edge = rays.Max(Bottom);
            var lift = Math.Max(0, edge - l.Y - 6 + 22 * (1 - p));
            for (var i = 0; i < rays.Length; i++)
                rays[i] = rays[i] with { Y = rays[i].Y - lift * (1 - RaySignShape.Smooth(Clamp((landed[i] - .85) / .15))) };
        }
        var home = Radial(RaySignShape.TailAngle, 1.12, 1.26, .10, l.X, l.Cy, r);
        // The tail becomes the knob of the player: the small tip under the scale.
        var dest = new RayStroke(l.Knob ?? l.Start, l.Y + 35, Math.PI / 2, 3.5, 4);
        var tail = Fly(home, dest, RaySignShape.Smooth(Clamp((raw - .12) / .70)));
        var lowest = rays.Max(Bottom);
        var dip = RaySignShape.Smooth(Clamp(raw / (rolling ? .20 : .29)));
        var settle = RaySignShape.Smooth(Clamp((raw - .76) / .24));
        if (rolling)
        {
            var carry = RaySignShape.Smooth(Clamp(raw / .33)) * (1 - RaySignShape.Smooth(Clamp((raw - .13) / .28)));
            tail = tail with { X = tail.X + .92 * (l.Start - l.X) * carry };
        }
        tail = tail with { Half = Mix(home.Half, dest.Half, RaySignShape.Smooth(Clamp((raw - .42) / .58))) };
        var reach = tail.Half * Math.Abs(Math.Sin(tail.Angle)) + tail.Width / 2;
        var lane = Math.Min(l.Height - reach - 1, Math.Max(lowest + reach + tail.Width + 1, l.Cy + 105));
        tail = tail with { Y = Mix(Mix(home.Y, lane, dip), dest.Y, settle) + 8 * settle };
        // The line rises to the middle of the player at the end.
        for (var i = 0; i < rays.Length; i++) rays[i] = rays[i] with { Y = rays[i].Y + 8 * settle };
        return new(rays, places, tail, p);
    }

    private static double Bottom(RayStroke r) => r.Y + Math.Abs(Math.Sin(r.Angle)) * r.Half + r.Width / 2;

    private static RayStroke Unroll(UnrollPlace l, double r, double u, double p, double h, double width)
    {
        var angle0 = LogoAngle(.5, 1) - Math.Tau;
        var turn = angle0 * (1 - p) * (1 - p);
        var a = Math.Tau * (1 - p) * (u - .5);
        var t = Mix(Math.Tau * r, l.Span, p) * (u - .5);
        var dx = t * (a == 0 ? 1 : Math.Sin(a) / a);
        var dy = t * (a == 0 ? 0 : 2 * Math.Pow(Math.Sin(a / 2), 2) / a);
        var x = Mix(l.X + r * Math.Sin(angle0), l.Start + l.Span / 2, p);
        var y = Mix(l.Cy - r * Math.Cos(angle0), l.Y, Math.Pow(p, 1.22)) - 36 * Math.Sin(Math.PI * p);
        return new(x + dx * Math.Cos(turn) - dy * Math.Sin(turn), y + dx * Math.Sin(turn) + dy * Math.Cos(turn), turn + a - Math.PI / 2, h, width);
    }

    private static double Paced(double t) => t > .5 ? 1 - Paced(1 - t) : (t < .20 ? t * t / .40 : t - .10) / .80;

    private static RayStroke Roll(UnrollPlace l, double r, double u, double raw, double h, double width)
    {
        var approach = RaySignShape.Smooth(Clamp(raw / .33));
        var f = Paced(Clamp((raw - .33) / .67));
        if (u <= f) return new(l.Start + l.Span * u, l.Y, Math.PI / 2, h, width);
        var left = u - f;
        var spin = Mix(LogoAngle(0, -1), Math.PI, approach) - Math.Tau * left;
        var radius = r * (1 - .12 * f);
        var x = Mix(l.X, l.Start + l.Span * f, approach);
        var y = Mix(l.Cy, l.Y - radius, approach);
        return new(x + Math.Sin(spin) * radius, y - Math.Cos(spin) * radius - 36 * approach * left * left, spin - Math.PI / 2, h, width);
    }

    private static RayStroke Radial(double a, double inner, double outer, double width, double x, double y, double r)
    {
        var middle = (inner + outer) / 2;
        return new(x + Math.Sin(a) * middle * r, y - Math.Cos(a) * middle * r, a - Math.PI / 2, (outer - inner) / 2 * r, width * r);
    }

    private static RayStroke Fly(RayStroke a, RayStroke b, double p)
    {
        var turn = ((b.Angle - a.Angle + 4.5 * Math.PI) % Math.PI + Math.PI) % Math.PI - Math.PI / 2;
        return new(Mix(a.X, b.X, p), Mix(a.Y, b.Y, p), a.Angle + turn * p, Mix(a.Half, b.Half, p), Mix(a.Width, b.Width, p));
    }

    private static double LogoAngle(double u, int sign) => RaySignShape.TailAngle + sign * Math.Tau * (u - .5 / RaySignShape.LogoBars);
    private static double Mix(double a, double b, double p) => a + (b - a) * p;
    private static double Clamp(double x) => Math.Clamp(x, 0, 1);
}
