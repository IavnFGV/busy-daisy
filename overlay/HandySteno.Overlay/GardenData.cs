using HandySteno.Client;

namespace HandySteno.Overlay;

internal sealed class GardenData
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
    public bool Started { get; private set; }
    public bool Failed { get; private set; }
    public bool Busy { get; private set; }
    public bool Resume { get; private set; }
    public double Limit => Math.Min(At, Duration * Received / Count);

    public void AddLoudness(int from, IReadOnlyList<double> values)
    {
        Started |= values.Count > 0;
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
        Started = true;
        Continue();
        Duration = Math.Max(0, duration);
        At = Finished ? Duration : Math.Clamp(at, 0, Duration);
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

    public static GardenData Ready(IReadOnlyList<double> loudness, IReadOnlyList<WorkSpeakerPiece> speakers, double duration)
    {
        var model = new GardenData();
        model.AddLoudness(0, loudness);
        model.AddSpeakers(speakers);
        model.SetPlow(duration, duration);
        model.Advance(0, false);
        model.Finish();
        return model;
    }

    public void Finish()
    {
        Finished = true;
        At = Duration;
    }

    public void Continue()
    {
        Resume |= Busy;
        Busy = false;
    }

    public void ClearResume() => Resume = false;

    public string Stop(string state, string? reason)
    {
        Busy = state == "skipped" && reason == "busy";
        Failed = state == "failed";
        return reason switch
        {
            "busy" => Speech.Of("Ждёт: идёт звонок", "Waiting: a call is going on"),
            "offline" => Speech.Of("Файл в облаке — откройте его, чтобы скачать", "The file is in the cloud: open it to download"),
            "missing" => Speech.Of("Исходного файла нет", "The original file is gone"),
            _ when Failed && Received < Count => Speech.Of("Громкость посчитать не удалось", "Could not measure the loudness"),
            _ when Failed => Speech.Of("Голоса разобрать не удалось", "Could not tell the voices apart"),
            _ => Speech.Of("Отложено", "Put off")
        };
    }

    public static double WaveRise(double wave, double fraction)
    {
        double p = Math.Clamp((wave * 1.2 - fraction) * 5, 0, 1);
        return p * p * (3 - 2 * p);
    }
}
