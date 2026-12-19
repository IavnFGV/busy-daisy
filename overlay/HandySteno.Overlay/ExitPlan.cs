using HandySteno.Client;

namespace HandySteno.Overlay;

internal enum CloseRecords { Exit, Hide, Ask }

/// <summary>What closing the window of recordings means while something is still under way.</summary>
internal static class ExitPlan
{
    /// <summary>During the call itself the window only hides: the call has a window of its own.</summary>
    public static CloseRecords OnClose(bool starting, Phase phase, bool files, string? minutes) =>
        starting || phase is Phase.Loading or Phase.Live ? CloseRecords.Hide
        : Pending(phase, files, minutes).Count > 0 ? CloseRecords.Ask
        : CloseRecords.Exit;

    /// <summary>The work that exiting now would cut short, in words.</summary>
    public static IReadOnlyList<string> Pending(Phase phase, bool files, string? minutes)
    {
        var pending = new List<string>();
        if (phase == Phase.Saving) pending.Add("сохраняется звонок");
        if (phase == Phase.SaveFailed) pending.Add("звонок ещё не сохранён");
        if (files) pending.Add("расшифровываются файлы");
        if (minutes is "updating" or "finishing" or "retrying") pending.Add("дописывается протокол");
        return pending;
    }

    public static string Question(IReadOnlyList<string> pending) =>
        $"Ещё не закончено: {string.Join(", ", pending)}.\n\n" +
        "Да — доделать в фоне: окно спрячется к значку у часов, работа продолжится.\n" +
        "Нет — выйти сейчас.\nОтмена — остаться в окне.";
}
