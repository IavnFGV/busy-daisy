using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using BusyGarden.Support;

namespace HandySteno.Client;

/// <summary>
/// Updates and feedback for any design. Records call outcomes and the headset model, omitting call text,
/// people's names, Windows device names and paths.
/// </summary>
public sealed partial class CallSupport
{
    public Journal Journal { get; }
    private readonly HashSet<string> seen = [];
    private Phase phase;

    /// <summary>The journal alone: it is needed before the phrases and the settings, or a failure in them would leave no trace.</summary>
    /// <param name="data">Folder for the journal, outside the folder with calls.</param>
    public static Journal OpenJournal(Assembly program, string data) => new(Identify(program, data));

    private static AppInfo Identify(Assembly program, string data) =>
        AppInfo.From(program, "handy-steno", "IavnFGV/busy-daisy", "HandySteno", data, "{6E0B7A52-3C1D-4B0E-9B57-5A0C6C1E7D41}");

    /// <param name="data">Folder for the journal, outside the folder with calls.</param>
    public CallSupport(Assembly program, string data, string? settings, Journal? journal = null)
    {
        App = Identify(program, data) with
        {
            ReportSettings = settings,
            OtherCopyMessage = Speech.Text("support.another-copy-of-busy-daisy"),
            WindowExitMessage = Speech.Text("support.busy-daisy-did-not-close"),
        };
        Journal = journal ?? new Journal(App);
        Feedback = new Feedback(App, Journal);
        Updates = new UpdateChecker(App);
        Download = new UpdateDownload(App, Journal);
    }

    public AppInfo App { get; }
    public Feedback Feedback { get; }
    public UpdateChecker Updates { get; }
    public UpdateDownload Download { get; }

    public void Watch(CallClient client)
    {
        client.PropertyChanged += (_, _) => RecordState(client);
        client.MicrophoneLogged += RecordMicrophone;
    }

    private void RecordMicrophone(string name, JsonElement details)
    {
        var attributes = details.Deserialize<Dictionary<string, JsonElement>>()!;
        attributes["event"] = JsonSerializer.SerializeToElement(name);
        var failed = name == "heard_while_off" ||
            name == "switched" && attributes.TryGetValue("succeeded", out var succeeded) && succeeded.ValueKind == JsonValueKind.False;
        Journal.Add(new JournalEvent(Guid.NewGuid().ToString(), failed ? "failed" : "succeeded", "microphone", Attributes: attributes));
    }

    private void RecordState(CallClient client)
    {
        if (client.Phase != phase)
        {
            phase = client.Phase;
            if (phase == Phase.Loading) seen.Clear();
            // A call whose track stayed silent is already in the journal as a sound failure.
            if (phase == Phase.Done && !client.Past && !seen.Contains("processing") && !client.Notices.Any(IsSilentTrack)) Add("succeeded", "call");
        }
        if (client.Broken is { } broken && seen.Add("broken")) Add("failed", "channel", new EventError(broken, null, null));
        foreach (var notice in client.Notices.Where(IsSilentTrack))
            if (seen.Add(notice.Code)) Add("failed", "sound", Describe(notice));
        foreach (var notice in client.Notices)
            // An unplugged device is not a fault of the program.
            if (notice is { Level: "error", Code: "processing" or "devices" } && seen.Add(notice.Code + notice.Message))
            {
                seen.Add(notice.Code);
                Add("failed", "call", Describe(notice));
            }
    }

    private static bool IsSilentTrack(Notice notice) => notice.Code.StartsWith("source_", StringComparison.Ordinal);

    /// <summary>Called when the core has gone. A normal exit leaves nothing in the journal.</summary>
    public async Task CoreEndedAsync(ICoreChannel channel)
    {
        if (await channel.FailureAsync() is { } failure) Add("failed", "core", failure);
    }

    /// <summary>Called for an error in the design itself.</summary>
    public void DesignFailed(Exception error) => Add("failed", "window", Crash.Describe(error));

    /// <summary>The core could not be started: there is no window yet.</summary>
    public void StartFailed(Exception error) => Add("failed", "start", Crash.Describe(error));

    /// <summary>Another copy runs and does not answer.</summary>
    public static void Hung(Journal journal) =>
        journal.Add(new JournalEvent(Guid.NewGuid().ToString(), "failed", "start", new EventError("NotResponding", null, null)));

    /// <summary>Core notices look like "what happened (KindOfError)". Anything else in the brackets is dropped.</summary>
    private static EventError Describe(Notice notice)
    {
        var bracket = notice.Message.IndexOf(" (", StringComparison.Ordinal);
        var kind = NoticeKind().Match(notice.Message);
        return new EventError(kind.Success ? kind.Groups[1].Value : notice.Code,
            bracket > 0 ? notice.Message[..bracket] : notice.Message, null);
    }

    private void Add(string status, string operation, EventError? error = null) =>
        Journal.Add(new JournalEvent(Guid.NewGuid().ToString(), status, operation, error));

    [GeneratedRegex(@"\(([A-Za-z_]*(?:Error|Exception|Exit|Interrupt|Timeout|Empty|Full))\)\.?$")]
    private static partial Regex NoticeKind();
}
