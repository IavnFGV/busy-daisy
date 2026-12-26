using HandySteno.Motion;
using System.Numerics;

namespace HandySteno.Overlay;

/// <summary>
/// A crossed out microphone built from the rays of the ring. The same numbers as in design/mic.html:
/// distances are in radiuses of the ring, the center is zero.
/// </summary>
internal sealed record MicShape(Vector2 Center, double Angle, double Half, bool Cut)
{
    public static readonly double Seconds = MotionTimings.Seconds("mic");
    private const double TailPlace = 15.0 / 24, Order = 0.35, Flight = 0.55;

    public static readonly MicShape[] Large = Build(48), Small = Build(24);

    /// <summary>How far one ray has gone, from 0 in the ring to 1 in the microphone. They leave in turn, the tail first.</summary>
    public static double Share(int ray, int count, double seconds, bool muted)
    {
        var order = ((double)ray / count - TailPlace + 1) % 1;
        var gone = Ease((seconds - order * Order) / Flight);
        return muted ? gone : 1 - gone;
    }

    public static double Ease(double part)
    {
        part = Math.Clamp(part, 0, 1);
        return part < 0.5 ? 4 * part * part * part : 1 - Math.Pow(2 - 2 * part, 3) / 2;
    }

    /// <summary>The stroke on its way from a ray, given by its direction, middle and half length.</summary>
    public (Vector2 Start, Vector2 End) From(Vector2 direction, double middle, double half, double share)
    {
        var begin = Math.Atan2(direction.Y, direction.X);
        var turn = Math.IEEERemainder(Angle - begin, Math.PI); // A stroke has no front, so half a turn is enough.
        var place = direction * (float)(middle * (1 - share)) + Center * (float)share;
        var arc = Math.Sin(Math.PI * share) * 0.16;
        place = At(place.X - place.Y * arc, place.Y + place.X * arc);
        var angle = begin + turn * share;
        var reach = At(Math.Cos(angle), Math.Sin(angle)) * (float)(half * (1 - share) + Half * share);
        return (place - reach, place + reach);
    }

    private static MicShape[] Build(int count)
    {
        const double width = 0.27, height = 0.52, top = -0.3, holder = 0.5;
        const double side = 2 * (height - width), arc = Math.PI * width;
        var slash = count / 4;
        var rest = count - slash;
        var body = (int)Math.Round(rest * 0.5);
        var under = (int)Math.Round(rest * 0.31);
        var stem = Math.Max(1, (int)Math.Round(rest * 0.08));
        return Along(body, 2 * side + 2 * arc, Capsule)
            .Concat(Along(under, Math.PI * holder, s => At(-holder * Math.Cos(s / holder), -0.12 + holder * Math.Sin(s / holder))))
            .Concat(Along(stem, 0.28, s => At(0, 0.44 + s)))
            .Concat(Along(rest - body - under - stem, 0.56, s => At(s - 0.28, 0.78)))
            .Concat(Along(slash, 2.1, s => At(-0.742 + s * 0.7071, -0.742 + s * 0.7071), cut: true))
            // Each ray takes the place nearest by angle, so the ways hardly cross.
            .OrderBy(stroke => (Math.Atan2(stroke.Center.X, -stroke.Center.Y) + 2 * Math.PI) % (2 * Math.PI))
            .ToArray();

        static Vector2 Capsule(double s)
        {
            s %= 2 * side + 2 * arc;
            if (s < side) return At(width, top - side / 2 + s);
            s -= side;
            if (s < arc) return At(width * Math.Cos(s / width), top + side / 2 + width * Math.Sin(s / width));
            s -= arc;
            if (s < side) return At(-width, top + side / 2 - s);
            var angle = Math.PI + (s - side) / width;
            return At(width * Math.Cos(angle), top - side / 2 + width * Math.Sin(angle));
        }
    }

    private static Vector2 At(double x, double y) => new((float)x, (float)y);

    private static IEnumerable<MicShape> Along(int count, double length, Func<double, Vector2> at, bool cut = false) =>
        Enumerable.Range(0, count).Select(i =>
        {
            var place = (i + 0.5) / count * length;
            var ahead = at(place + 0.01) - at(place - 0.01);
            return new MicShape(at(place), Math.Atan2(ahead.Y, ahead.X), length / count * 0.31, cut);
        });
}
