namespace HandySteno.Client;

/// <summary>Which part of a long recording the scale shows (#149). Seconds, no window.</summary>
public sealed class TimelineView
{
    /// <summary>Shorter recordings fit the window as they are.</summary>
    public const double LongEnough = 3600;
    private const double Closest = 16, Shortest = 300;

    public double Duration { get; private set; }
    public double From { get; private set; }
    public double Length => To - From;
    public double To { get; private set; }
    public bool Offered => Duration >= LongEnough;
    public bool Whole => Length >= Duration;
    public double Scale => Length > 0 ? Duration / Length : 1;
    private double Least => Math.Max(Shortest, Duration / Closest);

    /// <summary>Another recording is shown whole.</summary>
    public void Use(double duration)
    {
        Duration = Math.Max(0, duration);
        ShowWhole();
    }

    public void ShowWhole() => (From, To) = (0, Duration);

    // Round outwards only when subtraction would make the interval too short.
    private double LatestStart(double to)
    {
        double from = to - Least;
        return to - from < Least ? Math.BitDecrement(from) : from;
    }

    private double EarliestEnd(double from)
    {
        double to = from + Least;
        return to - from < Least ? Math.BitIncrement(to) : to;
    }

    private void Place(double from, double length)
    {
        double last = Duration - length;
        From = Math.Clamp(from, 0, Math.Min(last, LatestStart(Duration)));
        To = from >= last ? Duration : Math.Clamp(From + length, EarliestEnd(From), Duration);
    }

    public void Show(double from, double to)
    {
        if (!Offered) return;
        if (to < from) (from, to) = (to, from);
        double length = Math.Clamp(to - from, Least, Duration);
        // A piece that is too short grows to both sides.
        Place((from + to - length) / 2, length);
    }

    /// <summary>One edge moves, the other stays.</summary>
    public void Stretch(bool start, double time)
    {
        if (!Offered) return;
        if (start) From = Math.Clamp(time, 0, LatestStart(To));
        else To = Math.Clamp(time, EarliestEnd(From), Duration);
    }

    public void MoveTo(double from)
    {
        if (Offered) Place(from, Length);
    }

    /// <summary>The moment under the pointer stays under it.</summary>
    public void Zoom(double time, double factor)
    {
        if (!Offered || Length <= 0) return;
        double length = Math.Clamp(Length * factor, Least, Duration), place = Math.Clamp((time - From) / Length, 0, 1);
        Place(time - place * length, length);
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
