using HandySteno.Motion;

namespace HandySteno.Overlay;

/// <summary>Shape math for a ring that lost its sound: every ray shrinks to a dot and dims, the tail stays.</summary>
internal static class SilenceDots
{
    public static readonly double Seconds = MotionTimings.Seconds("dots");
    public const double DotOpacity = 0.45;

    /// <summary>Progress towards the dots (1) or back to the ring (0), eased, starting from where it was.</summary>
    public static double Progress(double from, bool lost, double seconds)
    {
        var to = lost ? 1.0 : 0.0;
        return from + (to - from) * MicShape.Ease(seconds / Seconds);
    }

    /// <summary>Half length of a ray: its own at 0, a dot of the ray's width at 1.</summary>
    public static double Half(double half, double dotHalf, double progress) =>
        half + (dotHalf - half) * Math.Clamp(progress, 0, 1);

    /// <summary>Opacity multiplier: full in the ring, dim in a dot.</summary>
    public static double Opacity(double progress) => 1 - (1 - DotOpacity) * Math.Clamp(progress, 0, 1);
}
