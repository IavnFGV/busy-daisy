using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>What the «Записи» window says about a running call and the one just saved.</summary>
internal static class LiveCallUi
{
    public const int NoticeSeconds = 8;

    public enum SavedCallChoice { Open, Notice }

    public static bool IsLive(Phase phase) => phase is Phase.Loading or Phase.Live or Phase.Saving;

    public static bool ShowsButton(Phase phase, bool recordsPage) => recordsPage && IsLive(phase);

    public static string RunningText(TimeSpan elapsed)
    {
        var total = Math.Max(0, (long)elapsed.TotalSeconds);
        return Speech.Of($"Идёт звонок {total / 60}:{total % 60:00}", $"Call in progress {total / 60}:{total % 60:00}");
    }

    /// <summary>Open the saved call unless the open window is already showing another record.</summary>
    public static SavedCallChoice DecideAfterSave(bool windowOpen, bool showingList, string? openCall, string savedCall) =>
        windowOpen && !showingList && openCall is { } current && current != savedCall
            ? SavedCallChoice.Notice
            : SavedCallChoice.Open;
}
