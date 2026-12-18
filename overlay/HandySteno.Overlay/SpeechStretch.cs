namespace HandySteno.Overlay;

/// <summary>
/// Faster speech at the same pitch, for the program's own player. WSOLA: pieces of 30 ms are taken further apart
/// than they are laid down, each one shifted a little to where it matches the last best, and blended with a Hann window.
/// </summary>
internal sealed class SpeechStretch(double speed)
{
    private const int Hop = 240, Frame = 2 * Hop, Search = 120;
    private static readonly float[] Window = Enumerable.Range(0, Frame)
        .Select(i => (float)(.5 - .5 * Math.Cos(2 * Math.PI * i / Frame))).ToArray();
    private readonly List<float> input = [];
    private readonly float[] tail = new float[Hop];
    private long origin, frames, previous = -1;

    public double Speed { get; } = speed;

    public void Add(ReadOnlySpan<short> samples)
    {
        foreach (var sample in samples) input.Add(sample);
    }

    /// <summary>Lays down as much as the input allows, Hop samples at a time. Returns how many were written.</summary>
    public int Take(Span<short> output)
    {
        var written = 0;
        while (output.Length - written >= Hop)
        {
            var goal = (long)Math.Round(frames * Hop * Speed);
            // The natural continuation of the previous piece, and room to look around the goal.
            var need = Math.Max(goal + Search + Frame, previous < 0 ? 0 : previous + Hop + Frame);
            if (need > origin + input.Count) break;
            var start = previous < 0 ? goal : Best(goal, previous + Hop);
            for (var i = 0; i < Hop; i++)
            {
                var value = tail[i] + Window[i] * At(start + i);
                output[written + i] = (short)Math.Clamp(Math.Round(value), short.MinValue, short.MaxValue);
                tail[i] = Window[Hop + i] * At(start + Hop + i);
            }
            written += Hop;
            previous = start;
            frames++;
            Forget(Math.Min(goal + (long)(Hop * Speed), previous + Hop) - Search);
        }
        return written;
    }

    private float At(long index) => input[(int)(index - origin)];

    /// <summary>Where near the goal the piece most resembles what would have followed the last one.</summary>
    private long Best(long goal, long follows)
    {
        var (best, score) = (goal, double.NegativeInfinity);
        for (var shift = -Search; shift <= Search; shift += 2)
        {
            var at = goal + shift;
            if (at < origin) continue;
            var sum = 0.0;
            for (var i = 0; i < Hop; i += 2) sum += At(at + i) * At(follows + i);
            if (sum > score) (best, score) = (at, sum);
        }
        return best;
    }

    private void Forget(long before)
    {
        var count = (int)Math.Clamp(before - origin, 0, input.Count);
        input.RemoveRange(0, count);
        origin += count;
    }
}
