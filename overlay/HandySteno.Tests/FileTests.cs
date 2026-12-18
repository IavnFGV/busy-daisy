using System.IO;
using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

/// <summary>Recordings made from a file on the disk.</summary>
public sealed class FileTests
{
    private static FileWork Work(string state, string stage = "speech", double ready = 80, double? whole = 300, string? error = null, FileSource? source = null) =>
        new(state, stage, ready, whole, error == null ? null : new(error, "Сбой."), source, "a");

    private static FileSource Lost(string code) => new("talk.mp4", null, new(code, "Файл недоступен."));

    private static string Job(string state, string stage = "speech") => $$$"""
        {"type":"file_job","file_job":{"call":"a","name":"talk.mp4","state":"{{{state}}}","stage":"{{{stage}}}","processed_s":80.5,"duration_s":300,"error":null}}
        """;

    private const string Calls = """
        {"type":"calls","calls":[{"id":"a","started":"2026-12-17T10:00:00","length_s":300,"bytes":9,"sound":0,"minutes":false,"away":false,"topic":null,"words":null,
         "file":{"state":"paused","stage":"speech","processed_s":10,"duration_s":300,"error":null,"source":{"name":"talk.mp4","path":"C:\\talk.mp4","error":null,"size":42,"mtime_ns":10000000000}}}]}
        """;

    private static async Task<CallClient> After(params string[] lines)
    {
        var core = new MinutesTests.Core();
        var client = new CallClient(core);
        foreach (var line in lines) core.Say(line.ReplaceLineEndings(""));
        core.End();
        await client.RunAsync();
        Assert.Null(client.Broken);
        return client;
    }

    [Fact]
    public async Task ReadsTheProgressAndTheSourceOfTheShownRecording()
    {
        var client = await After(Calls, Job("running"),
            """{"type":"session","session":{"file":{"state":"done","stage":"done","processed_s":300,"duration_s":300,"error":null,"source":{"name":"talk.mp4","path":null,"error":{"code":"missing","message":"Нет."}}}}}""");
        Assert.Equal(("a", "running", 80.5, 300.0), (client.FileJob!.Call, client.FileJob.State, client.FileJob.ProcessedS, client.FileJob.DurationS));
        Assert.Equal("talk.mp4", client.FileJob.Name);
        Assert.Equal(("talk.mp4", "missing"), (client.File!.Source!.Name, client.File.Source.Error!.Code));
        Assert.Equal(@"C:\talk.mp4", client.Calls![0].File!.Source!.Path);
        Assert.Equal((42L, 10_000_000_000L), (client.Calls[0].File!.Source!.Size, client.Calls[0].File!.Source!.MtimeNs));
        client = await After(Job("done"), """{"type":"file_job","file_job":null}""");
        Assert.Null(client.FileJob);
    }

    [Fact]
    public async Task SendsCommandsAboutFiles()
    {
        var core = new MinutesTests.Core();
        var client = new CallClient(core);
        var running = client.RunAsync();
        await client.ImportFileAsync(@"C:\a.mp4");
        await client.PauseFileAsync("a");
        await client.ResumeFileAsync("a");
        await client.RelinkFileAsync("a", @"D:\a.mp4");
        await client.MarkMeAsync(2);
        core.End();
        await running;
        Assert.Equal(["import_file", "pause_file", "resume_file", "relink_file", "mark_file_me"], core.Sent.Select(sent => sent.GetProperty("command").GetString()));
        var args = core.Sent.Select(sent => sent.GetProperty("args")).ToList();
        Assert.Equal((@"C:\a.mp4", "a", @"D:\a.mp4", 2), (args[0].GetProperty("path").GetString(), args[3].GetProperty("call").GetString(),
            args[3].GetProperty("path").GetString(), args[4].GetProperty("speaker").GetInt32()));
    }

    [Fact]
    public void ArchiveRefreshWaitsForVisiblePageAndEndOfRecording()
    {
        var refresh = new ArchiveRefresh();
        Assert.False(refresh.Take(false, false, "archive", "a", "running"));
        Assert.False(refresh.Take(true, true, "archive", "a", "done"));
        Assert.True(refresh.Take(true, false, "archive", "a", "done"));
        Assert.False(refresh.Take(true, false, "archive", "a", "done"));
        refresh.Pending = true;
        Assert.False(refresh.Take(true, false, "archive", "b", "running"));
        refresh.Pending = false;
        Assert.True(refresh.Take(true, false, "archive", "b", "running"));
    }

