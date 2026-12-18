namespace HandySteno.Overlay;

/// <summary>What the rays of the sign are put together into.</summary>
public enum RaySignForm { Ring, Phone, Camera, Speaker, Project, Flower }

/// <summary>Three ways a small flower beside a reply opens while it is heard.</summary>
public enum RayBloom { Ray, Bud, Paint }

/// <summary>
/// One stroke in radiuses of the ring, its center at 0,0. Angle is the direction of the stroke itself,
/// Half its half length. Fill is how much of the speaker color a flower petal has taken.
/// </summary>
internal readonly record struct RayStroke(double X, double Y, double Angle, double Half, double Width,
    double Opacity = 1, double Fill = 1);

/// <summary>
/// Shapes from design/recording-window.html: flowerRays, denseRays, typeShapes. Every shape has the same
/// number of strokes for one count: the body rays and the tail last. So a shape never adds or drops a ray,
/// it only moves them.
/// </summary>
internal static class RaySignShape
{
    public const int LogoBars = 24, IconRays = 13;
    public const double TailAngle = Math.Tau * 15 / LogoBars;

    /// <summary>The farthest any shape reaches from the center, in radiuses of the ring.</summary>
    public const double Reach = 1.3;

    // Template strokes live in a 24 × 24 box, the ring of the logo has a radius of 9.6 there.
    private const double Box = 12, BoxRadius = 9.6;

    /// <summary>Rays and tail together.</summary>
    public static int Total(int count) => count + 1;

    /// <summary>Where a body ray sits on the ring, from 0 at the tail clockwise, before it gathers.</summary>
    public static double Place(int count, int i) => (i + .5) / count;

    /// <summary>The angle of a body ray in the ring, from the top clockwise. The tail has its own.</summary>
    public static double RingAngle(int count, int i) =>
        i >= count ? TailAngle : LogoAngle(Place(count, i));

    /// <summary>The logo with more rays while it works. Gather pulls them back onto the usual 24.</summary>
    public static RayStroke[] Ring(int count, double gather = 0)
    {
        var rays = new RayStroke[Total(count)];
        for (var i = 0; i < count; i++)
        {
            var own = Place(count, i);
            var home = (Math.Floor(own * LogoBars) + .5) / LogoBars;
            var a = LogoAngle(Mix(own, home, gather));
            rays[i] = Radial(a, 1 - (.15 + .19 * Crest(a)), 1, Mix(Thin(count), Thin(LogoBars), gather));
        }
        rays[count] = Tail;
        return rays;
    }

    public static RayStroke Tail => Radial(TailAngle, 1.12, 1.26, .10);

    /// <summary>Phone, camera, speaker or a project of several parts, put together from the rays of a ring.</summary>
    public static RayStroke[] Icon(RaySignForm form, int count, int parts = 3)
    {
        var total = Total(count);
        var template = form switch
        {
            RaySignForm.Phone => Phone(),
            RaySignForm.Camera => Camera(),
            RaySignForm.Speaker => Speaker(),
            RaySignForm.Project => Project(total, parts),
            _ => throw new ArgumentOutOfRangeException(nameof(form)),
        };
        var strokes = form == RaySignForm.Project ? template : Spread(template, total);
        // The leftmost ray of the ring flies to the leftmost stroke and so on: the shortest ways, as in the mock-up.
        var from = Order(Ring(count));
        var to = Order(strokes);
        var result = new RayStroke[total];
        for (var k = 0; k < total; k++) result[from[k]] = strokes[to[k]];
        return result;
    }

