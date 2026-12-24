using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>The file being transcribed, as both windows see it.</summary>
internal sealed class FileDesk
{
    public IReadOnlyList<string> LastImported { get; private set; } = [];
    /// <summary>The folder they came from, if it was one folder.</summary>
    public string? LastFolder { get; private set; }
    private readonly CallClient client;
    private readonly Func<string?> refusal;
    private readonly HashSet<(string? Call, string? State)> dismissed = [];
    private (string? Call, string? State) seen;
    private (string Call, long At)? stopped;
    private FileWork? found;

    /// <param name="refusal">Why files cannot be accepted now, or null.</param>
    public FileDesk(CallClient client, Func<string?> refusal)
    {
        (this.client, this.refusal) = (client, refusal);
        client.PropertyChanged += (_, _) => Follow();
        client.FileLinked += work =>
        {
            dismissed.RemoveWhere(item => item.Call == work.Call);
            found = work.State == "done" ? null : work;
        };
    }

    /// <summary>The user has put a message away in one of the windows.</summary>
    public event Action? Changed;

    private void Follow()
    {
        var now = (client.FileJob?.Call, client.FileJob?.State);
        if (now == seen || client.CoreLost) return;
        seen = now;
        if (now.State is "running" or "waiting")
        {
            dismissed.RemoveWhere(item => item.Call == now.Call);
            if (found?.Call == now.Call) found = null;
        }
    }

    public static string Name(FileWork work) => work.Name ?? work.Source?.Name ?? Speech.Of("Файл", "File");

    /// <summary>A file as the list knows it, with the progress that has come since.</summary>
    public FileWork? Of(string call, FileWork? file) =>
        file == null ? null : Job(call) is { } job ? job with { Source = file.Source } : file with { Call = call };

    /// <summary>The newest state of a file of this core.</summary>
    public FileWork? Job(string call) =>
        client.FileJobs.LastOrDefault(job => job.Call == call) ?? (client.FileJob is { } last && last.Call == call ? last : null);

    /// <summary>What to tell under a window. The shown recording itself matters only to the window where it is read.</summary>
    public FileWork? Subject(bool reading, FileError? playback)
    {
        if (client.CoreLost) return null;
        var job = client.FileJob is { } work && !dismissed.Contains((work.Call, work.State)) ? work : null;
        var shown = reading && client.Id is { } id ? Of(id, client.File) : null;
        if (shown?.Source is { Error: null } source && playback is { Code: not "format" })
            shown = shown with { Source = source with { Error = playback } };
        if (job != null && job.Call != shown?.Call)
            return Of(job.Call!, client.Calls?.FirstOrDefault(call => call.Id == job.Call)?.File) ?? job;
        if (shown == null && client.FileJob == null) shown = found;
        if (shown == null || dismissed.Contains((shown.Call, shown.State))) return null;
        return shown.State != "done" || shown.Error != null || FileText.Silent(shown, playback) != null ? shown : null;
    }

    public void Dismiss(FileWork work)
    {
        dismissed.Add((work.Call, work.State));
        Changed?.Invoke();
    }

    /// <summary>Names the window has not given to the core are told together with the rest.</summary>
    public async Task<ImportOutcome> ImportAsync(FileChoice choice)
    {
        if (refusal() is { } why) throw new CoreException(why);
        var result = await client.ImportFilesAsync(choice.Taken);
        LastImported = result.Select(item => item.Call ?? item.Same).OfType<string>().Distinct().ToArray();
        LastFolder = choice.Folder;
        return FileText.Outcome(result, choice.Refused, choice.Skipped);
    }

    public Task FindAsync(string call, string path) => client.RelinkFileAsync(call, path);

    public Task StopAsync(string call, long now)
    {
        stopped = (call, now);
        return client.PauseFileAsync(call);
    }

    public Task ContinueAsync(string call, long now, uint doubleClickTime) =>
        stopped is { } stop && stop.Call == call && now - stop.At <= doubleClickTime
            ? Task.CompletedTask : client.ResumeFileAsync(call);

    public void Forget(string call)
    {
        if (found?.Call != call) return;
        found = null;
        Changed?.Invoke();
    }
}