    [Fact]
    public async Task ASecondActivationCannotResumeTheFileJustStopped()
    {
        var core = new MinutesTests.Core();
        var client = new CallClient(core);
        var desk = new FileDesk(client, () => null);
        var running = client.RunAsync();
        await desk.StopAsync("a", now: 1000);
        await desk.ContinueAsync("a", now: 1100, doubleClickTime: 500);
        await desk.ContinueAsync("b", now: 1200, doubleClickTime: 500);
        await desk.ContinueAsync("a", now: 1600, doubleClickTime: 500);
        core.End();
        await running;
        Assert.Equal(["pause_file", "resume_file", "resume_file"], core.Sent.Select(sent => sent.GetProperty("command").GetString()));
        Assert.Equal(["a", "b", "a"], core.Sent.Select(sent => sent.GetProperty("args").GetProperty("call").GetString()));
    }

    [Fact]
    public void InsertingAnArchiveRowKeepsThePartiallyVisibleRecordingInPlace()
    {
        var anchor = ArchiveAnchor.Capture([("a", -70, 50), ("b", -20, 50), ("c", 30, 50)], 150);
        Assert.Equal(new ArchiveAnchor("b", -20), anchor);
        Assert.Equal(150d, anchor!.Value.RestoreOffset(offset: 100, rowTop: 30));
    }

    [Fact]
    public async Task ResultIsOfferedUntilItIsPutAway()
    {
        var client = await After(Calls, Job("running"));
        var desk = new FileDesk(client, () => null);
        Assert.Null(desk.Subject(reading: false, playback: null));

        var core = new MinutesTests.Core();
        client = new CallClient(core);
        desk = new FileDesk(client, () => "Нельзя.");
        var running = client.RunAsync();
        core.Say(Job("done", "done").ReplaceLineEndings(""));
        await WaitForJob(client);
        var work = desk.Subject(reading: false, playback: null)!;
        Assert.Equal(("done", "talk.mp4"), (work.State, FileDesk.Name(work)));
        Assert.Equal("done", desk.Of("a", Work("paused"))!.State);
        Assert.Null(client.Calls);
        desk.Dismiss(work);
        Assert.Null(desk.Subject(reading: false, playback: null));
        Assert.Equal("Нельзя.", (await Assert.ThrowsAsync<CoreException>(() => desk.ImportAsync(new([@"C:\a.mp4"], [])))).Message);
        Assert.Empty(core.Sent);
        core.End();
        await running;
    }

    [Fact]
    public async Task FoundFileCanStillBeContinuedWithoutListingTheArchive()
    {
        var core = new MinutesTests.Core();
        var client = new CallClient(core);
        var desk = new FileDesk(client, () => null);
        var running = client.RunAsync();
        core.Say(Job("paused").ReplaceLineEndings(""));
        await WaitForJob(client);
        var absent = desk.Subject(reading: false, playback: null)!;
        Assert.True(FileText.CanFind(absent));
        desk.Dismiss(absent);
        var linked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.FileLinked += _ => linked.SetResult();
        await desk.FindAsync("a", @"D:\talk.mp4");
        core.Say("""{"type":"file_job","file_job":null}""");
        core.Say("""{"type":"file_linked","file_linked":{"call":"a","file":{"state":"paused","stage":"speech","processed_s":10,"duration_s":300,"error":null,"source":{"name":"talk.mp4","path":"D:\\talk.mp4","error":null}}}}""");
        await linked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var work = desk.Subject(reading: false, playback: null)!;
        Assert.Equal(("a", @"D:\talk.mp4", FileAction.Continue), (work.Call, work.Source!.Path, FileText.Action(work)));
        Assert.Equal(["relink_file"], core.Sent.Select(sent => sent.GetProperty("command").GetString()));
        Assert.Null(client.Calls);
        core.End();
        await running;
    }

    private static async Task WaitForJob(CallClient client)
    {
        for (var i = 0; i < 200 && client.FileJob == null; i++) await Task.Delay(10);
        Assert.NotNull(client.FileJob);
    }