    /// <summary>A small sign beside a reply: a dot before it, open by its end, whole after it.</summary>
    public static RayStroke[] Flower(int count, RayBloom bloom, double p)
    {
        p = Math.Clamp(p, 0, 1);
        var growth = bloom == RayBloom.Bud ? Smooth(p) : Smooth(p / .18);
        var rays = new RayStroke[Total(count)];
        for (var i = 0; i <= count; i++)
        {
            var tail = i == count;
            var a = TailAngle + Math.Tau * i / count;
            var step = Smooth(p * (count + 1) - i);
            var inner = tail ? 1.15 : 1 - (.28 + .24 * Crest(a));
            var outer = tail ? 1.29 : 1;
            var width = tail ? .21 : .15;
            rays[i] = bloom == RayBloom.Ray
                ? Radial(a, inner, Mix(inner, outer, step), width) with { Opacity = step }
                : Radial(a, growth * inner, growth * outer, width * Mix(.35, 1, growth)) with
                {
                    Opacity = bloom == RayBloom.Bud ? Smooth(p / .18) : growth,
                    Fill = bloom == RayBloom.Paint ? step : 1,
                };
        }
        return rays;
    }

    /// <summary>A ray on its way: straight from place to place, turning the short way.</summary>
    public static RayStroke Blend(RayStroke from, RayStroke to, double p)
    {
        if (p <= 0) return from;
        if (p >= 1) return to;
        return new RayStroke(Mix(from.X, to.X, p), Mix(from.Y, to.Y, p), from.Angle + Turn(from.Angle, to.Angle) * p,
            Mix(from.Half, to.Half, p), Mix(from.Width, to.Width, p), Mix(from.Opacity, to.Opacity, p), Mix(from.Fill, to.Fill, p));
    }

    /// <summary>A stroke has no head, so it never needs to turn more than a quarter.</summary>
    public static double Turn(double from, double to)
    {
        var turn = (to - from + Math.PI / 2) % Math.PI;
        if (turn < 0) turn += Math.PI;
        return turn - Math.PI / 2;
    }

    /// <summary>When a ray leaves in a change of shape: one by one from the tail, as in design/guide.md.</summary>
    public static double Delay(int count, int i) => i >= count ? 0 : .3 * Place(count, i);

    public static double Crest(double a) => Math.Pow(.5 + .5 * Math.Cos(3 * a), 1.3);
    public static double Mix(double a, double b, double p) => a + (b - a) * p;

    public static double Smooth(double x)
    {
        var p = Math.Clamp(x, 0, 1);
        return p * p * (3 - 2 * p);
    }

    private static double LogoAngle(double u) => TailAngle + Math.Tau * (u - .5 / LogoBars);

    // Widths from the mock-up: 24, 48 and 72 rays; more rays are thinner still.
    private static double Thin(int count) => count switch
    {
        <= 24 => .10,
        <= 48 => Mix(.10, .062, (count - 24) / 24.0),
        <= 72 => Mix(.062, .040, (count - 48) / 24.0),
        _ => .040 * 72 / count,
    };

    private static RayStroke Radial(double a, double inner, double outer, double width)
    {
        var middle = (inner + outer) / 2;
        return new RayStroke(Math.Sin(a) * middle, -Math.Cos(a) * middle, a - Math.PI / 2, (outer - inner) / 2, width);
    }

    private static int[] Order(RayStroke[] rays) => Enumerable.Range(0, rays.Length)
        .OrderBy(i => Math.Round(rays[i].X, 9)).ThenBy(i => rays[i].Y).ToArray();

    // More rays than strokes: each stroke is cut into pieces along itself, the longer ones into more.
    private static RayStroke[] Spread(RayStroke[] template, int total)
    {
        if (total <= template.Length) return template[..total];
        var lengths = template.Select(s => 2 * s.Half).ToArray();
        var sum = lengths.Sum();
        var pieces = lengths.Select(length => Math.Max(1, (int)Math.Floor(length / sum * total))).ToArray();
        // Largest remainders take what is left; too many pieces come off the longest strokes.
        var byRest = Enumerable.Range(0, template.Length).OrderByDescending(k => lengths[k] / sum * total - pieces[k]).ToArray();
        for (var n = 0; pieces.Sum() < total; n++) pieces[byRest[n % byRest.Length]]++;
        while (pieces.Sum() > total) pieces[Array.IndexOf(pieces, pieces.Max())]--;
        var result = new List<RayStroke>(total);
        for (var k = 0; k < template.Length; k++)
        {
            var s = template[k];
            var n = pieces[k];
            var (dx, dy) = (Math.Cos(s.Angle), Math.Sin(s.Angle));
            for (var j = 0; j < n; j++)
            {
                var shift = s.Half * (-1 + (2 * j + 1.0) / n);
                // Round ends of the pieces overlap, so the stroke still reads as one.
                result.Add(s with { X = s.X + dx * shift, Y = s.Y + dy * shift, Half = s.Half / n });
            }
        }
        return result.ToArray();
    }

