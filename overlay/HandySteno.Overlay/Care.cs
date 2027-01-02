using HandySteno.Client;

namespace HandySteno.Overlay;

internal enum CareKind { Settings, Projects, Sound }

/// <summary>A question about a damaged file or old sound, one at a time, in the line above the list (#303).</summary>
/// <param name="Details">More words for the tip, or null.</param>
/// <param name="Question">Which question about sound this is: the answer names it.</param>
/// <param name="Yes">The first button, the safe answer. Null when there is only the other one.</param>
internal sealed record Care(CareKind Kind, string Text, string? Details, string? Yes, string No, string NoTip, string? Question = null)
{
    private const int Shown = 3, Named = 10;

    public static Care? Next(CallClient client)
    {
        if (client.Recordings is { Damaged: true } folder)
            return new(CareKind.Settings, Speech.Text("care.settings", folder.Folder), null, Speech.Text("care.choose-the-folder"),
                Speech.Text("care.leave-it"), Speech.Text("care.settings-tip"));
        if (client.ProjectsDamaged)
            return new(CareKind.Projects, Speech.Text("care.projects"), null, null, Speech.Text("care.new-list"), Speech.Text("care.projects-tip"));
        return client.SoundWaiting is { Items.Count: > 0 } waiting ? Sound(waiting, client.Calls ?? []) : null;
    }

    public static Care Sound(SoundQuestion question, IReadOnlyList<SavedCall> calls)
    {
        var waiting = question.Items;
        var names = waiting.Select(item => Name(item, calls)).ToList();
        return new(CareKind.Sound,
            waiting.Count == 1 ? Speech.Text("care.sound-of-one", names[0])
                : Speech.Many("care.sound", waiting.Count) + "\n" + string.Join("; ", names.Take(Shown)) + (names.Count > Shown ? " " + Speech.Text("care.and-more", names.Count - Shown) : ""),
            waiting.Count == 1 ? null : string.Join("\n", names.Take(Named)) + (names.Count > Named ? "\n…" : ""),
            Speech.Text("care.keep-the-sound"), Speech.Text("care.to-the-bin"), Speech.Text("care.sound-tip"), question.Id);
    }

    /// <summary>The name and the day: many old calls have no name of their own.</summary>
    private static string Name(WaitingSound item, IReadOnlyList<SavedCall> calls)
    {
        var saved = calls.SelectMany(call => call.Items ?? [call]).FirstOrDefault(call => call.Id == item.Call);
        var name = item.Title is { Length: > 0 } title ? title : saved != null ? Shelf.Title(saved) : Speech.Text("common.call");
        return saved == null ? name : $"{name}, {saved.Started.ToString("d", CallsText.Local)}";
    }

    /// <summary>The state in the row of the list, or null for a whole text.</summary>
    public static string? Row(SavedCall call) => call.Unread?.State switch
    {
        null => null,
        "unread" => Speech.Text(call.Sound > 0 ? "care.row-no-text" : "care.row-no-text-no-sound"),
        _ => Speech.Text("care.row-partial"),
    };
}