    [Fact]
    public void SuitableFilesAreTakenAndTheOthersNamed()
    {
        var choice = FileText.Choose([@"C:\a.MP4", @"C:\b.wav", @"C:\Смета.xlsx"], _ => false, _ => throw new InvalidOperationException());
        Assert.Equal([@"C:\a.MP4", @"C:\b.wav"], choice.Taken);
        Assert.Equal(["Смета.xlsx"], choice.Refused);
        Assert.Equal((null, null, 0), (choice.Problem, choice.Folder, choice.Skipped));
        foreach (var (paths, folder, word) in new[]
                 { (new string[0], false, "не файл"), (["a"], true, "В папке нет записей"), (["a.docx"], false, "MP4, MKV"), (["a"], false, "не читает"),
                   (["a.docx", "b.txt"], false, "Ни один") })
        {
            choice = FileText.Choose(paths, _ => folder, _ => new([], []));
            Assert.Empty(choice.Taken);
            Assert.Contains(word, choice.Problem);
        }
    }

    [Fact]
    public void AFolderGivesItsRecordingsAndItsName()
    {
        bool IsFolder(string path) => !Path.HasExtension(path);
        FolderContents Read(string _) => new([@"C:\Курс\1.mp4", @"C:\Курс\Ещё\2.mp3", @"C:\Курс\план.docx"], ["Закрытая"]);
        var choice = FileText.Choose([@"C:\Курс\"], IsFolder, Read);
        Assert.Equal([@"C:\Курс\1.mp4", @"C:\Курс\Ещё\2.mp3"], choice.Taken);
        Assert.Equal(["Закрытая"], choice.Refused);
        Assert.Equal(("Курс", 1), (choice.Folder, choice.Skipped));

        // Together with something else the folder does not name the project, and no file goes twice.
        choice = FileText.Choose([@"C:\Курс", @"C:\Курс\1.mp4"], IsFolder, Read);
        Assert.Null(choice.Folder);
        Assert.Equal(2, choice.Taken.Count);

        choice = FileText.Choose([@"C:\Курс"], IsFolder, _ => new(Enumerable.Range(0, 501).Select(i => $"{i}.mp4").ToArray(), []));
        Assert.Empty(choice.Taken);
        Assert.Contains("501", choice.Problem);
        choice = FileText.Choose([@"C:\Курс"], IsFolder, _ => new([], ["Закрытая"]));
        Assert.Contains("Закрытая", choice.Problem);
    }

    [Fact]
    public void AFolderIsReadWithSubfolders()
    {
        var root = Directory.CreateTempSubdirectory("steno-folder-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "a", "b"));
            foreach (var name in new[] { "1.mp4", @"a\2.mp4", @"a\b\3.txt" }) File.WriteAllText(Path.Combine(root, name), "");
            var inside = FolderContents.Read(root);
            Assert.Equal(["1.mp4", @"a\2.mp4", @"a\b\3.txt"], inside.Files.Select(path => Path.GetRelativePath(root, path)).Order());
            Assert.Empty(inside.Unread);
            Assert.Equal(["нет"], FolderContents.Read(Path.Combine(root, "нет")).Unread);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>The window must not offer what the core refuses, or hide what it can read.</summary>
    [Fact]
    public void FormatsAreThoseOfTheCore()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "core", "file_audio.py"))) root = Path.GetDirectoryName(root)!;
        var known = File.ReadLines(Path.Combine(root, "core", "file_audio.py")).Where(line => line.Contains("'.mp4'") || line.Contains("'.wav'"))
            .SelectMany(line => System.Text.RegularExpressions.Regex.Matches(line, @"'\.(\w+)'").Select(match => match.Groups[1].Value)).Distinct().Order();
        Assert.Equal(known, FileText.Formats.Select(format => format.ToLowerInvariant()).Order());
        Assert.Contains("*.webm;", FileText.Filter);
    }

