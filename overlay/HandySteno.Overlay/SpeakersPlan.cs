using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>One line of the window «Кто говорит». Id is null for the replies nobody is known for, 0 is the user.</summary>
internal sealed record SpeakerLine(int? Id, string Name, double Share, double? Longest, bool Mine);

/// <summary>What the button «Кто говорит» and its window say about the shown recording.</summary>
internal static class SpeakersPlan
{
    /// <summary>The voices of this recording while they are being told apart, else null. Zero while it waits.</summary>
    public static double? Progress(CallClient client)
    {
        if (client.Id is not { } id || !client.Works.TryGetValue((id, "speakers"), out var work)) return null;
        if (work.State is not ("queued" or "working")) return null;
        return work.State == "working" && work is { AtS: { } at, DurationS: > 0 and var length } ? Math.Clamp(at / length, 0, 1) : 0;
    }

    public static bool Waits(CallClient client) =>
        client.Id is { } id && client.Works.TryGetValue((id, "speakers"), out var work) && work.State == "queued";

    /// <summary>A click starts the work only when nobody has been told apart yet; later it opens the window.</summary>
    public static bool Starts(CallClient client) => Progress(client) == null && client.File is { State: "done" } && RecordMinutes.NeedsSpeakers(client);

    public static IReadOnlyList<SpeakerLine> Lines(IReadOnlyList<FeedRow> feed, IReadOnlyList<Speaker> speakers)
    {
        static double Length(FeedRow row) => Math.Max(0, (row.End ?? row.Start) - row.Start);
        var rows = feed.Where(row => row.Utterance >= 0 && !row.Unheard).ToArray();
        var all = rows.Sum(Length);
        SpeakerLine Line(int? id, string name, bool mine, IEnumerable<FeedRow> own)
        {
            var theirs = own.ToArray();
            return new(id, name, all > 0 ? theirs.Sum(Length) / all : 0, theirs.MaxBy(Length)?.Start, mine);
        }
        var lines = new List<SpeakerLine>();
        // The microphone is always the user; in a recording from a file number 0 is the one marked «Это я».
        var me = rows.Where(row => row.Mine || row.Part.Speaker == 0).ToArray();
        if (me.Length > 0) lines.Add(Line(0, speakers.FirstOrDefault(s => s.Id == 0)?.Name ?? Speech.Text("common.me"), true, me));
        lines.AddRange(speakers.Where(s => s.Id != 0)
            .Select(s => Line(s.Id, s.Name, false, rows.Where(row => !row.Mine && row.Part.Speaker == s.Id)))
            .OrderByDescending(line => line.Share));
        var nobody = rows.Where(row => !row.Mine && row.Part.Speaker == null).ToArray();
        if (nobody.Length > 0) lines.Add(Line(null, Speech.Text("speakers.not-clear-who"), false, nobody));
        return lines;
    }
}
