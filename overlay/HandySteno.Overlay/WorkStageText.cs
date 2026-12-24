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
        "done" => Speech.Of("готово", "done"),
        "skipped" when work.Reason == "silence" => Speech.Of("не нужно: речи нет", "not needed: no speech"),
        "skipped" => Speech.Of("не нужно", "not needed"),
        "failed" => Speech.Of("не удалось", "failed"),
        "working" => Position(work) + FileText.Left(left),
        _ => job == "speakers" && !textDone ? Speech.Of("после текста", "after the text") : Speech.Of("ждёт", "waiting"),
    };

    private static string Position(WorkJob work) => work.AtS is { } at
        ? (work.DurationS is { } duration ? Speech.Of($"{MinutesText.Time(at)} из {MinutesText.Time(duration)}", $"{MinutesText.Time(at)} of {MinutesText.Time(duration)}") : MinutesText.Time(at)) + " · "
        : Speech.Of("идёт · ", "going on · ");

    public static double Share(WorkJob? work) => work switch
    {
        { State: "done" } or { State: "skipped", Reason: "silence" } => 1,
        { AtS: { } at, DurationS: > 0 } => Math.Clamp(at / work.DurationS.Value, 0, 1),
        _ => 0,
    };
}
