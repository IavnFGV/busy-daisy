using System.IO;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>A place where something was said and the model has not written it down, all of it or a part.</summary>
internal sealed record TextGap(FeedRow Row, double Start, double? Length, bool Partly);

/// <summary>What the button «Текст» and its window say about the shown recording.</summary>
internal static class TextPlan
{
    private static WorkJob? Work(CallClient client) => client.Id is { } id ? client.Works.GetValueOrDefault((id, "text")) : null;

    /// <summary>The part of the recording that is text already while it is being recognized, else null. Zero while it waits.</summary>
    public static double? Progress(CallClient client) => Work(client) switch
    {
        { State: "working" } work => WorkStageText.Share(work),
        { State: "queued" } => 0,
        _ => null,
    };

    public static bool Waits(CallClient client) => Work(client) is { State: "queued" };

    public static IReadOnlyList<TextGap> Gaps(IReadOnlyList<FeedRow> feed) =>
        [.. feed.Where(row => row.Utterance >= 0 && !row.Part.Pending && (row.Part.Text == "" || row.Part.Incomplete))
            .OrderBy(row => row.Start)
            .Select(row => new TextGap(row, row.Start, row.End is { } end && end > row.Start ? end - row.Start : null, row.Part.Text != ""))];

    /// <summary>What came out of hearing the unclear places again.</summary>
    /// <param name="before">How many there were.</param>
    public static string Heard(int before, int now) => before > now
        ? Speech.Of($"Распознали ещё {Places(before - now)}.", $"{Places(before - now)} more recognized.") + (now > 0 ? Speech.Of($" Осталось: {now}.", $" Left: {now}.") : Speech.Of(" Теперь распознано всё.", " Now everything is recognized."))
        : Speech.Of("Послушали ещё раз: слов там не разобрать.", "Listened again: no words can be made out there.");

    /// <summary>The words of the shown text without speakers, to tell whether another recognition gave the same.</summary>
    public static string Words(IReadOnlyList<FeedRow> feed) => string.Join("\n", feed.Where(row => row.Utterance >= 0).OrderBy(row => row.Start).Select(row => row.Part.Text));

    /// <summary>What came out of recognizing the whole recording again.</summary>
    public static string HeardAll(bool same, int gaps) => same ? Speech.Of("Текст получился таким же.", "The text came out the same.")
        : Speech.Of("Распознали заново.", "Transcribed again.") + (gaps > 0 ? Speech.Of($" Не распознано: {Places(gaps)}.", $" Not recognized: {Places(gaps)}.") : "");

    /// <summary>What the button that exchanges the two texts offers, or null when there is one text only.</summary>
    public static string? Other(string? kept) => kept switch { "earlier" => Speech.Of("Вернуть прежний текст", "Bring back the previous text"), "later" => Speech.Of("Вернуть новый текст", "Bring back the new text"), _ => null };

    public static string Places(int count) => Speech.Of($"{count} {MinutesText.Plural(count, "место", "места", "мест")}", $"{count} {(count == 1 ? "place" : "places")}");

    public static string Seconds(double length) => Speech.Of($"{Math.Max(1, Math.Round(length))} с", $"{Math.Max(1, Math.Round(length))} s");

    /// <summary>The title of the recording as a name Windows accepts.</summary>
    public static string FileName(string title)
    {
        var bad = Path.GetInvalidFileNameChars();
        var name = new string([.. title.Select(letter => bad.Contains(letter) ? ' ' : letter)]).Trim(' ', '.');
        return (name.Length == 0 ? Speech.Of("Запись", "Recording") : name.Length > 120 ? name[..120].Trim() : name) + ".txt";
    }
}
