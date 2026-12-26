using HandySteno.Motion;

namespace HandySteno.Overlay;

/// <summary>
/// Two people of rays hand a daisy over, as in a dance (danceIcon of design/player-buttons.html): one leans in and gives it
/// from hand to hand, then the other gives it back. Coordinates are in a box from -1 to 1; the tail of the sign is the handle.
/// </summary>
internal static class DanceShape
{
    /// <summary>There and back again.</summary>
    public static readonly double Seconds = MotionTimings.Seconds("dance");
    private const int Petals = 8, Body = 36;
    private const double Width = .088, Pause = .025, Ground = .93;
    public const int Count = Petals + Body + 1;

    internal readonly record struct Point(double X, double Y);
    private sealed record Line(int Rays, params Point[] Points);

    /// <summary>Which rays are the friend; the rest are the gardener with the daisy.</summary>
    public static bool Friend(int ray) => ray >= Petals + Body / 2 && ray < Petals + Body;

    /// <summary>The petals, both people, the handle last. The left one is the gardener.</summary>
    /// <param name="think">The friend, left alone, holds his chin.</param>
    public static RayStroke[] Frame(double time, bool think = false)
    {
        var t = (time % Seconds + Seconds) % Seconds;
        var half = Seconds / 2;
        var tt = t % half;
        var giver = t < half ? -1 : 1;
        double Step(double a, double b) => RaySignShape.Smooth((tt - a) / (b - a));
        var middle = new Point(0, .2);
        var hands = new Point[2];
        var lines = new List<Line>();
        foreach (var s in new[] { -1, 1 })
        {
            var gives = s == giver;
            var dir = -s;
            var x = s * .64;
            Point keep = new(s * .2, -.04), free = new(s * .36, .2);
            var reach = gives ? Step(.3, .95) : Step(.5, 1);
            var back = gives ? Step(1.15, 1.8) : Step(1.2, 1.9);
            var go = reach * (1 - back);
            var hand = back > 0 ? Mix(middle, gives ? free : keep, back) : Mix(gives ? keep : free, middle, reach);
            hands[s < 0 ? 0 : 1] = hand;
            var proud = gives ? 0 : Math.Sin(Math.PI * Math.Clamp((tt - 1.35) / .75, 0, 1));
            var beat = t * Math.Tau / (Seconds / 4);
            var sway = Math.Sin(beat + (s > 0 ? Math.PI : 0)) * .05;
            var dip = (1 - Math.Cos(beat)) * .025 + .05 * go;
            var lean = (gives ? .62 : .4) * go - .22 * proud + sway * .8;
            var hip = new Point(x + s * .13 * go + sway, .32 + dip);
            var neck = new Point(hip.X + dir * Math.Sin(lean) * .54, hip.Y - Math.Cos(lean) * .54);
            var head = new Point(neck.X + dir * Math.Sin(lean * 1.15) * .25, neck.Y - Math.Cos(lean * .8) * .25);
            var belly = new Point((hip.X + neck.X) / 2 - dir * (.09 * go - .07 * proud), (hip.Y + neck.Y) / 2);
            var shoulder = Mix(neck, hip, .12);
            double front = x + dir * (.13 + .13 * go), rear = x - dir * (.13 + .05 * go);
            Point Knee(double foot, double bend) => new((hip.X + foot) / 2 + dir * (bend + .6 * dip), (hip.Y + Ground) / 2 - .02);
            var other = new Point(shoulder.X - dir * (.2 + .14 * go + .06 * proud), shoulder.Y + .36 - .34 * go - .22 * proud);
            var elbow = new Point((shoulder.X + hand.X) / 2 - dir * .02, (shoulder.Y + hand.Y) / 2 + .16 * (1 - go) + .03);
            if (s > 0 && think)
            {
                Point chin = new(head.X + dir * .13, head.Y + .2), prop = new(hip.X + dir * .2, hip.Y - .22);
                hand = chin;
                elbow = new(prop.X + dir * .06, prop.Y + .06);
                other = prop;
            }
            const double r = .17, k = r / 2.6;
            lines.Add(new(5, Enumerable.Range(0, 41).Select(i => Math.Tau * i / 40)
                .Select(a => new Point(head.X + r * Math.Cos(a), head.Y + r * Math.Sin(a))).ToArray()));
            lines.Add(new(2, Curve(new(head.X - 2.8 * k, head.Y - 1.5 * k), new(head.X, head.Y - 4.7 * k), new(head.X + 2.8 * k, head.Y - 1.5 * k))));
            lines.Add(new(1, new(head.X - dir * 2.8 * k, head.Y - 1.5 * k), new(head.X + dir * 4.5 * k, head.Y - 1.5 * k)));
            lines.Add(new(2, Curve(hip, belly, neck)));
            lines.Add(new(2, hip, Knee(front, .07), new(front, Ground)));
            lines.Add(new(2, hip, Knee(rear, .02), new(rear, Ground)));
            lines.Add(new(2, Curve(shoulder, elbow, hand)));
            lines.Add(new(2, Curve(shoulder, new(shoulder.X - dir * .17, shoulder.Y + .2), other)));
        }
        // Both hands hold the daisy at one place while it changes its owner: it never flies.
        var held = Mix(hands[giver < 0 ? 0 : 1], hands[giver < 0 ? 1 : 0], Step(1, 1.15));
        var tilt = held.X;
        var center = new Point(held.X + Math.Sin(tilt) * .27, held.Y - Math.Cos(tilt) * .27);
        var rays = new List<RayStroke>(Count);
        for (var i = 0; i < Petals; i++)
        {
            var a = Math.Tau * i / Petals + tilt;
            const double inner = .075, outer = .17;
            rays.Add(new(center.X + Math.Sin(a) * (inner + outer) / 2, center.Y - Math.Cos(a) * (inner + outer) / 2,
                a - Math.PI / 2, (outer - inner) / 2, Width * .9));
        }
        foreach (var line in lines) Cut(line.Rays, Width, rays, line.Points);
        rays.Add(Segment(held, new(center.X - Math.Sin(tilt) * .1, center.Y + Math.Cos(tilt) * .1), Width * 1.1));
        return [.. rays];
    }

