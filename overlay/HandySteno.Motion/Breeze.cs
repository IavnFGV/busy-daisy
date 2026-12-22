namespace HandySteno.Motion;

/// <summary>
/// Wind over the scale made by the pointer: the closer and the faster it moves, the stronger; without it the air settles.
/// The grass, the signs and both zooms ask the same wind.
/// </summary>
public sealed class Breeze
{
    private const double FullSpeed = 900; // Points a second of a quick hand.
    /// <summary>In radiuses. Farther from the hand a blade would move by less than 0.03 px, so nothing is drawn again there.</summary>
    public const double Edge = 2.6;
    private double lastX, lastY, movedAt = double.NegativeInfinity, steppedAt = double.NegativeInfinity;
    private double goal, level, direction, lean, time;

    public bool Blowing(double now) => now - movedAt < MotionTimings.Seconds("breeze");
    private double Target(double now) => Blowing(now) ? goal * Math.Pow(1 - (now - movedAt) / MotionTimings.Seconds("breeze"), 2) : 0;

    /// <param name="reach">1 over the scale, less on the way to it, 0 far from it.</param>
    public void Move(double x, double y, double reach, double now)
    {
        double dx = x - lastX, dy = y - lastY, distance = Math.Sqrt(dx * dx + dy * dy);
        // Windows repeats the last position when the picture under the pointer changes: that is not a movement.
        if (distance < .5) return;
        bool first = double.IsInfinity(movedAt);
        double speed = first ? 0 : distance / Math.Clamp(now - movedAt, .008, .1);
        (lastX, lastY) = (x, y);
        double power = Math.Clamp(reach, 0, 1) * Math.Pow(Math.Min(1, speed / FullSpeed), .5);
        goal = Math.Max(Target(now), power);
        if (Math.Abs(dx) > .5) direction = Math.Sign(dx);
        movedAt = goal > 0 ? now : first ? now - MotionTimings.Seconds("breeze") : movedAt;
    }

    /// <summary>A light wind that goes on while it is held, for the place that is being played; then it settles as usual.</summary>
    public void Hold(double power, double now)
    {
        (goal, direction, movedAt) = (power, 1, now);
    }

    /// <summary>One frame: the grass follows the hand with a small delay, so nothing jumps.</summary>
    public void Advance(double now)
    {
        double dt = Math.Clamp(now - steppedAt, 0, .05);
        steppedAt = time = now;
        if (!Blowing(now)) { level = lean = 0; return; }
        level += (Target(now) - level) * (1 - Math.Exp(-dt / .07));
        lean += (direction - lean) * (1 - Math.Exp(-dt / .15));
    }

    public void Calm()
    {
        goal = level = lean = 0;
        movedAt = double.NegativeInfinity;
    }

    /// <summary>How far to bend, -1 to 1: in the direction of the hand, with waves running along the grass.</summary>
    /// <param name="distance">From the pointer in the same picture.</param>
    public double At(double distance, double place, double radius)
    {
        if (level <= 0 || Math.Abs(distance) >= radius * Edge) return 0;
        double near = Math.Exp(-distance * distance / (radius * radius));
        double wave = .5 * lean + .4 * Math.Sin(time * Math.Tau * 1.9 - place * .045) + .1 * Math.Sin(time * 9 + place * 1.7);
        return level * near * wave;
    }
}
