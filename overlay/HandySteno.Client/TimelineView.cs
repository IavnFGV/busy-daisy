namespace HandySteno.Client;

/// <summary>Which part of a long recording the scale shows (#149). Seconds, no window.</summary>
public sealed class TimelineView
{
    /// <summary>Shorter recordings fit the window as they are.</summary>
    public const double LongEnough = 3600;
    private const double Closest = 16, Shortest = 300;

    public double Duration { get; private set; }
    public double From { get; private set; }
    public double Length { get; private set; }
    public double To => From + Length;
    public bool Offered => Duration >= LongEnough;
    public bool Whole => Length >= Duration;
    public double Scale => Length > 0 ? Duration / Length : 1;
    private double Least => Math.Max(Shortest, Duration / Closest);

    /// <summary>Another recording is shown whole.</summary>
    public void Use(double duration) => (Duration, From, Length) = (Math.Max(0, duration), 0, Math.Max(0, duration));

    public void ShowWhole() => (From, Length) = (0, Duration);

    public void Show(double from, double to)
    {
        if (!Offered) return;
        if (to < from) (from, to) = (to, from);
        double length = Math.Clamp(to - from, Least, Duration);
        // A piece that is too short grows to both sides.
        (From, Length) = (Math.Clamp((from + to - length) / 2, 0, Duration - length), length);
    }

    /// <summary>One edge moves, the other stays.</summary>
    public void Stretch(bool start, double time)
    {
        if (!Offered) return;
        double to = To;
        if (start) { From = Math.Clamp(time, 0, to - Least); Length = to - From; }
        else Length = Math.Clamp(time, From + Least, Duration) - From;
    }

    public void MoveTo(double from) => From = Math.Clamp(from, 0, Duration - Length);

    /// <summary>The moment under the pointer stays under it.</summary>
    public void Zoom(double time, double factor)
    {
        if (!Offered || Length <= 0) return;
        double length = Math.Clamp(Length * factor, Least, Duration), place = Math.Clamp((time - From) / Length, 0, 1);
        (From, Length) = (Math.Clamp(time - place * length, 0, Duration - length), length);
    }

    /// <summary>The played place takes the view with it, unless the person has already looked away from it.</summary>
    public bool Follow(double before, double now)
    {
        if (Whole || now >= From && now <= To) return false;
        bool jumped = Math.Abs(now - before) > 3, left = before >= From && before <= To;
        if (!jumped && !left) return false;
        MoveTo(now - Length * (jumped ? .5 : .1));
        return true;
    }

    public bool Reveal(double time)
    {
        if (time >= From && time <= To) return false;
        MoveTo(time - Length / 2);
        return true;
    }
}