    // A contour as a row of even rays with a small pause between them.
    internal static void Cut(int count, double width, List<RayStroke> rays, params Point[] line)
    {
        var places = new double[line.Length];
        for (var i = 1; i < places.Length; i++) places[i] = places[i - 1] + Far(line[i - 1], line[i]);
        Point At(double place)
        {
            var i = 1;
            while (i < places.Length - 1 && places[i] < place) i++;
            var step = places[i] - places[i - 1];
            return Mix(line[i - 1], line[i], step > 0 ? (place - places[i - 1]) / step : 0);
        }
        for (var j = 0; j < count; j++)
        {
            Point a = At(places[^1] * j / count), b = At(places[^1] * (j + 1) / count);
            var ray = Segment(a, b, width);
            rays.Add(ray with { Half = Math.Max(.004, ray.Half - (width + Pause) / 2) });
        }
    }

    private static RayStroke Segment(Point a, Point b, double width) =>
        new((a.X + b.X) / 2, (a.Y + b.Y) / 2, Math.Atan2(b.Y - a.Y, b.X - a.X), Far(a, b) / 2, width);

    private static Point[] Curve(Point a, Point c, Point b) => Enumerable.Range(0, 9).Select(i =>
    {
        double t = i / 8.0, u = 1 - t;
        return new Point(u * u * a.X + 2 * u * t * c.X + t * t * b.X, u * u * a.Y + 2 * u * t * c.Y + t * t * b.Y);
    }).ToArray();

    private static Point Mix(Point a, Point b, double p) => new(a.X + (b.X - a.X) * p, a.Y + (b.Y - a.Y) * p);
    private static double Far(Point a, Point b) => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
}