    private static RayStroke InBox(double x, double y, double a, double h, double width) =>
        new((x - Box) / BoxRadius, (y - Box) / BoxRadius, a, h / BoxRadius, width / BoxRadius);

    private static RayStroke Upright(double x, double h, double width) => InBox(x, Box, Math.PI / 2, h, width);

    // Packed side by side across a curve, the rays read as one solid handset.
    private static RayStroke[] Phone()
    {
        double[][] points = [[5, 5], [5.4, 12.6], [11.4, 18.6], [19, 19]];
        return Enumerable.Range(0, IconRays).Select(i =>
        {
            var t = i / (IconRays - 1.0);
            var q = 1 - t;
            double[] w = [q * q * q, 3 * q * q * t, 3 * q * t * t, t * t * t], d = [3 * q * q, 6 * q * t, 3 * t * t];
            double At(int k) => w.Select((v, j) => v * points[j][k]).Sum();
            double Go(int k) => d.Select((v, j) => v * (points[j + 1][k] - points[j][k])).Sum();
            var a = Math.Atan2(Go(1), Go(0)) - Math.PI / 2;
            var end = Smooth((Math.Abs(t - .5) - .24) / .12);
            var shift = Mix(0, 1.1, end);
            return InBox(At(0) + Math.Cos(a) * shift, At(1) + Math.Sin(a) * shift, a, Mix(.7, 2.1, end), 2.1);
        }).ToArray();
    }

    private static RayStroke[] Camera() => Enumerable.Range(0, IconRays)
        .Select(i => i < 8 ? Upright(3 + 1.62 * i, 4.6, 1.95) : Upright(17.2 + 1.2 * (i - 8), .7 + .95 * (i - 8), 1.35)).ToArray();

    private static RayStroke[] Speaker()
    {
        double[] waveX = [14.8, 18.2, 21.6], waveH = [2.6, 5.4, 3];
        return Enumerable.Range(0, IconRays).Select(i => i switch
        {
            < 3 => Upright(2.6 + 1.3 * i, 1.9, 1.5),
            < 7 => Upright(6.5 + 1.3 * (i - 3), 2.6 + 1.45 * (i - 3), 1.5),
            _ => Upright(waveX[(i - 7) / 2], waveH[(i - 7) / 2], 1.9),
        }).ToArray();
    }

    // Several recordings in one ring, with room for their number in the middle.
    private static RayStroke[] Project(int total, int parts)
    {
        parts = Math.Clamp(parts, 2, Math.Max(2, total / 2));
        var size = (int)Math.Ceiling((double)total / parts);
        var step = .704 / Math.Max(1, size - 1);
        var width = Math.Min(.2, 2.6 / total);
        return Enumerable.Range(0, total).Select(i =>
        {
            var group = i * parts / total;
            var j = i - (int)Math.Ceiling((double)group * total / parts);
            var u = (group + .17 + step * j) / parts;
            var ray = Radial(Math.Tau * u, .5, 1, width);
            const double scale = 9.4 / BoxRadius;
            return ray with { X = ray.X * scale, Y = ray.Y * scale, Half = ray.Half * scale, Width = ray.Width * scale };
        }).ToArray();
    }
}
