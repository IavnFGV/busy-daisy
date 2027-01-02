using System.IO;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>A place where something was said and the model has not written it down, all of it or a part.</summary>
internal sealed record TextGap(FeedRow Row, double Start, double? Length, bool Partly);

/// <summary>What the button «Текст» and its window say about the shown recording.</summary>
internal static class TextPlan
{
    private static WorkJob? Work(CallClient client) => client.Id is { } id ? client.Works.GetValueOrDefault((id, "text")) : null;

    /// <summary>The text is ready and can be heard again: of a recording from a file, or of a call that is over (#302).</summary>
    public static bool Ready(CallClient client) => client.File is { } file ? file.State == "done"
        : client is { Id: not null, Project: false, ReadOnly: false, Phase: Phase.Done };

    /// <summary>Is there anything to hear again by itself? In a call that is also what was missed inside a phrase; of a file only whole phrases are heard.</summary>
    public static bool Retries(CallClient client, IReadOnlyList<TextGap> gaps) => Ready(client) && gaps.Any(gap => !gap.Partly || client.File == null);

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
    /// <param name="more">Are there new words? A place understood in part is still a place, or even several.</param>
    public static string Heard(int before, int now, bool more = false) => before > now
        ? Speech.Text("text.more-recognized", Places(before - now)) + (now > 0 ? Speech.Text("text.left", now) : Speech.Text("text.now-everything-is-recognized"))
        : more ? Speech.Text("text.recognized-a-part") + (now > 0 ? Speech.Text("text.left", now) : "")
        : Speech.Text("text.listened-again-no-words-can");

    /// <summary>The words of the shown text without speakers, to tell whether another recognition gave the same.</summary>
    public static string Words(IReadOnlyList<FeedRow> feed) => string.Join("\n", feed.Where(row => row.Utterance >= 0).OrderBy(row => row.Start).Select(row => row.Part.Text));

    /// <summary>What came out of recognizing the whole recording again.</summary>
    public static string HeardAll(bool same, int gaps) => same ? Speech.Text("text.the-text-came-out")
        : Speech.Text("text.transcribed-again") + (gaps > 0 ? Speech.Text("text.not-recognized", Places(gaps)) : "");

    /// <summary>What the button that exchanges the two texts offers, or null when there is one text only.</summary>
    public static string? Other(string? kept) => kept switch { "earlier" => Speech.Text("text.bring-back-the-previous-text"), "later" => Speech.Text("text.bring-back-the-new-text"), _ => null };

    public static string Places(int count) => Speech.Many("text.places", count);

    public static string Seconds(double length) => Speech.Text("common.s", Math.Max(1, Math.Round(length)));

    /// <summary>The title of the recording as a name Windows accepts.</summary>
    public static string FileName(string title)
    {
        var bad = Path.GetInvalidFileNameChars();
        var name = new string([.. title.Select(letter => bad.Contains(letter) ? ' ' : letter)]).Trim(' ', '.');
        return (name.Length == 0 ? Speech.Text("common.recording") : name.Length > 120 ? name[..120].Trim() : name) + ".txt";
    }
}