    [Fact]
    public void ProgressIsToldInWords()
    {
        Assert.Equal("Распознано 1:20 из 5:00", FileText.Status(Work("running")));
        Assert.Equal("Распознано 1:20", FileText.Status(Work("running", whole: null)));
        Assert.Equal("Готовимся распознавать", FileText.Status(Work("running", ready: 0)));
        Assert.Equal("Текст готов, различаем собеседников", FileText.Status(Work("running", "speakers")));
        Assert.Equal("Ждёт конца звонка. Распознано 1:20 из 5:00.", FileText.Status(Work("waiting")));
        Assert.Equal("Остановлено. Распознано 1:20 из 5:00.", FileText.Status(Work("paused")));
        Assert.Equal("Остановлено. Распознано 1:20 из 5:00. Файл недоступен.", FileText.Status(Work("paused", source: Lost("missing"))));
        Assert.Equal("Сбой. Распознано 1:20 из 5:00.", FileText.Status(Work("failed", error: "codec")));
        Assert.Equal("Расшифровка готова", FileText.Status(Work("done", "done")));
        Assert.Equal("Текст готов, но собеседников различить не удалось", FileText.Status(Work("done", "done", error: "speakers")));
        Assert.Equal((80 / 300.0, null, null), (FileText.Share(Work("running")), FileText.Share(Work("running", whole: null)), FileText.Share(Work("done", "done"))));
    }

    [Fact]
    public void ButtonsFollowTheState()
    {
        Assert.Equal(FileAction.Stop, FileText.Action(Work("running")));
        Assert.Equal(FileAction.Stop, FileText.Action(Work("waiting")));
        Assert.Equal(FileAction.Continue, FileText.Action(Work("paused")));
        Assert.Equal(FileAction.Continue, FileText.Action(Work("failed", error: "processing")));
        Assert.Equal(FileAction.None, FileText.Action(Work("failed", error: "no_audio")));
        Assert.Equal(FileAction.None, FileText.Action(Work("done", "done")));
        Assert.Equal(FileAction.Find, FileText.Action(Work("paused", source: Lost("missing"))));
        Assert.Equal(FileAction.Find, FileText.Action(Work("done", "done", source: Lost("different_file"))));
        Assert.Equal(FileAction.Continue, FileText.Action(Work("paused", source: Lost("offline"))));
        Assert.True(FileText.CanFind(Work("paused", source: Lost("offline"))));
        Assert.True(FileText.CanFind(Work("done", source: Lost("offline"))));
        Assert.Equal(FileAction.None, FileText.Action(Work("done", source: Lost("offline"))));
        Assert.False(FileText.CanFind(Work("running", source: Lost("offline"))));
        Assert.True(FileText.CanFind(Work("failed", error: "offline")));
    }

    [Fact]
    public void SilenceIsExplained()
    {
        Assert.Null(FileText.Silent(Work("done"), playback: null));
        Assert.Null(FileText.Silent(Work("done"), new("format", "")));
        Assert.Contains("переехал", FileText.Silent(Work("done", source: Lost("missing")), playback: null));
        Assert.Contains("облаке", FileText.Silent(Work("done", source: Lost("offline")), playback: null));
        Assert.Contains("Файл недоступен.", FileText.Silent(Work("done", source: Lost("unreadable")), playback: null));
    }

    [Fact]
    public void ListSpeaksAboutTheFile()
    {
        var now = new DateTime(2026, 12, 17, 12, 0, 0);
        var call = new SavedCall("a", now, 300, 9, false, false, null, null, 0, Work("done", source: new("talk.mp4", "C:\\talk.mp4", null)));
        Assert.Equal("talk.mp4", CallsText.Name(call, now));
        Assert.Equal("Из файла, сегодня, 12:00, 5 мин", CallsText.Facts(call, false, now));
        Assert.EndsWith("Сам исходный файл останется на своём месте.", CallsText.Deleting(call));
        Assert.DoesNotContain("Звук", CallsText.Deleting(call));
        Assert.StartsWith("Звук, текст и протокол", CallsText.Deleting(call with { File = null }));
    }

    [Fact]
    public async Task CloudImportUsesImportTextWithoutFileDetails()
    {
        var client = await After("""{"type":"calls","calls":[{"id":"a","started":"2026-12-17T10:00:00","length_s":0,"bytes":9,"sound":0,"minutes":false,"away":true,"from_file":true}]}""");
        var call = Assert.Single(client.Calls!);
        Assert.Null(call.File);
        var facts = CallsText.Facts(call, false, call.Started);
        Assert.StartsWith("Из файла", facts);
        Assert.DoesNotContain("звука уже нет", facts);
        Assert.StartsWith("Текст и протокол", CallsText.Deleting(call));
    }
}
