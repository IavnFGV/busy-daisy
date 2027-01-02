using System.Text.Json;
using System.Threading.Channels;
using BusyGarden.Support;
using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

/// <summary>Moving the records of Video Descriptor once. All of them are invented.</summary>
public sealed class VdImportTests
{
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

    private const string Snapshot = """
        {"type":"snapshot","state":{"processing":"local","devices":{"mic":[],"system":[]},"notices":[],"session":null,"file_job":null,"file_jobs":[],
         "recordings":{"folder":"C:\\R","default":true,"cloud":false},"vd_import":{"found":true,"offered":false}}}
        """;

    [Fact]
    public async Task OfferIsShownOnceUntilAnswered()
    {
        var asking = await After(Snapshot);
        Assert.Equal(new VdImport(true, false), asking.VdImport);
        Assert.True(VdText.Offered(asking));
        var answered = await After(Snapshot, """{"type":"vd_import","vd_import":{"found":true,"offered":true}}""");
        Assert.False(VdText.Offered(answered));
        // An older core says nothing: nothing is offered.
        var older = await After("""{"type":"snapshot","state":{"processing":"local","devices":{"mic":[],"system":[]},"notices":[],"session":null}}""");
        Assert.Null(older.VdImport);
        Assert.False(VdText.Offered(older));
    }

    [Theory]
    [InlineData("""{"done":0,"total":null}""", "Переносим записи Video Descriptor…")]
    [InlineData("""{"done":0,"total":0}""", "Переносим записи Video Descriptor…")]
    [InlineData("""{"done":0,"total":100}""", "Переносим записи Video Descriptor: 0 из 100")]
    [InlineData("""{"done":12,"total":100}""", "Переносим записи Video Descriptor: 12 из 100")]
    public async Task CounterFollowsTheMove(string progress, string words)
    {
        var line = """{"type":"vd_import","vd_import":{"found":true,"offered":true,"progress":""" + progress + "}}";
        var client = await After(Snapshot, line);
        Assert.NotNull(client.VdImport!.Progress);
        Assert.Equal(words, VdText.Working(client));
        Assert.False(VdText.Offered(client));
        // The end takes the numbers away. An offer after a broken move comes back.
        var ended = await After(Snapshot, line, """{"type":"vd_import","vd_import":{"found":true,"offered":false}}""");
        Assert.Null(ended.VdImport!.Progress);
        Assert.False(VdText.Moving(ended));
        Assert.True(VdText.Offered(ended));
        Assert.Equal("Переносим записи Video Descriptor…", VdText.Working(ended));
    }

    [Fact]
    public async Task LostCoreMovesNothing()
    {
        var core = new MinutesTests.Core();
        var client = new CallClient(core);
        var running = client.RunAsync();
        core.Say(Snapshot.ReplaceLineEndings("").Replace("\"offered\":false", "\"offered\":true,\"progress\":{\"done\":1,\"total\":3}"));
        while (!client.Connected) await Task.Delay(5);
        Assert.True(VdText.Moving(client)); // A window opened in the middle knows it from the snapshot.
        core.End();
        await running;
        Assert.True(client.CoreLost);
        Assert.False(VdText.Moving(client));
    }

    [Fact]
    public async Task ImportReadsTheReport()
    {
        var core = new Replying("""
            "ok":true,"changed":true,"report":{"moved":2,"before":0,"projects":1,
             "failed":[{"title":"speech-broken","reason":"Нет файла manifest.json"}],"notes":[{"title":"Разбор маршрута","reason":"Исходный файл не найден."}]}}
            """);
        var client = new CallClient(core);
        var running = client.RunAsync();
        var report = await client.ImportVdAsync();
        await client.DeclineVdAsync();
        core.End();
        await running;
        Assert.Equal((2, 1), (report.Moved, report.Projects));
        Assert.Equal("Нет файла manifest.json", report.Failed[0].Reason);
        Assert.Equal(["import_vd", "decline_vd"], core.Sent.Select(sent => sent.GetProperty("command").GetString()));
    }

    [Fact]
    public void ReportSaysWhatMovedAndWhyNot()
    {
        var full = VdText.Report(new(2, 0, 1, [new("speech-broken", "Нет файла manifest.json")], [new("Разбор маршрута", "Исходный файл не найден.")], @"C:\VD\workspace"));
        Assert.Equal("Записи взяты из папки C:\\VD\\workspace\nПеренесено 2 записи и 1 проект.\nНе перенесено 1:\n«speech-broken» — Нет файла manifest.json\n" +
                     "«Разбор маршрута»: Исходный файл не найден.\nНе удаляйте Video Descriptor, пока не перенесены остальные записи. " +
                     "Перенос можно повторить в настройках: уже перенесённое не повторится.", full);
        Assert.StartsWith("Новых записей нет: всё уже перенесено.\nВсе записи перенесены.", VdText.Report(new(0, 5, 0, [], [])));
        Assert.StartsWith("В Video Descriptor нет записей.", VdText.Report(new(0, 0, 0, [], [])));
        var cloud = VdText.Report(new(0, 0, 0, [new("a", "Файл только в облаке: speech.json")], []));
        Assert.StartsWith("Ничего не перенесено.\nНе перенесено 1:", cloud);
        Assert.Contains("сначала скачайте, потом повторите перенос", cloud);
        Assert.EndsWith("сохраните копию папки C:\\VD\\workspace: при удалении программы она может пропасть. Сами видео не пострадают.",
            VdText.Report(new(5, 1, 0, [], [], @"C:\VD\workspace")));
    }

    private sealed class Replying(string body) : ICoreChannel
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
            var reply = request.GetProperty("command").GetString() == "import_vd" ? body.ReplaceLineEndings("").Trim() : "\"ok\":true,\"changed\":true}";
            lines.Writer.TryWrite($$"""{"type":"reply","id":{{id}},{{reply}}""");
            return Task.CompletedTask;
        }

        public Task<EventError?> FailureAsync() => Task.FromResult<EventError?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
