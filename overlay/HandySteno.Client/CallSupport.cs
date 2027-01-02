using System.Diagnostics;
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
    public Journal Journal => Log.Journal;
    public RunLog Log { get; }
    private readonly HashSet<string> seen = [];
    private readonly HashSet<string> unrestored = []; // Once in a run, whatever calls follow.
    private readonly Dictionary<string, (string State, long Since)> stages = [], files = [];
    private readonly long began = Stopwatch.GetTimestamp();
    private Phase phase;
    private long phaseSince = Stopwatch.GetTimestamp();
    private bool connected;

    /// <summary>The journal alone: it is needed before the phrases and the settings, or a failure in them would leave no trace.</summary>
    /// <param name="data">Folder for the journal, outside the folder with calls.</param>
    public static Journal OpenJournal(Assembly program, string data) => new(Identify(program, data));

    private static AppInfo Identify(Assembly program, string data) =>
        AppInfo.From(program, "handy-steno", "IavnFGV/busy-daisy", "HandySteno", data, "{6E0B7A52-3C1D-4B0E-9B57-5A0C6C1E7D41}");

    /// <param name="data">Folder for downloads and saved reports, and for the journal when there is no log yet.</param>
    public CallSupport(Assembly program, string data, string? settings, RunLog? log = null)
    {
        App = Identify(program, data) with
        {
            ReportSettings = settings,
            OtherCopyMessage = Speech.Text("support.another-copy-of-busy-daisy"),
            WindowExitMessage = Speech.Text("support.busy-daisy-did-not-close"),
        };
        Log = log ?? new RunLog(new Journal(App));
        Feedback = new Feedback(App, Journal, new Told(Log, "report_send", "report_hub"));
        Updates = new UpdateChecker(App, new Told(Log, "update_check", "github"));
        Download = new UpdateDownload(App, Journal, new Told(Log, "update_request", "github_files"));
    }

    public AppInfo App { get; }
    public Feedback Feedback { get; }
    public UpdateChecker Updates { get; }
    public UpdateDownload Download { get; }

    public void Watch(CallClient client)
    {
        client.PropertyChanged += (_, _) => RecordState(client);
        client.MicrophoneLogged += RecordMicrophone;
        client.OutsideLogged += one => Log.Work(one.Operation, one.Who, one.Outcome, one.Ms, one.Outcome is not ("ok" or "stopped" or "waiting"), ("size", one.Size));
    }

    /// <summary>Downloading and preparing the models: every step and how it ended.</summary>
    public void Watch(Preparation preparation)
    {
        string? step = null;
        var (busy, since) = (false, 0L);
        preparation.Changed += () =>
        {
            Log.State("models", ("speech", preparation.Ready), ("speakers", preparation.Speakers), ("gigaam", preparation.Precise));
            if (preparation.Busy == busy && preparation.Step == step) return;
            if (preparation.Busy) Log.Add("models_step", null, ("goal", preparation.Goal[2..]), ("step", preparation.Step ?? "start"));
            else if (busy)
                Log.Add("models_ready", preparation.Error == null ? null : new EventError("NotPrepared", null, null),
                    ("goal", preparation.Goal[2..]), ("step", step), ("ms", RunLog.Since(since)));
            if (preparation.Busy && !busy) since = Stopwatch.GetTimestamp();
            (busy, step) = (preparation.Busy, preparation.Step);
        };
    }

    private void RecordMicrophone(string name, JsonElement details)
    {
        var attributes = details.Deserialize<Dictionary<string, JsonElement>>()!;
        attributes["event"] = JsonSerializer.SerializeToElement(name);
        var failed = name == "heard_while_off" ||
            name == "switched" && attributes.TryGetValue("succeeded", out var succeeded) && succeeded.ValueKind == JsonValueKind.False;
        Log.Write(failed ? "failed" : "succeeded", "microphone", null, attributes);
    }

    private void RecordState(CallClient client)
    {
        RecordWork(client);
        if (client.Phase != phase)
        {
            if (!client.Past) Log.Add("call_phase", null, ("phase", client.Phase.ToString().ToLowerInvariant()), ("after_ms", RunLog.Since(phaseSince)));
            phaseSince = Stopwatch.GetTimestamp();
            phase = client.Phase;
            if (phase == Phase.Loading) seen.Clear();
            // A call whose track stayed silent is already in the journal as a sound failure.
            if (phase == Phase.Done && !client.Past && !seen.Contains("processing") && !seen.Contains("text_lost") && !client.Notices.Any(IsSilentTrack)) Add("succeeded", "call");
        }
        if (client.Broken is { } broken && seen.Add("broken")) Add("failed", "channel", new EventError(broken, null, null));
        foreach (var notice in client.Notices.Where(IsSilentTrack))
            if (seen.Add(notice.Code)) Add("failed", "sound", Describe(notice));
        foreach (var notice in client.Notices)
            // An unplugged device is not a fault of the program.
            if (notice.Code.StartsWith("recovery_", StringComparison.Ordinal))
            {
                if (unrestored.Add(notice.Code)) Add("failed", "recovery", Describe(notice));
            }
            else if (notice is { Level: "error", Code: "processing" or "text_lost" or "devices" } && seen.Add(notice.Code + notice.Message))
            {
                seen.Add(notice.Code);
                Add("failed", "call", Describe(notice));
            }
    }

    private void RecordWork(CallClient client)
    {
        if (!client.Connected) return;
        if (!connected)
        {
            connected = true;
            Log.Work("core_ready", null, "ok", RunLog.Since(began));
        }
        Log.State("core",
            ("speech_model", client.Recordings?.SpeechModel), ("sound_days", client.Recordings?.SoundDays), ("folder", client.Recordings is { } folder ? folder.Default ? "usual" : "own" : null),
            ("cloud_folder", client.Recordings?.Cloud), ("settings_damaged", client.Recordings?.Damaged), ("projects_damaged", client.ProjectsDamaged), ("sound_waiting", client.SoundWaiting?.Items.Count ?? 0), ("minutes_every_s", client.MinutesOptions?.EveryS), ("minutes_detail", client.MinutesOptions?.Detail),
            ("spending_limit", client.MinutesOptions is { } options ? options.LimitUsd != null : null),
            ("connections", string.Join(' ', client.MinutesModels.Where(model => model.Ready).Select(model => model.Id))),
            ("microphones", client.Microphones.Count), ("outputs", client.Outputs.Count));
        if (!client.Past)
            foreach (var stage in client.Stages)
                if (Moved(stages, stage.Id, stage.State) is { } before && before.State == "loading")
                    Log.Work("call_stage", stage.Id, stage.State, RunLog.Since(before.Since), stage.State == "failed");
        foreach (var file in client.FileJobs)
            if (file.Call is { } call && Moved(files, call, file.State + " " + file.Stage) is { } before && (before.State != "" || file.Active))
                Log.Add("file", file.State == "failed" ? new EventError(file.Error?.Code, null, null) : null,
                    ("state", file.State), ("stage", file.Stage), ("after_ms", before.State == "" ? null : RunLog.Since(before.Since)));
    }

    /// <summary>What was there before and since when, or null when nothing has changed.</summary>
    private static (string State, long Since)? Moved(Dictionary<string, (string State, long Since)> known, string id, string state)
    {
        var before = known.GetValueOrDefault(id, ("", 0));
        if (before.Item1 == state) return null;
        known[id] = (state, Stopwatch.GetTimestamp());
        return before;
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
    public static void Hung(RunLog log) => log.Add("other_copy", new EventError("NotResponding", null, null));

    /// <summary>Core notices look like "what happened (KindOfError)". Anything else in the brackets is dropped.</summary>
    private static EventError Describe(Notice notice)
    {
        var bracket = notice.Message.IndexOf(" (", StringComparison.Ordinal);
        var kind = NoticeKind().Match(notice.Message);
        return new EventError(kind.Success ? kind.Groups[1].Value : notice.Code,
            bracket > 0 ? notice.Message[..bracket] : notice.Message, null);
    }

    private void Add(string status, string operation, EventError? error = null) =>
        Log.Write(status, operation, error, []);

    [GeneratedRegex(@"\(([A-Za-z_]*(?:Error|Exception|Exit|Interrupt|Timeout|Empty|Full))\)\.?$")]
    private static partial Regex NoticeKind();
}
