namespace HandySteno.Overlay;

/// <summary>Pending commands survive asynchronous opening, including seeking while paused.</summary>
internal sealed class MediaTransport
{
    public double Position { get; private set; }
    public double Speed { get; private set; } = 1;
    public bool Playing { get; set; }

    public void Seek(double position, double speed) => (Position, Speed) = (position, speed);

    /// <summary>The place is not touched: moving to it would interrupt the sound.</summary>
    public void SetSpeed(double speed) => Speed = speed;

    public void Prepare(double position, double speed, bool play)
    {
        Seek(position, speed);
        Playing = play;
    }
}
