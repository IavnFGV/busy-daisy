using HandySteno.Client;

namespace HandySteno.Overlay;

internal static class WorkStageText
{
    /// <summary>A new file is still being worked over: its loudness, words or voices.</summary>
    public static bool Active(CallClient client)
    {
        if (client.Id is not { } id) return false;
        var work = new[] { "loudness", "text", "speakers" }.Select(job => client.Works.GetValueOrDefault((id, job))).ToArray();
        return work.Any(item => Stage(item, client.File)) || client.File is { Active: true } && work.Any(item => item == null);
    }

    /// <summary>A part of the work over a new file. Voices or unclear places of a ready recording heard again are not:
    /// its player stays, the buttons show how it goes.</summary>
    public static bool Stage(WorkJob? work, FileWork? file) =>
        Pending(work) && !(work!.Job is "speakers" or "text" && file is { State: "done" });

    public static bool Pending(WorkJob? work) => work is { State: "queued" or "working" };

    public static string Status(string job, WorkJob? work, bool textDone, double? left) => work?.State switch
    {
        "done" => Speech.Text("common.done-small"),
        "skipped" when work.Reason == "silence" => Speech.Text("work.not-needed-no-speech"),
        "skipped" => Speech.Text("work.not-needed"),
        "failed" => Speech.Text("work.failed"),
        "working" => Position(work) + FileText.Left(left),
        _ => job == "speakers" && !textDone ? Speech.Text("work.after-the-text") : Speech.Text("common.waiting-small"),
    };

    private static string Position(WorkJob work) => work.AtS is { } at
        ? (work.DurationS is { } duration ? Speech.Text("common.of", MinutesText.Time(at), MinutesText.Time(duration)) : MinutesText.Time(at)) + " · "
        : Speech.Text("work.going-on");

    public static double Share(WorkJob? work) => work switch
    {
        { State: "done" } or { State: "skipped", Reason: "silence" } => 1,
        { AtS: { } at, DurationS: > 0 } => Math.Clamp(at / work.DurationS.Value, 0, 1),
        _ => 0,
    };
}
