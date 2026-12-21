namespace HandySteno.Client;

/// <summary>Rough time left for the background work over a recording.</summary>
public sealed class WorkEta
{
    private const double WindowS = 20;
    private const double LeastHistoryS = 3;
    private static readonly string[] Ordered = ["loudness", "text", "speakers"];

    private sealed record Point(double NowS, string State, double? AtS, double? DurationS);

    private readonly Dictionary<string, List<Point>> _history = new(StringComparer.Ordinal);

    public void Add(string job, string state, double? atS, double? durationS, double nowS)
    {
        if (!_history.TryGetValue(job, out var points))
            _history[job] = points = [];
        if (points.Count > 0)
        {
            var last = points[^1];
            var restarted = last.State is "done" or "skipped" or "failed" && state is not ("done" or "skipped" or "failed");
            var rewound = last.AtS is { } was && atS is { } now && now < was;
            if (restarted || rewound) points.Clear();
        }
        points.Add(new Point(nowS, state, atS, durationS));
        var since = nowS - WindowS;
        points.RemoveAll(point => point.NowS < since);
    }

    public double? Left(string job)
    {
        if (!_history.TryGetValue(job, out var points) || points.Count == 0) return null;
        var last = points[^1];
        if (last.State is "done" or "skipped" or "failed") return 0;
        if (last.State != "working" || last.DurationS is not { } duration || last.AtS is not { } at) return null;
        var timed = points.Where(point => point.State == "working" && point.AtS != null).ToList();
        if (timed.Count < 2) return null;
        var first = timed[0];
        var span = last.NowS - first.NowS;
        if (span < LeastHistoryS) return null;
        var speed = (at - first.AtS!.Value) / span;
        if (speed <= 0) return null;
        var left = (duration - at) / speed;
        return left < 0 ? 0 : left;
    }

    public double? Total()
    {
        var allDone = true;
        double? max = null;
        for (var i = 0; i < Ordered.Length; i++)
        {
            var job = Ordered[i];
            if (!_history.TryGetValue(job, out var points) || points.Count == 0)
            {
                allDone = false;
                if (WaitingBehind(i)) return null;
                continue;
            }
            var state = points[^1].State;
            if (state is "done" or "skipped" or "failed") continue;
            allDone = false;
            if (state == "queued")
            {
                if (WaitingBehind(i)) return null;
                continue;
            }
            if (Left(job) is not { } left) return null;
            if (max is null || left > max) max = left;
        }
        return allDone ? 0 : max;
    }

    public void Reset() => _history.Clear();

    private bool WaitingBehind(int index)
    {
        for (var i = index + 1; i < Ordered.Length; i++)
            if (_history.TryGetValue(Ordered[i], out var points) && points.Count > 0 && points[^1].State == "queued")
                return true;
        return false;
    }
}
