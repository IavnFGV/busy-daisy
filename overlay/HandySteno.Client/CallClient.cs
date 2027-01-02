using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;

namespace HandySteno.Client;

/// <summary>
/// The call as any design sees it: bindable state and commands. Use it from one thread,
/// the one that called <see cref="RunAsync"/>; changes arrive there too.
/// </summary>
public sealed class CallClient(ICoreChannel channel) : INotifyPropertyChanged
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private static readonly PropertyChangedEventArgs Everything = new(null);
    private static readonly HashSet<string> KnownWorkJobs = ["loudness", "text", "frames", "speakers"];
    private readonly Dictionary<int, TaskCompletionSource<JsonElement>> waiting = [];
    private readonly Dictionary<(string Call, string Job), WorkJob> works = [];
    private readonly HashSet<string> snapshotCalls = [];
    private readonly Dictionary<int, string> snapshotRequests = [];
    private int lastRequest;
    private bool installing;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised just before rows change, so a design can keep the reading position.</summary>
    public event Action? FeedChanging;
    public event Action<FileWork>? FileLinked;
    public event Action? UpdateWorkChanged;
    public event Action<string, JsonElement>? MicrophoneLogged;
    /// <summary>Another program or service has answered the core, or has not for a long time.</summary>
    public event Action<Outside>? OutsideLogged;
    /// <summary>Raised for every work message with the whole work and just the pieces it added.</summary>
    public event EventHandler<WorkUpdate>? WorkChanged;

    /// <summary>Loudest sample of the microphone and of the others since the last time, from 0 to 1.</summary>
    public event Action<double, double>? Metered;

    public bool Connected { get; private set; }
    public bool CoreLost { get; private set; }
    /// <summary>Kind of the error when the core sent something that cannot be understood.</summary>
    public string? Broken { get; private set; }
    public bool LocalProcessing { get; private set; } = true;
    public Phase Phase { get; private set; }
    /// <summary>The call shown now. The core names calls by their beginning.</summary>
    public string? Id { get; private set; }
    public DateTime? Started => DateTime.TryParseExact(Id?.Split('-') is [var day, var time, ..] ? day + time : null, "yyyyMMddHHmmss",
        CultureInfo.InvariantCulture, DateTimeStyles.None, out var started) ? started : null;
    /// <summary>A saved call was opened, nothing has been recorded just now.</summary>
    public bool Past { get; private set; }
    /// <summary>Not null when the shown call was made from a file.</summary>
    public FileWork? File { get; private set; }
    /// <summary>The last file given to this core and how far it is. It goes on whatever call is shown.</summary>
    public FileWork? FileJob { get; private set; }
    /// <summary>Where the recording is, when it is on this computer.</summary>
    public string? Folder { get; private set; }
    /// <summary>Every file of this core in the order it was given, the finished ones too.</summary>
    public IReadOnlyList<FileWork> FileJobs { get; private set; } = [];
    /// <summary>Latest state of each background work by its call and job.</summary>
    public IReadOnlyDictionary<(string Call, string Job), WorkJob> Works => works;
    /// <summary>The name given by the user or the file. Null for a call of this program: the design names it.</summary>
    public string? Title { get; private set; }
    /// <summary>call, video or audio. Null when the core does not say.</summary>
    public string? Kind { get; private set; }
    /// <summary>Why the shown finished call has no speech: silence, sound or unknown. Null when there is speech.</summary>
    public string? NoSpeech { get; private set; }
    public IReadOnlyList<SavedCall> Items { get; private set; } = [];
    public bool Project => Kind == Kinds.Project;
    public bool Marked { get; private set; }
    /// <summary>The text of a file is still being recognised: it can be read, but speakers cannot be changed.</summary>
    public bool ReadOnly { get; private set; }
    /// <summary>The other text of this recording that can be taken back: "earlier", "later" or null.</summary>
    public string? PreviousText { get; private set; }
    /// <summary>Who spoke how long. Null until the core knows.</summary>
    public IReadOnlyList<SpeakerShare>? Parts { get; private set; }
    public IReadOnlyList<RecordingFrame>? Frames { get; private set; }
    /// <summary>Peaks of sound from 0 to 1 along the whole recording, for the strip of the player. Null when unknown.</summary>
    public IReadOnlyList<double>? Loudness { get; private set; }
    public double LoudnessReady { get; private set; } = 1;
    public TimeSpan Elapsed { get; private set; }
    public double Lag { get; private set; }
    public string SpeakersState { get; private set; } = "off";
    public bool CanUndo { get; private set; }
    public IReadOnlyList<Stage> Stages { get; private set; } = [];
    public long WrittenBytes { get; private set; }
    public Memory? Memory { get; private set; }
    public string MicDraft { get; private set; } = "";
    public string SystemDraft { get; private set; } = "";

    /// <summary>A second model checks the words of this call.</summary>
    public bool ChecksWords { get; private set; }
    public IReadOnlyList<Device> Microphones { get; private set; } = [];
    public IReadOnlyList<Device> Outputs { get; private set; } = [];
    public IReadOnlyList<Notice> Notices { get; private set; } = [];
    /// <summary>Calls finished from the journal on this start of the core, until the user hides them.</summary>
    public IReadOnlyList<RecoveredCall> Recovered { get; private set; } = [];
    public IReadOnlyList<WaitingSound> SoundWaiting { get; private set; } = [];
    /// <summary>The list of projects cannot be read: every recording is shown by itself, and projects cannot be changed.</summary>
    public bool ProjectsDamaged { get; private set; }
    /// <summary>Null when this core does not let the folder be chosen.</summary>
    public RecordingsFolder? Recordings { get; private set; }
    /// <summary>Video Descriptor is on this computer. Null when it is not or the core does not say.</summary>
    public VdImport? VdImport { get; private set; }
    /// <summary>Null when this core cannot switch it.</summary>
    public Microphone? Microphone { get; private set; }
    public IReadOnlyList<Speaker> Speakers { get; private set; } = [];
    public IReadOnlyList<MinutesQueueItem> MinutesQueue { get; private set; } = [];
    private bool minutesQueueHidden;
    public IReadOnlyList<MinutesQueueItem> VisibleMinutesQueue => minutesQueueHidden ? [] : MinutesQueue;

    public void HideMinutesQueue()
    {
        if (MinutesQueue.Count == 0 || MinutesQueue.Any(item => item.Active)) return;
        minutesQueueHidden = true;
        PropertyChanged?.Invoke(this, Everything);
    }

    private void SetMinutesQueue(IReadOnlyList<MinutesQueueItem> queue)
    {
        if (!MinutesQueue.SequenceEqual(queue) || queue.Any(item => item.Active))
            minutesQueueHidden = false;
        MinutesQueue = queue;
    }
    public IReadOnlyList<MinutesModel> MinutesModels { get; private set; } = [];
    /// <summary>Null when this core has no such choices.</summary>
    public MinutesOptions? MinutesOptions { get; private set; }
    /// <summary>Null when the minutes were never turned on in this call.</summary>
    public MinutesStatus? Minutes { get; private set; }
    /// <summary>In the order of the conversation. A new list each time something changes.</summary>
    public IReadOnlyList<MinuteItem> MinuteItems { get; private set; } = [];
    /// <summary>Null until <see cref="ListCallsAsync"/>.</summary>
    public IReadOnlyList<SavedCall>? Calls { get; private set; }
    public ObservableCollection<FeedRow> Feed { get; } = [];

    public bool Busy => Phase is Phase.Loading or Phase.Live or Phase.Saving or Phase.SaveFailed;
    public bool RequestsWaiting => waiting.Count > 0;
    public bool UpdateBusy => Working || RequestsWaiting;

    /// <summary>The core is busy with a call, a file or the minutes.</summary>
    public static bool WorkingOn(Phase phase, bool fileActive, string? minutesState) =>
        phase is Phase.Loading or Phase.Live or Phase.Saving or Phase.SaveFailed || fileActive ||
        minutesState is "updating" or "finishing" or "retrying";

    /// <summary>A call, a file or the minutes are under way: closing the last window only hides it.</summary>
    public bool Working => MinutesQueue.Any(item => item.Active) || WorkingOn(Phase, FileJob is { Active: true }, Minutes?.State);
    public bool Installing => installing;

    public bool TryBeginUpdate()
    {
        if (UpdateBusy || installing) return false;
        installing = true;
        return true;
    }

    public void CancelUpdate() => installing = false;

    /// <summary>Reads the core until it exits.</summary>
    public async Task RunAsync()
    {
        try
        {
            await foreach (var line in channel.ReadAsync())
            {
                // Reading goes on after a broken message: an unread pipe would stop the core before it saves the call.
                if (Broken != null) continue;
                try
                {
                    using var message = JsonDocument.Parse(line);
                    Apply(message.RootElement);
                }
                catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException
                                                  or FormatException or ArgumentException or NullReferenceException)
                {
                    Broken = error.GetType().Name;
                    Lose();
                }
            }
        }
        finally { Lose(); }
    }

    private void Lose()
    {
        Connected = false;
        CoreLost = true;
        foreach (var request in waiting.Values)
            request.TrySetException(new CoreException(Speech.Text("client.processing-has-stopped-restart")));
        waiting.Clear();
        snapshotRequests.Clear();
        snapshotCalls.Clear();
        PropertyChanged?.Invoke(this, Everything);
    }

    public Task<bool> StartAsync(string? mic, string? system, MinutesRequest? minutes = null) =>
        Command("start", new { mic, system, minutes });

    public Task<bool> StopAsync() => Command("stop", new { });
    public Task<bool> RetrySaveAsync() => Command("retry_save", new { });
    /// <summary>Null returns to the folder next to the program. Calls already saved stay where they are.</summary>
    public Task<bool> SetRecordingsAsync(string? folder) => Command("set_recordings", new { folder });
    /// <param name="days">Null keeps the sound forever. The text and the minutes always stay.</param>
    /// <param name="model">parakeet or gigaam. Works from the next call or file.</param>
    public Task<bool> ChooseModelAsync(string model) => Command("choose_model", new { model });

    public Task<bool> KeepSoundAsync(int? days) => Command("keep_sound", new { days });
    /// <summary>Puts away the line about calls finished after a crash.</summary>
    public Task<bool> DismissRecoveredAsync() => Command("dismiss_recovered", new { });
    /// <summary>Answers <see cref="SoundWaiting"/>: keep the sound, or let it go by its age to the recycle bin.</summary>
    public Task<bool> ChooseSoundAsync(IReadOnlyList<string> calls, bool keep) => Command("choose_sound", new { calls, keep });
    /// <summary>The person stays with the usual settings instead of the damaged ones.</summary>
    public Task<bool> AcceptSettingsAsync() => Command("accept_settings", new { });
    /// <summary>Puts the damaged list of projects aside and begins a new one.</summary>
    public Task<bool> ResetProjectsAsync() => Command("reset_projects", new { });
    /// <summary>Switches the microphone of the call in Windows, so for every program.</summary>
    public Task<bool> MuteAsync(bool muted) => Command("mute_mic", new { muted });
    /// <summary>Answers <see cref="Microphone.Ask"/>: the microphone is on. Changes the icon, not the microphone.</summary>
    public Task<bool> SyncMicAsync() => Command("sync_mic", new { });
    /// <summary>No more questions until the end of the call.</summary>
    public Task<bool> SkipMicCheckAsync() => Command("skip_mic_check", new { });
    public Task<bool> StartMicCheckAsync() => Command("start_mic_check", new { });
    /// <param name="lamp">The lamp of a muted microphone is lit.</param>
    public Task<bool> AnswerMicCheckAsync(bool lamp) => Command("answer_mic_check", new { lamp });
    /// <summary>Stops the check or puts its result away.</summary>
    public Task<bool> CancelMicCheckAsync() => Command("cancel_mic_check", new { });
    /// <summary>The language of the process has changed: everything is drawn again at once, then the core says its own phrases anew.</summary>
    public async Task ChangeLanguageAsync()
    {
        PropertyChanged?.Invoke(this, Everything);
        if (parent != null) await RefreshReadCallAsync();
        else if (Connected) await Command("language", new { language = Speech.Russian ? "ru" : "en" });
    }

    public Task<bool> RefreshDevicesAsync() => Command("refresh_devices", new { });
    public Task<bool> RenameAsync(int speaker, string name) => Command("rename_speaker", new { speaker, name });
    public Task<bool> MergeAsync(int speaker, int into) => Command("merge_speakers", new { speaker, into });
    public Task<bool> UndoAsync() => Command("undo_speaker", new { });

    /// <summary>Turns on the minutes or changes the model. Earlier: also send what has been said before this moment.</summary>
    /// <param name="call">The recording the user has agreed for: the core refuses if another one is open by now.</param>
    public Task<bool> StartMinutesAsync(MinutesRequest request, bool earlier, string? call = null) =>
        Command("start_minutes", new { request.Provider, request.Consent, request.Address, request.Model, request.Place, earlier, call });

    public Task<bool> StartMinutesQueueAsync(IEnumerable<string> calls, MinutesRequest request) =>
        Command("start_minutes_queue", new { calls = calls.ToArray(), request.Provider, request.Consent, request.Address, request.Model, request.Place });

    public Task<bool> StopMinutesQueueAsync(string? call = null) => Command("stop_minutes_queue", new { call });

    public Task<bool> StopMinutesAsync() => Command("stop_minutes", new { });
    public Task<bool> PauseMinutesAsync() => Command("pause_minutes", new { });
    public Task<bool> ResumeMinutesAsync(bool held) => Command("resume_minutes", new { held });
    public Task<bool> UpdateMinutesAsync() => Command("update_minutes", new { });

    /// <param name="fields">Only what the user has changed: the model never touches these fields again.</param>
    public Task<bool> EditMinutesAsync(string item, IReadOnlyDictionary<string, object?> fields) =>
        Command("edit_minutes", new Dictionary<string, object?>(fields) { ["item"] = item });

    /// <param name="key">Null forgets the key.</param>
    /// <param name="address">Only for the own server: the address the key was entered for.</param>
    public Task<bool> SetModelKeyAsync(string provider, string? key, bool paid, bool remember, string? address = null) =>
        Command("set_model_key", new { provider, key, paid, remember, address });

    /// <param name="address">Only for the own server. Without it the own server is forgotten.</param>
    public Task<bool> SetModelAsync(string provider, string? model, string? address = null) =>
        Command("set_model", new { provider, model, address });

    /// <summary>A short question without a word of the call. The answer comes later, in <see cref="MinutesModel.Check"/>.</summary>
    public Task<bool> CheckModelAsync(string provider) => Command("check_model", new { provider });

    /// <summary>For this call and the next ones. Null leaves the choice as it is.</summary>
    public Task<bool> TuneMinutesAsync(int? everyS = null, string? detail = null) => Command("tune_minutes", new { everyS, detail });

    /// <param name="usd">Dollars a month for all clouds together, null removes the limit.</param>
    public Task<bool> LimitSpendingAsync(double? usd) => Command("limit_spending", new { usd });

    /// <summary>Makes a new call out of an audio or video file. The file itself is only read.</summary>
    public Task<bool> ImportFileAsync(string path) => Command("import_file", new { path });

    /// <summary>Several files at once, in the order the core puts them. Each one has its own answer.</summary>
    public async Task<IReadOnlyList<ImportedFile>> ImportFilesAsync(IReadOnlyList<string> paths)
    {
        var reply = await Request("import_files", new { paths });
        return reply.TryGetProperty("files", out var files) ? files.Deserialize<ImportedFile[]>(Json)! : [];
    }

    public Task<bool> RenameCallAsync(string call, string title) => Command("rename_call", new { call, title });

    /// <summary>Says that a file is a call, or that it is not.</summary>
    public Task<bool> MarkCallAsync(string call, bool marked) => Command("mark_call", new { call, marked });
    public Task<bool> PauseFileAsync(string call) => Command("pause_file", new { call });
    /// <summary>Goes on from the saved place. A shown part of this recording is closed.</summary>
    public Task<bool> ResumeFileAsync(string call) => Command("resume_file", new { call });
    /// <summary>The same file is in another place now.</summary>
    public Task<bool> RelinkFileAsync(string call, string path) => Command("relink_file", new { call, path });
    /// <summary>In a recording from a file nobody is known to be the user until the user says so.</summary>
    public Task<bool> MarkMeAsync(int speaker) => Command("mark_file_me", new { speaker });
    /// <summary>Recognizes the whole recording again. Speakers and minutes are carried over, the present text is kept.</summary>
    public Task<bool> RecognizeAgainAsync(string call) => Command("recognize_again", new { call });
    /// <summary>Exchanges the present text and the one kept beside it.</summary>
    public Task<bool> RestoreTextAsync(string call) => Command("restore_text", new { call });
    /// <summary>Listens again only to the places without words; the ready words stay.</summary>
    public Task<bool> FindTextAsync(string call) => Command("find_text", new { call });
    /// <summary>Marks speakers of a saved call in the background. True when the work is queued.</summary>
    public Task<bool> FindSpeakersAsync(string call) => Command("find_speakers", new { call });

    public Task<bool> ListCallsAsync() => Command("list_calls", new { });

    /// <summary>Moves the records of Video Descriptor not moved yet into the recordings. Its folder is only read.</summary>
    public async Task<VdReport> ImportVdAsync() =>
        (await Request("import_vd", new { })).GetProperty("report").Deserialize<VdReport>(Json)!;

    /// <summary>The user does not want them now: the offer is not shown again.</summary>
    public Task<bool> DeclineVdAsync() => Command("decline_vd", new { });
    /// <summary>Shows a saved call in place of the finished one.</summary>
    public bool Detached { get; private set; }
    private CallClient? parent;
    private readonly SemaphoreSlim readGate = new(1);
    private bool readClosed;

    public async Task<CallClient> ReadCallAsync(string call)
    {
        var reply = await Request("read_call", new { call });
        var reader = new CallClient(channel) { Detached = true, parent = this, Connected = true, Recordings = Recordings };
        reader.OpenReadCall(reply);
        return reader;
    }

    public async Task RefreshReadCallAsync()
    {
        await readGate.WaitAsync();
        try { if (!readClosed) await RefreshReader(); }
        finally { readGate.Release(); }
    }

    private async Task RefreshReader()
    {
        if (parent == null || Id == null) return;
        var updated = await parent.Request("read_call", new { call = Id });
        OpenReadCall(updated);
        PropertyChanged?.Invoke(this, Everything);
    }

    private void OpenReadCall(JsonElement reply)
    {
        Notices = reply.TryGetProperty("notices", out var notices) ? notices.Deserialize<Notice[]>(Json) ?? [] : [];
        Open(reply.GetProperty("session"));
    }

    public async Task CloseReaderAsync()
    {
        readClosed = true;
        await readGate.WaitAsync();
        try { if (parent != null && Id != null) await parent.CloseReadCallAsync(Id); }
        finally { readGate.Release(); }
    }

    public Task<bool> CloseReadCallAsync(string call) => Command("close_read_call", new { call });

    public Task<bool> OpenCallAsync(string call) => Command("open_call", new { call });
    public async Task<string> CreateProjectAsync(IEnumerable<string> calls, string? title = null) =>
        (await Request("create_project", new { calls = calls.ToArray(), title })).GetProperty("project").GetString()!;
    public Task<bool> RenameProjectAsync(string project, string title) => Command("rename_project", new { project, title });
    public Task<bool> AddToProjectAsync(string project, IEnumerable<string> calls) => Command("add_to_project", new { project, calls = calls.ToArray() });
    public Task<bool> RemoveFromProjectAsync(string project, string call) => Command("remove_from_project", new { project, call });
    public Task<bool> MoveInProjectAsync(string project, string call, int index) => Command("move_in_project", new { project, call, index });
    public Task<bool> DissolveProjectAsync(string project) => Command("dissolve_project", new { project });
    public Task<bool> DeleteProjectWithCallsAsync(string project) => Command("delete_project_with_calls", new { project });
    public Task<bool> OpenProjectAsync(string project) => Command("open_project", new { project });
    /// <summary>Throws away the whole folder of a call.</summary>
    public Task<bool> DeleteCallAsync(string call) => Command("delete_call", new { call });
    /// <summary>Several recordings and projects at once. What is busy stays and is told in the answer.</summary>
    public async Task<DeletedItems> DeleteItemsAsync(IEnumerable<string> calls, IEnumerable<string> projects, bool keepCalls = false) =>
        (await Request("delete_items", new { calls = calls.ToArray(), projects = projects.ToArray(), keep_calls = keepCalls })).Deserialize<DeletedItems>(Json)!;
    public async Task<RestoredItems> RestoreItemsAsync(string undo) => (await Request("restore_items", new { undo })).Deserialize<RestoredItems>(Json)!;
    public Task<bool> RestoreCallAsync(string call) => Command("restore_call", new { call });

    /// <summary>The row an item of the minutes points to.</summary>
    public FeedRow? FindRow(int? utterance, int? offset) =>
        Feed.LastOrDefault(row => row.Utterance == utterance && row.Part.Offset <= (offset ?? 0))
        ?? Feed.FirstOrDefault(row => row.Utterance == utterance);

    /// <summary>Changes who said one row. A null speaker means "unknown".</summary>
    public Task<bool> AssignAsync(FeedRow row, int? into) =>
        Command("assign_speaker", new { utterance = row.Utterance, offset = row.Part.Offset, into });

    public Task<bool> AssignNewAsync(FeedRow row) =>
        Command("assign_speaker", new Dictionary<string, object>
            { ["utterance"] = row.Utterance, ["offset"] = row.Part.Offset, ["new"] = true });

    /// <summary>Corrects the words of one row. Null brings back what the model wrote; it is always kept.</summary>
    public Task<bool> FixAsync(FeedRow row, string? text) =>
        Command("fix_text", new Dictionary<string, object?> { ["utterance"] = row.Utterance, ["offset"] = row.Part.Offset, ["text"] = text });

    /// <summary>Settles a doubtful word: takes what the second model heard, or keeps the word as it is.</summary>
    public Task<bool> SettleAsync(FeedRow row, Doubt doubt, bool other) =>
        Command("settle_doubt", new { utterance = row.Utterance, word = doubt.Word, other });

    /// <param name="kind">srt, vtt or md.</param>
    public async Task<string> ExportAsync(string call, string kind) =>
        (await Request("export_text", new { call, kind })).GetProperty("text").GetString()!;

    private async Task<bool> Command(string command, object args, string? snapshotCall = null) =>
        (await Request(command, args, snapshotCall)).GetProperty("changed").GetBoolean();

    private async Task<JsonElement> Request(string command, object args, string? snapshotCall = null)
    {
        if (parent != null)
        {
            await readGate.WaitAsync();
            try
            {
                if (readClosed) throw new CoreException(Speech.Text("client.the-recording-window-is-already"));
                JsonElement result;
                if (command is "rename_call" or "mark_call" or "relink_file" or "pause_file" or "resume_file"
                    or "find_text" or "recognize_again" or "restore_text" or "export_text")
                    result = await parent.Request(command, args);
                else if (command is "rename_speaker" or "merge_speakers" or "assign_speaker" or "undo_speaker" or "fix_text" or "settle_doubt" or "mark_file_me" or "edit_minutes")
                    result = await parent.Request("edit_read_call", new { call = Id, action = command, arguments = args });
                else throw new CoreException(Speech.Text("client.this-command-works"));
                if (!readClosed) await RefreshReader();
                return result;
            }
            finally { readGate.Release(); }
        }
        if (installing)
            throw new CoreException(Speech.Text("client.busy-daisy-is-getting-ready"));
        if (CoreLost)
            throw new CoreException(Speech.Text("client.processing-has-stopped-restart"));
        var id = ++lastRequest;
        var reply = waiting[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (snapshotCall != null)
        {
            snapshotCalls.Add(snapshotCall);
            snapshotRequests[id] = snapshotCall;
        }
        UpdateWorkChanged?.Invoke();
        try
        {
            await channel.SendAsync(JsonSerializer.Serialize(new { id, command, args }, Json));
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            waiting.Remove(id);
            if (snapshotRequests.Remove(id, out var lostCall)) snapshotCalls.Remove(lostCall);
            UpdateWorkChanged?.Invoke();
            throw new CoreException(Speech.Text("client.processing-has-stopped-restart"));
        }
        return await reply.Task;
    }

    private void Apply(JsonElement message)
    {
        switch (message.GetProperty("type").GetString())
        {
            case "snapshot":
                var state = message.GetProperty("state");
                Connected = true;
                LocalProcessing = state.GetProperty("processing").GetString() == "local";
                ReadDevices(state.GetProperty("devices"));
                Notices = Read<Notice[]>(state, "notices");
                Recovered = state.TryGetProperty("recovered", out var recovered) ? recovered.Deserialize<RecoveredCall[]>(Json) ?? [] : [];
                SoundWaiting = state.TryGetProperty("sound_waiting", out var sounds) ? sounds.Deserialize<WaitingSound[]>(Json) ?? [] : [];
                Recordings = state.TryGetProperty("recordings", out var recordings) ? recordings.Deserialize<RecordingsFolder?>(Json) : null;
                Microphone = state.TryGetProperty("microphone", out var microphone) ? microphone.Deserialize<Microphone?>(Json) : null;
                VdImport = state.TryGetProperty("vd_import", out var vd) ? vd.Deserialize<VdImport?>(Json) : null;
                SetMinutesQueue(state.TryGetProperty("minutes_queue", out _) ? Read<MinutesQueueItem[]>(state, "minutes_queue") : []);
                if (state.TryGetProperty("minutes_models", out _)) MinutesModels = Read<MinutesModel[]>(state, "minutes_models");
                // Unfinished work missing from a new snapshot ended while we were away.
                foreach (var key in works.Where(pair => pair.Value.State is "queued" or "working").Select(pair => pair.Key).ToList())
                    works.Remove(key);
                if (state.TryGetProperty("work", out var workList) && workList.ValueKind == JsonValueKind.Array)
                    foreach (var entry in workList.EnumerateArray())
                        ApplyWork(entry, full: true);
                MinutesOptions = state.TryGetProperty("minutes_options", out var options) ? options.Deserialize<MinutesOptions?>(Json) : null;
                FileJob = state.TryGetProperty("file_job", out var job) ? job.Deserialize<FileWork?>(Json) : null;
                FileJobs = state.TryGetProperty("file_jobs", out var jobs) ? jobs.Deserialize<FileWork[]>(Json) ?? [] : [];
                if (state.GetProperty("session") is { ValueKind: JsonValueKind.Object } current)
                    Open(current);
                break;
            case "session_started": Open(message.GetProperty("session")); break;
            case "session_closed": Leave(); break;
            case "calls":
                Calls = Read<SavedCall[]>(message, "calls");
                ProjectsDamaged = message.TryGetProperty("projects_damaged", out var broken) && broken.ValueKind == JsonValueKind.True;
                break;
            case "session": ReadSession(message.GetProperty("session")); break;
            case "utterance":
                FeedChanging?.Invoke();
                Place(Read<Utterance>(message, "utterance"));
                break;
            case "draft":
                SetDraft(message.GetProperty("track").GetString()!, message.GetProperty("text").GetString()!);
                break;
            case "devices": ReadDevices(message.GetProperty("devices")); break;
            case "notices": Notices = Read<Notice[]>(message, "notices"); break;
            case "recovered": Recovered = Read<RecoveredCall[]>(message, "recovered"); break;
            case "sound_waiting": SoundWaiting = Read<WaitingSound[]>(message, "sound_waiting"); break;
            case "recordings": Recordings = Read<RecordingsFolder>(message, "recordings"); break;
            case "vd_import": VdImport = message.GetProperty("vd_import").Deserialize<VdImport?>(Json); break;
            case "microphone": Microphone = Read<Microphone>(message, "microphone"); break;
            case "microphone_log":
                if (message.TryGetProperty("event", out var name) && name.ValueKind == JsonValueKind.String &&
                    message.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Object)
                    MicrophoneLogged?.Invoke(name.GetString()!, details.Clone());
                return;
            case "outside_log": OutsideLogged?.Invoke(message.Deserialize<Outside>(Json)!); return;
            case "minutes_queue": SetMinutesQueue(Read<MinutesQueueItem[]>(message, "minutes_queue")); break;
            case "minutes_models": MinutesModels = Read<MinutesModel[]>(message, "minutes_models"); break;
            case "minutes_options": MinutesOptions = Read<MinutesOptions>(message, "minutes_options"); break;
            case "file_jobs": FileJobs = message.GetProperty("file_jobs").Deserialize<FileWork[]>(Json) ?? []; break;
            case "call_updated":
                var updated = message.GetProperty("call_updated");
                var named = updated.GetProperty("call").GetString();
                var hasTitle = updated.TryGetProperty("title", out var newTitle);
                var hasKind = updated.TryGetProperty("kind", out var newKind);
                var hasMarked = updated.TryGetProperty("marked", out var newMarked);
                var hasParts = updated.TryGetProperty("parts", out var newParts);
                var hasFrames = updated.TryGetProperty("frames", out var newFrames);
                var hasNoSpeech = updated.TryGetProperty("no_speech", out var newNoSpeech);
                if (Calls != null)
                    Calls = Calls.Select(item => item.Id == named ? item with
                    {
                        Title = hasTitle ? newTitle.GetString() : item.Title,
                        Kind = hasKind ? newKind.GetString() : item.Kind,
                        Marked = hasMarked ? newMarked.GetBoolean() : item.Marked,
                        Parts = hasParts ? RecordingSharesConverter.Read(newParts, Json) : item.Parts,
                        Frames = hasFrames ? newFrames.Deserialize<RecordingFrame[]?>(Json) : item.Frames,
                        NoSpeech = hasNoSpeech ? newNoSpeech.GetString() : item.NoSpeech
                    } : item).ToArray();
                if (Id == named)
                {
                    if (hasTitle) Title = newTitle.GetString();
                    if (hasKind) Kind = newKind.GetString();
                    if (hasMarked) Marked = newMarked.GetBoolean();
                    if (hasNoSpeech) NoSpeech = newNoSpeech.GetString();
                }
                break;
            case "file_job": FileJob = message.GetProperty("file_job").Deserialize<FileWork?>(Json); break;
            case "work": ApplyWork(message.GetProperty("work"), full: false); break;
            case "file_linked":
                var link = message.GetProperty("file_linked");
                var call = link.GetProperty("call").GetString();
                var file = Read<FileWork>(link, "file") with { Call = call };
                if (Calls != null)
                    Calls = Calls.Select(item => item.Id == call ? item with { File = file, FromFile = true } : item).ToArray();
                FileLinked?.Invoke(file);
                break;
            case "reply": Answer(message); return;
            case "meter":
                var levels = message.GetProperty("levels");
                Metered?.Invoke(levels.GetProperty(Tracks.Mic).GetDouble(), levels.GetProperty(Tracks.System).GetDouble());
                return;
            default: return; // A newer core may send messages this client does not know.
        }
        PropertyChanged?.Invoke(this, Everything);
    }

    private void Answer(JsonElement message)
    {
        if (message.GetProperty("id") is not { ValueKind: JsonValueKind.Number } id ||
            !waiting.Remove(id.GetInt32(), out var request))
            return;
        if (snapshotRequests.Remove(id.GetInt32(), out var snapshotCall)) snapshotCalls.Remove(snapshotCall);
        UpdateWorkChanged?.Invoke();
        try
        {
            if (message.GetProperty("ok").GetBoolean())
            {
                message.GetProperty("changed").GetBoolean(); // Every answer says whether something changed.
                request.SetResult(message.Clone());
            }
            else
                request.SetException(new CoreException(message.GetProperty("error").GetProperty("message").GetString()!));
        }
        catch
        {
            // It is no longer among the waiting ones, so nobody else would end it.
            request.TrySetException(new CoreException(Speech.Text("client.processing-has-stopped-restart")));
            throw;
        }
    }

    private void Open(JsonElement session)
    {
        FeedChanging?.Invoke();
        Feed.Clear();
        ChecksWords = false;
        File = null; // Only a recording from a file has it.
        Items = [];
        (Title, Kind, Marked, ReadOnly, Parts, Frames, Loudness) = (null, null, false, false, null, null, null);
        NoSpeech = PreviousText = null;
        LoudnessReady = 1;
        ReadSession(session);
        if (Project)
        {
            foreach (var item in Items)
            {
                var first = true;
                foreach (var utterance in session.GetProperty("utterances").EnumerateArray().Where(u => u.GetProperty("call").GetString() == item.Id))
                    foreach (var part in Read<Part[]>(utterance, "parts"))
                    {
                        Feed.Add(new(utterance.GetProperty("utterance").GetInt32(), utterance.GetProperty("track").GetString()!,
                            item.StartS + part.Start, part, item.Id, item.StartS, first ? item.Title ?? item.Topic ?? Speech.Text("client.recording") : null));
                        first = false;
                    }
                if (first) Feed.Add(new(-1, Tracks.System, item.StartS,
                    new(0, 0, null, item.Error?.Message ?? (item.Missing ? Speech.Text("client.the-recording-is-unavailable") : Speech.Text("client.no-text-yet")), null, "", null, null, false, false, false, false),
                    item.Id, item.StartS, item.Title ?? item.Topic ?? Speech.Text("client.recording")));
            }
        }
        else foreach (var utterance in Read<Utterance[]>(session, "utterances")) Place(utterance);
    }

    private void Leave()
    {
        FeedChanging?.Invoke();
        Feed.Clear();
        ChecksWords = false;
        (Phase, Id, Folder, Past, CanUndo) = (Phase.Idle, null, null, false, false);
        Items = [];
        (Speakers, Minutes, MinuteItems, File) = ([], null, [], null);
        (Title, Kind, Marked, ReadOnly, Parts, Frames, Loudness) = (null, null, false, false, null, null, null);
        NoSpeech = PreviousText = null;
        LoudnessReady = 1;
    }

    private void ReadSession(JsonElement session)
    {
        foreach (var field in session.EnumerateObject())
            switch (field.Name)
            {
                case "id": Id = field.Value.GetString(); break;
                case "past": Past = field.Value.GetBoolean(); break;
                case "file": File = field.Value.Deserialize<FileWork?>(Json); break;
                case "folder": Folder = field.Value.GetString(); break;
                case "phase": Phase = field.Value.GetString() == "save_failed" ? Phase.SaveFailed : Enum.Parse<Phase>(field.Value.GetString()!, ignoreCase: true); break;
                case "elapsed_s": Elapsed = TimeSpan.FromSeconds(field.Value.GetDouble()); break;
                case "lag_s": Lag = field.Value.GetDouble(); break;
                case "second_model": ChecksWords = field.Value.GetBoolean(); break;
                case "speakers_state": SpeakersState = field.Value.GetString()!; break;
                case "speakers": Speakers = field.Value.Deserialize<Speaker[]>(Json)!; break;
                case "stages": Stages = field.Value.Deserialize<Stage[]>(Json)!; break;
                case "written_bytes": WrittenBytes = field.Value.GetInt64(); break;
                case "memory": Memory = field.Value.Deserialize<Memory?>(Json); break;
                case "minutes": Minutes = field.Value.Deserialize<MinutesStatus?>(Json); break;
                case "minutes_items": MinuteItems = field.Value.Deserialize<MinuteItem[]>(Json)!; break;
                case "can_undo": CanUndo = field.Value.GetBoolean(); break;
                case "title": Title = field.Value.GetString(); break;
                case "kind": Kind = field.Value.GetString(); break;
                case "marked": Marked = field.Value.GetBoolean(); break;
                case "read_only": ReadOnly = field.Value.GetBoolean(); break;
                case "parts": Parts = RecordingSharesConverter.Read(field.Value, Json); break;
                case "items": Items = field.Value.Deserialize<SavedCall[]>(Json) ?? []; break;
                case "frames": Frames = field.Value.Deserialize<RecordingFrame[]?>(Json); break;
                case "loudness": Loudness = field.Value.Deserialize<double[]?>(Json); break;
                case "loudness_ready": LoudnessReady = field.Value.GetDouble(); break;
                case "no_speech": NoSpeech = field.Value.GetString(); break;
                case "previous_text": PreviousText = field.Value.GetString(); break;
                case "drafts":
                    foreach (var draft in field.Value.EnumerateObject())
                        SetDraft(draft.Name, draft.Value.GetString()!);
                    break;
            }
    }

    private void SetDraft(string track, string text)
    {
        if (track == Tracks.Mic) MicDraft = text;
        else SystemDraft = text;
    }

    private void ReadDevices(JsonElement devices)
    {
        Microphones = Read<Device[]>(devices, Tracks.Mic);
        Outputs = Read<Device[]>(devices, Tracks.System);
    }

    /// <summary>Adds a phrase by its time, or replaces its rows where they already stand.</summary>
    private void Place(Utterance utterance)
    {
        var order = utterance.Parts[0].Start;
        var rows = utterance.Parts.Select(part => new FeedRow(utterance.Id, utterance.Track, order, part)).ToList();
        var at = 0;
        while (at < Feed.Count && Feed[at].Utterance != utterance.Id) at++;
        var old = 0;
        while (at + old < Feed.Count && Feed[at + old].Utterance == utterance.Id) old++;
        if (old == 0)
            while (at > 0 && Feed[at - 1].Order > order) at--;
        for (var i = 0; i < rows.Count; i++)
            if (i >= old) Feed.Insert(at + i, rows[i]);
            else if (!Feed[at + i].Shows(rows[i])) Feed[at + i] = rows[i];
        for (var i = old - 1; i >= rows.Count; i--) Feed.RemoveAt(at + i);
    }

    private void RequestWorkSnapshot(string call)
    {
        if (snapshotCalls.Contains(call)) return;
        _ = SendWorkSnapshotAsync(call);
    }

    private async Task SendWorkSnapshotAsync(string call)
    {
        try { await Command("work_snapshot", new { call }, snapshotCall: call); }
        catch (CoreException) { }
    }

    private void ApplyWork(JsonElement work, bool full)
    {
        if (work.ValueKind != JsonValueKind.Object) return;
        if (!work.TryGetProperty("call", out var callValue) || callValue.ValueKind != JsonValueKind.String) return;
        if (!work.TryGetProperty("job", out var jobValue) || jobValue.ValueKind != JsonValueKind.String) return;
        var call = callValue.GetString();
        var job = jobValue.GetString();
        if (string.IsNullOrEmpty(call) || job is null || !KnownWorkJobs.Contains(job)) return;
        if (!work.TryGetProperty("seq", out var seqValue) || seqValue.ValueKind != JsonValueKind.Number) return;
        var seq = seqValue.GetInt32();

        var key = (call, job);
        works.TryGetValue(key, out var previous);
        var replace = full || seq == 1 || (previous != null && snapshotCalls.Contains(call) && seq <= previous.Seq);
        if (!replace && seq != (previous?.Seq ?? 0) + 1) RequestWorkSnapshot(call);

        var basis = replace ? null : previous;
        var state = OptionalString(work, "state", basis?.State ?? "") ?? "";
        var reason = OptionalString(work, "reason", null);
        var queue = work.TryGetProperty("queue", out var queueValue) && queueValue.ValueKind == JsonValueKind.Number
            ? queueValue.GetInt32() : basis?.Queue ?? 0;
        var atS = OptionalDouble(work, "at_s", basis?.AtS);
        var durationS = OptionalDouble(work, "duration_s", basis?.DurationS);

        var loudness = basis != null ? (double[])basis.Loudness.Clone() : new double[WorkJob.LoudnessLength];
        var frames = basis != null ? basis.Frames.ToList() : [];
        var speakers = basis != null ? basis.Speakers.ToList() : [];

        int? addedLoudnessFrom = null;
        double[] addedLoudness = [];
        RecordingFrame[] addedFrames = [];
        WorkSpeakerPiece[] addedSpeakers = [];

        if (work.TryGetProperty("add", out var add) && add.ValueKind == JsonValueKind.Object)
        {
            if (add.TryGetProperty("loudness", out var loudnessAdd) && loudnessAdd.ValueKind == JsonValueKind.Object)
            {
                var from = loudnessAdd.TryGetProperty("from", out var fromValue) && fromValue.ValueKind == JsonValueKind.Number
                    ? fromValue.GetInt32() : 0;
                var values = loudnessAdd.TryGetProperty("values", out var valuesValue) && valuesValue.ValueKind == JsonValueKind.Array
                    ? valuesValue.Deserialize<double[]>(Json) ?? [] : [];
                addedLoudnessFrom = from;
                addedLoudness = values;
                if (from >= 0 && from < loudness.Length && values.Length > 0)
                    Array.Copy(values, 0, loudness, from, Math.Min(values.Length, loudness.Length - from));
            }
            if (add.TryGetProperty("frames", out var framesAdd) && framesAdd.ValueKind == JsonValueKind.Array)
            {
                addedFrames = framesAdd.Deserialize<RecordingFrame[]>(Json) ?? [];
                frames.AddRange(addedFrames);
            }
            if (add.TryGetProperty("speakers", out var speakersAdd) && speakersAdd.ValueKind == JsonValueKind.Array)
            {
                addedSpeakers = speakersAdd.EnumerateArray().Select(ReadSpeakerPiece).ToArray();
                speakers.AddRange(addedSpeakers);
            }
        }

        IReadOnlyList<WorkSpeakerPiece>? revisedSpeakers = null;
        if (work.TryGetProperty("revise", out var revise) && revise.ValueKind == JsonValueKind.Object &&
            revise.TryGetProperty("speakers", out var revisedList) && revisedList.ValueKind == JsonValueKind.Array)
        {
            revisedSpeakers = revisedList.EnumerateArray().Select(ReadSpeakerPiece).ToArray();
            speakers.Clear();
            speakers.AddRange(revisedSpeakers);
        }

        var updated = new WorkJob(call, job, state, reason, queue, atS, durationS, seq,
            loudness, frames.ToArray(), speakers.ToArray());
        works[key] = updated;
        WorkChanged?.Invoke(this, new WorkUpdate(updated, addedLoudnessFrom, addedLoudness, addedFrames, addedSpeakers,
            revisedSpeakers));
    }

    private static string? OptionalString(JsonElement obj, string name, string? fallback) =>
        obj.TryGetProperty(name, out var value)
            ? value.ValueKind == JsonValueKind.String ? value.GetString() : null
            : fallback;

    private static double? OptionalDouble(JsonElement obj, string name, double? fallback) =>
        obj.TryGetProperty(name, out var value)
            ? value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null
            : fallback;

    private static WorkSpeakerPiece ReadSpeakerPiece(JsonElement piece)
    {
        if (piece.ValueKind != JsonValueKind.Object)
            return new(0, 0, null, null, WorkSigns.Unknown);
        var start = piece.TryGetProperty("start_s", out var startValue) && startValue.ValueKind == JsonValueKind.Number
            ? startValue.GetDouble() : 0;
        var end = piece.TryGetProperty("end_s", out var endValue) && endValue.ValueKind == JsonValueKind.Number
            ? endValue.GetDouble() : 0;
        int? speaker = piece.TryGetProperty("speaker", out var speakerValue) && speakerValue.ValueKind == JsonValueKind.Number
            ? speakerValue.GetInt32() : null;
        var speakers = piece.TryGetProperty("speakers", out var speakersValue) && speakersValue.ValueKind == JsonValueKind.Array
            ? speakersValue.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Number).Select(item => item.GetInt32()).ToArray()
            : null;
        var sign = piece.TryGetProperty("sign", out var signValue) && signValue.ValueKind == JsonValueKind.String
            ? WorkSigns.Normalize(signValue.GetString()) : WorkSigns.Unknown;
        return new(start, end, speaker, speakers, sign);
    }

    private static T Read<T>(JsonElement parent, string name) => parent.GetProperty(name).Deserialize<T>(Json)!;
}
