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

    /// <param name="data">Folder for the journal, outside the folder with calls.</param>
    public CallSupport(Assembly program, string data, string? settings)
    {
        App = AppInfo.From(program, "handy-steno", "IavnFGV/handy-steno", "HandySteno", data, "{6E0B7A52-3C1D-4B0E-9B57-5A0C6C1E7D41}") with
        {
            ReportSettings = settings,
            UpdateEnvironmentPrefix = "STENO_UPDATE_",
            OtherCopyMessage = Speech.Of("Из этой папки работает ещё одна копия Ромашки. Закройте её и попробуйте снова.", "Another copy of Busy Daisy is running from this folder. Close it and try again."),
            WindowExitMessage = Speech.Of("Ромашка не успела закрыться. Попробуйте обновиться вручную.", "Busy Daisy did not close in time. Try updating by hand."),
        };
        Journal = new Journal(App);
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
    public void DesignFailed(Exception error)
    {
        var place = error.StackTrace?.Split('\n').Select(line => OwnFrame().Match(line))
            .FirstOrDefault(match => match.Success)?.Groups[1].Value;
        Add("failed", "window", new EventError(error.GetType().Name, place, null));
    }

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

    [GeneratedRegex(@"(HandySteno\.[\w.<>`]+)\(")]
    private static partial Regex OwnFrame();
}
