using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>What exiting from the tray menu would cut short. Closing a window never exits: it hides to the tray.</summary>
internal static class ExitPlan
{
    /// <summary>The work that exiting now would cut short, in words.</summary>
    public static IReadOnlyList<string> Pending(Phase phase, bool files, string? minutes)
    {
        var pending = new List<string>();
        if (phase == Phase.Saving) pending.Add(Speech.Of("сохраняется звонок", "the call is being saved"));
        if (phase == Phase.SaveFailed) pending.Add(Speech.Of("звонок ещё не сохранён", "the call is not saved yet"));
        if (files) pending.Add(Speech.Of("расшифровываются файлы", "files are being transcribed"));
        if (minutes is "updating" or "finishing" or "retrying") pending.Add(Speech.Of("дописывается протокол", "the minutes are being finished"));
        return pending;
    }

    public static string Question(IReadOnlyList<string> pending) =>
        Speech.Of($"Ещё не закончено: {string.Join(", ", pending)}.\n\n", $"Not finished yet: {string.Join(", ", pending)}.\n\n") +
        Speech.Of("Да — выйти сейчас.\n", "Yes: exit now.\n") +
        Speech.Of("Нет — доделать в фоне: программа останется у значка у часов, работа продолжится.", "No: finish in the background. The program stays near the clock and goes on working.");
}
