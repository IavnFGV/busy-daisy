namespace HandySteno.Overlay;

/// <summary>
/// Faster speech at the same pitch, for the program's own player. WSOLA: pieces of 30 ms are taken further apart
/// than they are laid down, each one shifted a little to where it matches the last best, and blended with a Hann window.
/// At the usual speed each piece simply continues the last one, so the sound stays as it is. The speed may change on the way.
/// </summary>
/// <param name="channels">The sound comes and goes with channels in turn; all of them are shifted together.</param>
internal sealed class SpeechStretch(double speed, int rate = Soundtrack.Rate, int channels = 1)
{
    // 15 ms; places and lengths below are counted without channels.
    private readonly int hop = HopOf(rate), step = Math.Max(1, rate / 8000);
    private readonly float[] window = Enumerable.Range(0, 2 * HopOf(rate))
        .Select(i => (float)(.5 - .5 * Math.Cos(Math.PI * i / HopOf(rate)))).ToArray();
    private readonly List<float> input = [];
    private readonly float[] tail = new float[HopOf(rate) * channels];
    private long origin, frames, previous = -1;
    private double begin; // Where the present speed took over.

    /// <summary>Silence to add after the last sample, so that everything before it is laid down.</summary>
    public int Rest => (Search + Frame) * channels;

    /// <summary>The sound is laid down in pieces of this length.</summary>
    public static int HopOf(int rate) => rate * 15 / 1000;

    private int Frame => 2 * hop;
    private int Search => hop / 2;

    public double Speed { get; private set; } = speed;

    /// <summary>The next piece goes on from the same place, only faster or slower.</summary>
    public void Change(double value)
    {
        begin += frames * hop * Speed;
        (frames, Speed) = (0, value);
    }

    public void Add(ReadOnlySpan<short> samples)
    {
        foreach (var sample in samples) input.Add(sample);
    }

    /// <summary>Lays down as much as the input allows, a hop at a time. Returns how many samples were written.</summary>
    public int Take(Span<short> output)
    {
        var written = 0;
        while (output.Length - written >= hop * channels)
        {
            var goal = (long)Math.Round(begin + frames * hop * Speed);
            // The natural continuation of the previous piece, and room to look around the goal.
            var need = Math.Max(goal + Search + Frame, previous < 0 ? 0 : previous + hop + Frame);
            if (need > origin + input.Count / channels) break;
            var start = previous < 0 ? goal : Speed == 1 ? previous + hop : Best(goal, previous + hop);
            for (var i = 0; i < hop; i++)
                for (var channel = 0; channel < channels; channel++)
                {
                    var place = i * channels + channel;
                    var value = tail[place] + window[i] * At(start + i, channel);
                    output[written + place] = (short)Math.Clamp(Math.Round(value), short.MinValue, short.MaxValue);
                    tail[place] = window[hop + i] * At(start + hop + i, channel);
                }
            written += hop * channels;
            previous = start;
            frames++;
            Forget(Math.Min(goal + (long)(hop * Speed), previous + hop) - Search);
        }
        return written;
    }

    private float At(long index, int channel) => input[(int)(index - origin) * channels + channel];

    /// <summary>Where near the goal the piece most resembles what would have followed the last one.</summary>
    private long Best(long goal, long follows)
    {
        var (best, score) = (goal, double.NegativeInfinity);
        for (var shift = -Search; shift <= Search; shift += step)
        {
            var at = goal + shift;
            if (at < origin) continue;
            var sum = 0.0;
            for (var i = 0; i < hop; i += step)
                for (var channel = 0; channel < channels; channel++) sum += At(at + i, channel) * At(follows + i, channel);
            if (sum > score) (best, score) = (at, sum);
        }
        return best;
    }

    private void Forget(long before)
    {
        var count = (int)Math.Clamp(before - origin, 0, input.Count / channels);
        input.RemoveRange(0, count * channels);
        origin += count;
    }
}
