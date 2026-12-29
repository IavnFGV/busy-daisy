using System.IO;
using BusyGarden.Support;
using System.Text.Json;
using System.Threading.Channels;
using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

/// <summary>The list of recordings, opening several files and the flight of the ring into the player.</summary>
public sealed class RecordingsListTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 15, 0, 0); // A Friday.

    private static SavedCall Call(string id, DateTime started, string? kind = null, bool marked = false, bool file = false,
        string? title = null, IReadOnlyList<SpeakerShare>? parts = null, IReadOnlyList<RecordingFrame>? frames = null, bool away = false) =>
        new(id, started, 300, 9, false, away, null, null, 0, null, file, title, kind, marked, parts, frames);

    private static FileWork Work(string state, string stage = "speech", double ready = 80, double? whole = 300, double? progress = null) =>
        new(state, stage, ready, whole, null, null, "a", "talk.mp4", progress);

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
    public async Task ReadsNamesKindsSharesAndFramesOfRecordings()
    {
        var client = await After("""
            {"type":"calls","calls":[
             {"id":"a","started":"2026-12-17T10:00:00","length_s":300,"bytes":9,"sound":0,"minutes":false,"away":false,"topic":null,"words":null,
              "from_file":true,"title":"Лекция","kind":"video","marked":true,"parts":[[1,0.5],[null,0.2],[0,0.3]],
              "frames":[{"file":"frames/1.jpg","at_s":12.5,"cover":false},{"file":"frames/2.jpg","at_s":40,"cover":true}]},
             {"id":"b","started":"2026-12-16T10:00:00","length_s":60,"bytes":9,"sound":9,"minutes":true,"away":false,"topic":"Планёрка","words":null}]}
            """);
        var (a, b) = (client.Calls![0], client.Calls[1]);
        Assert.Equal(("Лекция", "video", true), (a.Title, a.Kind, a.Marked));
        Assert.Equal([new SpeakerShare(1, .5), new SpeakerShare(null, .2), new SpeakerShare(0, .3)], a.Parts);
        Assert.Equal(new RecordingFrame("frames/2.jpg", 40, true), a.Frames![1]);
        Assert.True(a.Call);
        // An older core says nothing: a call of this program stays a call.
        Assert.Equal((null, null, Kinds.Call, true), (b.Kind, b.Parts, b.Sort, b.Call));
    }

    [Fact]
    public async Task FollowsTheQueueRenamesAndTheReadOnlyText()
    {
        var client = await After(
            """{"type":"snapshot","state":{"processing":"local","devices":{"mic":[],"system":[]},"notices":[],"session":null,"file_job":null,"file_jobs":[]}}""",
            """{"type":"calls","calls":[{"id":"a","started":"2026-12-17T10:00:00","length_s":0,"bytes":9,"sound":0,"minutes":false,"away":false,"topic":null,"words":null,"from_file":true,"title":"talk","kind":"audio","marked":false}]}""",
            """{"type":"file_jobs","file_jobs":[{"call":"a","name":"talk.mp4","state":"running","stage":"speech","processed_s":30,"duration_s":300,"progress":10,"error":null},{"call":"b","name":"b.mp3","state":"waiting","stage":"loading","processed_s":0,"duration_s":null,"progress":null,"error":null,"stages":[{"id":"speech","state":"ready","done":0,"total":0},{"id":"text","state":"loading","done":2,"total":5}]}]}""",
            """{"type":"session_started","session":{"id":"a","past":true,"phase":"done","elapsed_s":30,"utterances":[],"title":"talk","kind":"audio","marked":false,"read_only":true,"parts":null,"frames":[],"loudness":[0.1,0.9]}}""",
            """{"type":"call_updated","call_updated":{"call":"a","title":"Интервью","kind":"audio","marked":true}}""");
        Assert.Equal(2, client.FileJobs.Count);
        Assert.Equal((10.0, "waiting"), (client.FileJobs[0].Progress!.Value, client.FileJobs[1].State));
        Assert.True(client.ReadOnly);
        Assert.Equal([0.1, 0.9], client.Loudness);
        Assert.Equal(("Интервью", true), (client.Title, client.Marked));
        Assert.Equal(("Интервью", true), (client.Calls![0].Title, client.Calls[0].Marked));
        var desk = new FileDesk(client, () => null);
        Assert.Equal("running", desk.Of("a", client.Calls[0].File ?? Work("paused"))!.State);
        Assert.Equal("waiting", desk.Job("b")!.State);
        Assert.Null(client.FileJobs[0].Stages);
        Assert.Equal(("text", "loading", 2, 5), (client.FileJobs[1].Stages![1].Id, client.FileJobs[1].Stages![1].State, client.FileJobs[1].Stages![1].Done, client.FileJobs[1].Stages![1].Total));
    }

    [Fact]
    public async Task ReadsLoudnessProgressAndResetsBetweenSessions()
    {
        const string opened = """{"type":"session_started","session":{"id":"a","utterances":[],"loudness":[0.1,0],"loudness_ready":0.5}}""";
        const string updated = """{"type":"session","session":{"loudness":[0.1,0.9],"loudness_ready":1}}""";
        var partial = await After(opened);
        Assert.Equal(0.5, partial.LoudnessReady);
        Assert.Equal([0.1, 0], partial.Loudness);
        var complete = await After(opened, updated);
        Assert.Equal(1, complete.LoudnessReady);
        Assert.Equal([0.1, 0.9], complete.Loudness);
        var older = await After(opened, """{"type":"session_started","session":{"id":"b","utterances":[]}}""");
        Assert.Equal(1, older.LoudnessReady);
    }

    [Fact]
    public async Task ImportsSeveralFilesAndReadsEachAnswer()
    {
        var core = new Answering("""
            {"ok":true,"changed":true,"files":[{"path":"C:\\a.mp4","changed":true,"call":"20261218-1"},
             {"path":"C:\\b.mp4","changed":false,"same":"20261201-1"},{"path":"C:\\c.mp4","changed":false,"error":{"code":"no_audio","message":"Нет звука."}}]}
            """);
        var client = new CallClient(core);
        var running = client.RunAsync();
        var files = await client.ImportFilesAsync([@"C:\a.mp4", @"C:\b.mp4", @"C:\c.mp4"]);
        await client.RenameCallAsync("a", "Новое");
        await client.MarkCallAsync("a", true);
        core.End();
        await running;
        Assert.Equal(("20261218-1", "20261201-1", "no_audio"), (files[0].Call, files[1].Same, files[2].Error!.Code));
        Assert.Equal(["import_files", "rename_call", "mark_call"], core.Sent.Select(sent => sent.GetProperty("command").GetString()));
        Assert.Equal(3, core.Sent[0].GetProperty("args").GetProperty("paths").GetArrayLength());
        Assert.Equal(("Новое", true), (core.Sent[1].GetProperty("args").GetProperty("title").GetString(),
            core.Sent[2].GetProperty("args").GetProperty("marked").GetBoolean()));
    }

    [Fact]
    public void OneFileOpensAKnownOneIsToldSeveralGoToTheList()
    {
        var made = new ImportedFile(@"C:\a.mp4", true, "x");
        var same = new ImportedFile(@"C:\b.mp4", false, Same: "old");
        var bad = new ImportedFile(@"C:\c.mp4", false, Error: new("no_audio", "В этом файле нет звука."));
        Assert.Equal(new ImportOutcome("x", false, null, null), FileText.Outcome([made], []));
        Assert.Equal(new ImportOutcome("old", true, null, "Этот файл уже открывали"), FileText.Outcome([same], []));
        Assert.Equal(new ImportOutcome(null, false, null, "В этом файле нет звука."), FileText.Outcome([bad], []));
        Assert.Equal("Добавлено: 3 файла. Распознаем по очереди. Не подошёл: Смета.xlsx",
            FileText.Outcome([made, made with { Call = "y" }, made with { Call = "z" }], ["Смета.xlsx"]).Strip);
        Assert.Equal("Добавлено: 1 файл. Распознаем по очереди. Уже открывали: b.mp4. Не подошли: c.mp4, d.txt",
            FileText.Outcome([made, same, bad], ["d.txt"]).Strip);
        Assert.Equal("Ни один файл не подошёл: c.mp4, d.txt.", FileText.Outcome([bad], ["d.txt"]).Notice);

        var away = new ImportedFile(@"C:\e.mp4", false, Error: new("offline", "Файл хранится только в облаке."));
        Assert.Equal("Добавлено: 1 файл. Распознаем по очереди. Только в облаке, сначала скачайте: e.mp4, e.mp4, e.mp4 и ещё 2. Не аудио и не видео: 2 файла",
            FileText.Outcome([made, away, away, away, away, away], [], 2).Strip);
        Assert.Equal("Только в облаке, сначала скачайте: e.mp4, e.mp4.", FileText.Outcome([away, away], []).Notice);
    }

    [Fact]
    public void FiltersShowCallsVideosAndSound()
    {
        var calls = new[]
        {
            Call("call", Now, Kinds.Call), Call("video", Now, Kinds.Video, file: true), Call("marked", Now, Kinds.Video, marked: true, file: true),
            Call("audio", Now, Kinds.Audio, file: true), Call("old file", Now, file: true),
        };
        string[] Shown(ShelfFilter filter) => calls.Where(call => Shelf.Fits(call, filter)).Select(call => call.Id).ToArray();
        Assert.Equal(["call", "marked"], Shown(ShelfFilter.Calls));
        Assert.Equal(["video", "marked"], Shown(ShelfFilter.Video));
        Assert.Equal(["audio", "old file"], Shown(ShelfFilter.Sound));
        Assert.Equal(5, Shown(ShelfFilter.All).Length);
        Assert.Equal(RaySignForm.Phone, Shelf.Form(calls[2]));
        Assert.Equal(RaySignForm.Camera, Shelf.Form(calls[1]));
        Assert.Equal(RaySignForm.Speaker, Shelf.Form(calls[4]));
    }

    [Fact]
    public void RecordingsAreGroupedByDaysNewestFirst()
    {
        var calls = new[]
        {
            Call("20261210-1", new(2026, 12, 10, 9, 0, 0)), Call("20261218-1", new(2026, 12, 18, 9, 0, 0)),
            Call("20261218-2", new(2026, 12, 18, 14, 0, 0)), Call("20261217-1", new(2026, 12, 17, 9, 0, 0)),
            Call("20261215-1", new(2026, 12, 15, 9, 0, 0)), Call("20261120-1", new(2026, 11, 20, 9, 0, 0)),
            Call("20251120-1", new(2025, 11, 20, 9, 0, 0)), Call("video", new(2026, 12, 18, 10, 0, 0), Kinds.Video, file: true),
        };
        var days = Shelf.Group(calls, ShelfFilter.All, Now);
        Assert.Equal(["Сегодня", "Вчера", "На этой неделе", "На прошлой неделе", "Ноябрь", "Ноябрь 2025"], days.Select(day => day.Name));
        Assert.Equal(["20261218-2", "video", "20261218-1"], days[0].Calls.Select(call => call.Id));
        Assert.Equal(["Сегодня"], Shelf.Group(calls, ShelfFilter.Video, Now).Select(day => day.Name));
        Assert.Empty(Shelf.Group(calls, ShelfFilter.Sound, Now));
    }

    [Fact]
    public void RowsSpeakOfTheirNameKindLengthAndState()
    {
        Assert.Equal("Лекция", Shelf.Title(Call("a", Now, Kinds.Video, file: true, title: "Лекция")));
        Assert.Equal("talk", Shelf.Title(Call("a", Now, file: true) with { File = Work("done") with { Source = new("talk.mp4", null, null) } }));
        Assert.Equal("Звонок", Shelf.Title(Call("a", Now)));
        Assert.Equal("Планёрка", Shelf.Title(Call("a", Now) with { Topic = "Планёрка" }));
        Assert.Equal("14:20, видео, 5 минут", Shelf.Meta(Call("a", new(2026, 12, 18, 14, 20, 0), Kinds.Video), null, Now));
        Assert.Equal("20 ноября, 9:00, звонок, 5 минут", Shelf.Meta(Call("a", new(2026, 11, 20, 9, 0, 0)), null, Now));
        Assert.Equal("14:20, звук, 33 минуты", Shelf.Meta(Call("a", new(2026, 12, 18, 14, 20, 0), Kinds.Audio) with { LengthS = 0 }, Work("running", whole: 1980), Now));
        Assert.Equal(["12 секунд", "1 минута 34 секунды", "1 минута", "33 минуты", "48 минут", "1 ч 6 мин", "2 ч", ""],
            new[] { 12, 94, 60, 1980, 2880, 3960, 7200, 0 }.Select(Shelf.Length));
        Assert.Equal("Распознаётся, 44%", Shelf.State(Work("running", progress: 44.9)));
        Assert.Equal("Распознаётся, 26%", Shelf.State(Work("running")));
        Assert.Equal("Распознано 1:20", Shelf.State(Work("running", whole: null)));
        Assert.Equal(["Ждёт очереди", "Ждёт конца звонка", "Загружаем модели", "Разбираемся, кто говорит", "Остановлено на 26%", "Не распозналось", ""],
            new[] { Shelf.State(Work("waiting")), Shelf.State(Work("waiting"), call: true), Shelf.State(Work("running", "loading")),
                Shelf.State(Work("running", "speakers")), Shelf.State(Work("paused")), Shelf.State(Work("failed")), Shelf.State(Work("done", "done")) });
        Assert.Equal("Разбираемся, кто говорит, 37%", Shelf.State(Work("running", "speakers", progress: 37.8)));
        Assert.Equal(.37, Shelf.Filled(Work("running", "speakers", progress: 37.8)), 3);
        Assert.Equal(0, Shelf.Filled(Work("running", "speakers")));
        Assert.Null(Shelf.Percent(Work("paused", "speakers", progress: 37.8)));
        Assert.Equal(.97, Shelf.Filled(Work("paused", "speakers", progress: 37.8)));
    }

    [Fact]
    public void RingFillsUpWhileWorkingAndTakesTheColorsOfSpeakers()
    {
        var working = Shelf.Sign(Call("a", Now), Work("running", progress: 40));
        Assert.Equal((48, .4, true, false), (working.Count, working.Progress!.Value, working.Working, working.Failed));
        Assert.True(Shelf.Sign(Call("a", Now), Work("failed")).Failed);
        Assert.Equal(0d, Shelf.Sign(Call("a", Now), Work("waiting", ready: 0)).Progress);
        var done = Shelf.Sign(Call("a", Now, parts: [new(1, 2), new(null, 1), new(2, 0)]), Work("done", "done"));
        Assert.Equal((24, (double?)null), (done.Count, done.Progress));
        Assert.Equal([new RaySpeakerPart(1, 2 / 3.0), new RaySpeakerPart(null, 1 / 3.0)], done.Speakers);
        // Without shares from the core the ring is of one color.
        Assert.Equal([new RaySpeakerPart(0, 1)], Shelf.Sign(Call("a", Now), null).Speakers);
    }

    [Fact]
    public void CoverIsTakenOnlyFromTheFolderOfTheRecording()
    {
        var root = Path.Combine(Path.GetTempPath(), "recordings");
        var frames = new RecordingFrame[] { new("frames/1.jpg", 1, false), new("frames/2.jpg", 2, true) };
        Assert.Equal(Path.Combine(root, "a", "frames", "2.jpg"), Shelf.Cover(root, Call("a", Now, frames: frames)));
        Assert.Equal(Path.Combine(root, "a", "frames", "1.jpg"), Shelf.Cover(root, Call("a", Now, frames: [frames[0]])));
        Assert.Null(Shelf.Cover(root, Call("a", Now, frames: frames, away: true)));
        Assert.Null(Shelf.Cover(null, Call("a", Now, frames: frames)));
        Assert.Null(Shelf.Cover(root, Call("a", Now)));
        foreach (var bad in new[] { "../b/1.jpg", @"..\..\x.jpg", @"C:\x.jpg", "/x.jpg", "C:x.jpg", "" })
            Assert.Null(Shelf.Cover(root, Call("a", Now, frames: [new(bad, 0, true)])));
    }

    [Fact]
    public void OpeningPageTellsTheStageWithoutInventedTime()
    {
        Assert.Equal(("Распознаём речь", "Распознано 1:20 из 5:00"), (FileText.Stage(Work("running"), false), FileText.Detail(Work("running"), false)));
        Assert.Equal("Читаем файл", FileText.Stage(Work("running", ready: 0), false));
        Assert.Equal(("Ждёт конца звонка", "Начнём после звонка."), (FileText.Stage(Work("waiting"), true), FileText.Detail(Work("waiting"), true)));
        Assert.Equal("Загружаем модели", FileText.Stage(Work("running", "loading"), false));
        Assert.StartsWith("Текст готов", FileText.Detail(Work("running", "speakers"), false));
        Assert.StartsWith("Готовое сохранено", FileText.Detail(Work("paused"), false));
        Assert.DoesNotContain("Осталось", FileText.Detail(Work("running"), false));
    }

    [Fact]
    public void RingUnrollsIntoTheLineOfThePlayerInUnderASecond()
    {
        Assert.InRange(GrassUnroll.Seconds, .8, .9);
        // As many rays as blades: not a whole number of rays for each of the 24 bars of the sign.
        const double span = 574;
        const int count = 287;
        var place = new UnrollPlace(100, 100, 492, 600, 63, span, count, 1.4);
        foreach (var turn in Enum.GetValues<RayTurn>())
        {
            var start = GrassUnroll.At(turn, 0, place, 20, _ => 4);
            // At first the rays stand on the ring of the row.
            Assert.All(start.Rays.Where(ray => ray.Opacity > .5), ray => Assert.InRange(double.Hypot(ray.X - 100, ray.Y - 100), 8, 30));
            var end = GrassUnroll.At(turn, 1, place, 20, _ => 4);
            Assert.Equal(count, end.Rays.Length);
            Assert.All(end.Rays.Select((ray, i) => (ray, i)), item =>
            {
                var (ray, i) = item;
                // Every ray ends as its own blade, standing on the ground.
                Assert.Equal(500, ray.Y + ray.Half, 3);
                Assert.Equal(place.Start + span * (i + .5) / count, ray.X, 3);
                Assert.Equal(1, Math.Abs(Math.Sin(ray.Angle)), 6);
                Assert.Equal(4, ray.Half, 3);
            });
            Assert.Equal(place.Start, end.Stem.X, 3);
            Assert.Equal(1, end.Progress);
        }
        Assert.Equal(0, GrassUnroll.PlayerShown(.5));
        Assert.Equal(1, GrassUnroll.PlayerShown(1), 6);
    }

    [Fact]
    public void TheSameTurnDoesNotComeTwiceInARow()
    {
        var random = new Random(7);
        RayTurn? last = null;
        var seen = new HashSet<RayTurn>();
        for (var i = 0; i < 60; i++)
        {
            var turn = GrassUnroll.Choose(last, random);
            Assert.NotEqual(last, turn);
            seen.Add(turn);
            last = turn;
        }
        Assert.Equal(3, seen.Count);
    }

    /// <summary>Answers import_files with the given reply, other commands with a change.</summary>
    private sealed class Answering(string reply) : ICoreChannel
    {
        private readonly Channel<string> lines = Channel.CreateUnbounded<string>();
        public List<JsonElement> Sent { get; } = [];
        public void End() => lines.Writer.Complete();
        public IAsyncEnumerable<string> ReadAsync() => lines.Reader.ReadAllAsync();

        public Task SendAsync(string line)
        {
            var request = JsonDocument.Parse(line).RootElement.Clone();
            Sent.Add(request);
            var id = request.GetProperty("id").GetInt32();
            var body = request.GetProperty("command").GetString() == "import_files" ? reply.ReplaceLineEndings("").Trim().TrimStart('{')
                : "\"ok\":true,\"changed\":true}";
            lines.Writer.TryWrite($$"""{"type":"reply","id":{{id}},{{body}}""");
            return Task.CompletedTask;
        }

        public Task<EventError?> FailureAsync() => Task.FromResult<EventError?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
