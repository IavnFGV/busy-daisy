namespace HandySteno.Motion;

/// <summary>Rules of the grass, the same for the scale and for both kinds of zoom. FU-9 of the motion model.</summary>
public static class GrassPlan
{
    /// <summary>The played grass is mown to this height; its tops stay pale, so the loudness can still be read.</summary>
    public const double Stubble = 4;
    public const double PaleTop = .3;
    private const double Room = 1.6;
    /// <summary>The tops fade over this distance behind the played place.</summary>
    public const double Edge = 8;
    private const double Shades = 4;

    /// <summary>
    /// How many blades grow in the place of one blade of the scale, stretched to this width. Powers of three:
    /// the blade of the scale stays in the middle and the ones added before keep their places while the zoom grows.
    /// </summary>
    public static int Split(double width)
    {
        int count = 1;
        while (count < 729 && width / (count * 3) >= Room) count *= 3;
        return count;
    }

    /// <summary>Where the fisheye squeezes the scale, blades would lie on top of each other: only some of them are drawn, always the same ones.</summary>
    public static bool Shown(int bar, double width)
    {
        int step = 1;
        while (step < 729 && width * step < 1) step *= 3;
        return bar % step == step / 2;
    }

    /// <summary>How much of the top is seen, by the distance the played place has gone past the blade. In steps: every shade is a brush.</summary>
    public static double Top(double past) =>
        past <= 0 ? 1 : 1 - (1 - PaleTop) * Math.Min(1, Math.Ceiling(past / Edge * Shades) / Shades);
}
