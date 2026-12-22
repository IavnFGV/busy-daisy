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

    /// <summary>A part of the work over a new file. Voices of a ready recording told apart again are not: its player stays,
    /// the button «Кто говорит» and the gardener show how it goes.</summary>
    public static bool Stage(WorkJob? work, FileWork? file) =>
        Pending(work) && !(work!.Job == "speakers" && file is { State: "done" });

    public static bool Pending(WorkJob? work) => work is { State: "queued" or "working" };

    public static string Status(string job, WorkJob? work, bool textDone, double? left) => work?.State switch
    {
        "done" => "готово",
        "skipped" when work.Reason == "silence" => "не нужно: речи нет",
        "skipped" => "не нужно",
        "failed" => "не удалось",
        "working" => Position(work) + FileText.Left(left),
        _ => job == "speakers" && !textDone ? "после текста" : "ждёт",
    };

    private static string Position(WorkJob work) => work.AtS is { } at
        ? (work.DurationS is { } duration ? $"{MinutesText.Time(at)} из {MinutesText.Time(duration)}" : MinutesText.Time(at)) + " · "
        : "идёт · ";

    public static double Share(WorkJob? work) => work switch
    {
        { State: "done" } or { State: "skipped", Reason: "silence" } => 1,
        { AtS: { } at, DurationS: > 0 } => Math.Clamp(at / work.DurationS.Value, 0, 1),
        _ => 0,
    };
}
