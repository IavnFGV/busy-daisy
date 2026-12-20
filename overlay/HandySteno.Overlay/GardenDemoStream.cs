using HandySteno.Client;

namespace HandySteno.Overlay;

internal enum GardenDemoAction { Queue, Loudness, Plow, Speakers, Revise, Finish, Stop, NoSpeech }

internal sealed record GardenDemoEvent(double Time, string Call, GardenDemoAction Action,
    int Number = 0, double At = 0, double Duration = 0, double[]? Values = null,
    WorkSpeakerPiece[]? Pieces = null, string? State = null, string? Reason = null);

internal sealed class GardenDemoStream
{
    internal const string Dense = "20000000-lekcia";
    internal const string Silence = "20000000-tishina", Busy = "20000000-zanyato";
    private static readonly (string Id, int Duration, bool Speakers, int Steps)[] Calls =
    [
        (Dense, 1980, true, 10),
        ("20000000-planerka", 1500, true, 10),
        ("20000000-zametka", 240, false, 5),
        ("20000000-staroe", 3960, false, 0),
        (Silence, 60, false, 10),
        (Busy, 120, true, 10),
    ];

    public IReadOnlyList<GardenDemoEvent> Events { get; }
    public double End => Events[^1].Time;
    public bool Contains(string? call) => Calls.Any(c => c.Id == call);

    public GardenDemoStream()
    {
        var events = new List<GardenDemoEvent>();
        double time = 0;
        for (int index = 0; index < Calls.Length; index++)
        {
            var (id, duration, voices, steps) = Calls[index];
            // Queue positions refer to the current job, even when nobody has opened its player.
            for (int next = index + 1; next < Calls.Length; next++)
                events.Add(new(time, Calls[next].Id, GardenDemoAction.Queue, next - index));
            if (steps == 0)
            {
                events.Add(new(time, id, GardenDemoAction.Stop, State: "skipped", Reason: "offline"));
                continue;
            }
            events.Add(new(time, id, GardenDemoAction.Queue));
            var pieces = new List<WorkSpeakerPiece>();
            for (int step = 0; step < steps; step++)
            {
                if (id == Busy && step == 5)
                {
                    events.Add(new(time, id, GardenDemoAction.Stop, State: "skipped", Reason: "busy"));
                    time += 3;
                    events.Add(new(time, id, GardenDemoAction.Queue));
                }
                time += .25;
                double at = duration * (step + 1) / 10.0;
                int from = step * 100;
                var peaks = Enumerable.Range(from, 100).Select(i => id == Silence ? 0 :
                    Math.Round(.1 + .7 * Math.Abs(Math.Sin(i * .17) * Math.Cos(i * .031)), 5)).ToArray();
                events.Add(new(time, id, GardenDemoAction.Loudness, from, Values: peaks));
                events.Add(new(time, id, GardenDemoAction.Plow, At: at, Duration: duration));
                if (!voices) continue;
                double start = id == Dense && step < 5 ? step * 4 : duration * step / 10.0;
                if (id == Dense && step < 4) at = start + 4;
                var piece = (step % 5) switch
                {
                    0 => new WorkSpeakerPiece(start, at, 1, null, WorkSigns.Sure),
                    1 => new WorkSpeakerPiece(start, at, 2, null, WorkSigns.Weak),
                    2 => new WorkSpeakerPiece(start, at, null, null, WorkSigns.Unknown),
                    3 => new WorkSpeakerPiece(start, at, null, [1, 2], WorkSigns.Overlap),
                    _ => new WorkSpeakerPiece(start, at, 0, null, WorkSigns.Manual),
                };
                pieces.Add(piece);
                events.Add(new(time, id, GardenDemoAction.Speakers, Pieces: [piece]));
            }
            if (steps < 10)
            {
                events.Add(new(time, id, GardenDemoAction.Stop, State: "failed", Reason: "error"));
                continue;
            }
            if (voices)
            {
                pieces[0] = pieces[0] with { Sign = WorkSigns.Weak };
                pieces[1] = pieces[1] with { Speaker = 1 };
                events.Add(new(time, id, GardenDemoAction.Revise, Pieces: pieces.ToArray()));
            }
            if (id == Silence) events.Add(new(time, id, GardenDemoAction.NoSpeech, Reason: "silence"));
            events.Add(new(time, id, GardenDemoAction.Finish, Duration: duration));
        }
        Events = events;
    }
}
