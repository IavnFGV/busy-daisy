using HandySteno.Client;

namespace HandySteno.Overlay;

internal sealed class GardenModel
{
    internal const int Count = WorkJob.LoudnessLength;
    private readonly double?[] peaks = new double?[Count];
    private readonly List<WorkSpeakerPiece> pieces = [];
    public IReadOnlyList<WorkSpeakerPiece> Pieces => pieces;
    public double Duration { get; private set; }
    public double At { get; private set; }
    public double Position { get; private set; }
    public int Received { get; private set; }
    public bool Finished { get; private set; }
    public double Limit => Math.Min(At, Duration * Received / Count);

    public void AddLoudness(int from, IReadOnlyList<double> values)
    {
        for (int i = 0; i < values.Count; i++)
        {
            int index = from + i;
            if (index >= 0 && index < Count)
                peaks[index] = double.IsFinite(values[i]) ? Math.Clamp(values[i], 0, 1) : 0;
        }
        while (Received < Count && peaks[Received].HasValue) Received++;
    }

    public void SetPlow(double at, double duration)
    {
        Duration = Math.Max(0, duration);
        At = Math.Clamp(at, 0, Duration);
        Position = Math.Min(Position, Limit);
    }

    public bool Advance(double seconds, bool animate)
    {
        var distance = Limit - Position;
        Position = !animate || distance < Duration / 2000
            ? Limit : Math.Min(Limit, Position + Math.Max(Duration * .25, distance * 3) * seconds);
        return Position < Limit;
    }

    public double Peak(int index) => peaks[Math.Clamp(index, 0, Count - 1)] ?? 0;

    public double Depth(int index)
    {
        double sum = 0, weight = 0;
        for (int i = Math.Max(0, index - 4); i <= Math.Min(Received - 1, index + 4); i++)
        {
            int w = 5 - Math.Abs(i - index);
            sum += Peak(i) * w;
            weight += w;
        }
        return weight == 0 ? 0 : 12 * sum / weight;
    }

    public double SilenceAt(double position)
    {
        if (Duration <= 0 || Received == 0) return 0;
        int i = Math.Min(Received - 1, (int)(position / Duration * Count));
        while (i >= 0 && Peak(i) < .03) i--;
        return Math.Max(0, position - (i + 1) * Duration / Count);
    }

    public int DriverPose => SilenceAt(Position) switch { > 20 => 2, > 5 => 1, _ => 0 };

    private static bool Same(WorkSpeakerPiece a, WorkSpeakerPiece b) =>
        a.StartS == b.StartS && a.EndS == b.EndS && a.Speaker == b.Speaker && a.Sign == b.Sign &&
        (a.Speakers ?? []).SequenceEqual(b.Speakers ?? []);

    public void AddSpeakers(IReadOnlyList<WorkSpeakerPiece> added)
    {
        foreach (var piece in added)
            if (!pieces.Any(old => Same(old, piece))) pieces.Add(piece);
        pieces.Sort((a, b) => a.StartS.CompareTo(b.StartS));
    }

    public IReadOnlyList<WorkSpeakerPiece> Revise(IReadOnlyList<WorkSpeakerPiece> final)
    {
        var changed = new List<WorkSpeakerPiece>();
        var next = new List<WorkSpeakerPiece>();
        foreach (var piece in final.OrderBy(p => p.StartS))
        {
            var old = pieces.FirstOrDefault(p => Same(p, piece));
            next.Add(old ?? piece);
            if (old == null) changed.Add(piece);
        }
        pieces.Clear();
        pieces.AddRange(next);
        return changed;
    }

    public void Finish() => Finished = true;
}
