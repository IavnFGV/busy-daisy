using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>When «Составить протокол» is offered for a ready recording, and when it can be pressed.</summary>
internal static class RecordMinutes
{
    public static string Name => Speech.Of("Составить протокол", "Write minutes");
    public static string OnlyMain => Speech.Of("Доступно, когда запись открыта в главном окне", "Available when the recording is open in the main window");

    /// <summary>A row: there is text and no minutes yet.</summary>
    public static bool Offered(SavedCall call) =>
        call.Sort != Kinds.Project && !call.Minutes && !string.IsNullOrWhiteSpace(call.Words);

    public static bool Allowed(SavedCall call, FileWork? work, bool busy) => !busy && !call.Missing && !call.Away && Ready(work);

    /// <summary>The opened recording.</summary>
    public static bool Offered(CallClient client) =>
        client.Id != null && !client.Project && client.MinuteItems.Count == 0 && client.Minutes is not { On: true }
        && client.Feed.Any(row => !string.IsNullOrWhiteSpace(row.Part.Text));

    public static bool Allowed(CallClient client) =>
        !client.Detached && !client.Busy && !client.CoreLost && !client.ReadOnly && Ready(client.File);

    /// <summary>Nobody is told apart yet. The core can look for speakers only in recordings from files.</summary>
    public static bool NeedsSpeakers(CallClient client) =>
        client.File != null && client.Feed.All(row => row.Part.Speaker == null);

    private static bool Ready(FileWork? work) => work is null or { State: "done" };
}
