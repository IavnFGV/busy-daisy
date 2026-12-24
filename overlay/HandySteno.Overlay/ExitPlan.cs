using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>What exiting from the tray menu would cut short. Closing a window never exits: it hides to the tray.</summary>
internal static class ExitPlan
{
    /// <summary>The work that exiting now would cut short, in words.</summary>
    public static IReadOnlyList<string> Pending(Phase phase, bool files, string? minutes)
    {
        var pending = new List<string>();
        if (phase == Phase.Saving) pending.Add(Speech.Text("exit.the-call-is-being-saved"));
        if (phase == Phase.SaveFailed) pending.Add(Speech.Text("exit.the-call-is-not-saved"));
        if (files) pending.Add(Speech.Text("exit.files-are-being-transcribed"));
        if (minutes is "updating" or "finishing" or "retrying") pending.Add(Speech.Text("exit.the-minutes-are-being-finished"));
        return pending;
    }

    public static string Question(IReadOnlyList<string> pending) =>
        Speech.Text("exit.not-finished-yet", string.Join(", ", pending)) +
        Speech.Text("exit.yes-exit-now") +
        Speech.Text("exit.no-finish-in-the-background");
}
