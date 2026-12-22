namespace HandySteno.Overlay;

/// <summary>Which second of the recording sounds, when the speed has changed on the way. Written by the sound thread, read by the window.</summary>
internal sealed class PlayedPlace(double from, double speed)
{
    private readonly object gate = new();
    private readonly List<(long Sample, double At, double Speed)> parts = [(0, from, speed)];

    /// <summary>From this sample given to the device the speed is another one.</summary>
    public void Change(long sample, double value)
    {
        lock (gate) parts.Add((sample, Find(sample), value));
    }

    /// <param name="sample">How many samples the device has played.</param>
    public double At(long sample)
    {
        lock (gate) return Find(sample);
    }

    private double Find(long sample)
    {
        var part = parts[0];
        foreach (var next in parts) if (next.Sample <= sample) part = next;
        return part.At + (sample - part.Sample) * part.Speed / Soundtrack.Rate;
    }
}
