namespace HandySteno.Overlay;

/// <summary>
/// Keeps the picture with the sound by its speed alone: to put it on another place Windows needs up to a second.
/// Every change of speed stops the picture for about 0.1 s, so it catches up a little too far before the usual speed returns.
/// </summary>
internal sealed class PictureSync
{
    public const double Settle = .4, Allowed = .07, Fastest = 3;
    private double next, lead = .11;
    private bool measure;

    /// <summary>The picture goes faster or slower than the sound for now.</summary>
    public bool Catching { get; private set; }

    /// <summary>The picture has started or stands: it goes at the speed of the sound.</summary>
    public void Start(double now) => (next, Catching, measure) = (now + Settle, false, false);

    /// <summary>The sound has another speed. Returns the one for the picture: the stop is made up for at once.</summary>
    public double Change(double now, double speed)
    {
        (next, Catching, measure) = (now + Settle, true, false);
        return Faster(speed);
    }

    /// <param name="ahead">How far the picture is before the sound, in seconds of the recording; behind it is negative.</param>
    /// <returns>Another speed for the picture, or null to leave it.</returns>
    public double? Next(double now, double ahead, double speed)
    {
        if (now < next) return null;
        if (Catching)
        {
            if (slow ? ahead > lead * speed : ahead < lead * speed) return null;
            (next, Catching, measure) = (now + Settle, false, true);
            return speed;
        }
        // How long this picture really stops is learned from where it has come to.
        if (measure) lead = Math.Clamp(lead - ahead / speed, 0, .3);
        measure = false;
        if (Math.Abs(ahead) <= Allowed * speed) return null;
        slow = ahead > 0;
        (next, Catching) = (now + Settle / 2, true);
        return slow ? speed / 2 : Faster(speed);
    }

    private bool slow;

    private double Faster(double speed)
    {
        slow = false;
        return Math.Min(Fastest, speed * 1.5);
    }
}
