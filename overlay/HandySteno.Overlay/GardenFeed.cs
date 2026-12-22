using HandySteno.Client;

namespace HandySteno.Overlay;

internal sealed record GardenCall(GardenDemoAction Action, int Number = 0, double At = 0, double Duration = 0,
    IReadOnlyList<double>? Values = null, IReadOnlyList<WorkSpeakerPiece>? Pieces = null,
    string? State = null, string? Reason = null);

/// <summary>Turns the core's work stream into garden calls. Only loudness and speakers jobs draw.</summary>
internal sealed class GardenFeed
{
    public const string LoudnessJob = "loudness", SpeakersJob = "speakers";
    private readonly Dictionary<(string Call, string Job), string> lastState = [];

    public IReadOnlyList<GardenCall> Map(WorkUpdate update)
    {
        var work = update.Work;
        if (work.Job is not (LoudnessJob or SpeakersJob)) return [];
        var calls = new List<GardenCall>();
        var key = (work.Call, work.Job);
        lastState.TryGetValue(key, out var previous);
        lastState[key] = work.State;

        if (work.State == "queued") calls.Add(new(GardenDemoAction.Queue, work.Queue));
        // A new start or a return after busy: the queue is over.
        else if (work.State == "working" && (previous != "working" || work.Seq == 1)) calls.Add(new(GardenDemoAction.Queue));

        if (update.AddedLoudnessFrom is { } from && update.AddedLoudness.Count > 0)
            calls.Add(new(GardenDemoAction.Loudness, from, Values: update.AddedLoudness));
        // The tractor follows only the loudness job; voices are planted behind it.
        if (work.Job == LoudnessJob && work.AtS is { } at && work.DurationS is { } duration && duration > 0)
            calls.Add(new(GardenDemoAction.Plow, At: at, Duration: duration));
        if (update.AddedSpeakers.Count > 0) calls.Add(new(GardenDemoAction.Speakers, Pieces: update.AddedSpeakers));
        if (update.RevisedSpeakers is { } final) calls.Add(new(GardenDemoAction.Revise, Pieces: final));

        if (work.State == "done" && work.Job == LoudnessJob) calls.Add(new(GardenDemoAction.Finish));
        else if (work.State is "failed" or "skipped") calls.Add(new(GardenDemoAction.Stop, State: work.State, Reason: work.Reason));
        return calls;
    }

    public void Forget() => lastState.Clear();
}
