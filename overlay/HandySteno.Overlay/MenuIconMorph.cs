namespace HandySteno.Overlay;

/// <summary>
/// A menu icon turning into the sign and back, as in design/ray-icons.js. Body rays are paired by their
/// share of the figure, so 48 and 24 rays meet; the tail stays the last stroke and never fades.
/// </summary>
internal static class MenuIconMorph
{
    // The mock-up hops the tail by .12 of a box where the ring has a radius of .69.
    private const double Hop = .12 / .69;

    public static RayStroke[] Frame(RayStroke[] from, RayStroke[] to, double t)
    {
        var e = Ease(Math.Clamp(t, 0, 1));
        int fa = from.Length - 1, fb = to.Length - 1, body = Math.Max(fa, fb);
        var frame = new RayStroke[body + 1];
        for (var i = 0; i < body; i++)
            frame[i] = RaySignShape.Blend(from[i * fa / body], to[i * fb / body], e);
        var tail = RaySignShape.Blend(from[^1], to[^1], e);
        // The tail jumps outward on its way, so the eye follows it from part to part.
        var hop = Math.Sin(Math.PI * e) * Hop;
        frame[body] = tail with
        {
            X = tail.X + Math.Sin(RaySignShape.TailAngle) * hop,
            Y = tail.Y - Math.Cos(RaySignShape.TailAngle) * hop,
        };
        return frame;
    }

    public static double Ease(double t) => t < .5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
}
