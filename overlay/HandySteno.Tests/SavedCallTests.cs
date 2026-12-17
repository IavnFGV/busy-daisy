using System.Buffers.Binary;
using System.IO;
using System.Text;
using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class SavedCallTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("handy-steno-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private void Write(string name, int rate, short value, int samples, bool brokenLength = false)
    {
        using var writer = new BinaryWriter(File.Create(Path.Combine(folder, name)));
        writer.Write("RIFF"u8);
        writer.Write(brokenLength ? 0 : 36 + samples * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(brokenLength ? 0 : samples * 2);
        for (var i = 0; i < samples; i++) writer.Write(value);
    }

    [Fact]
    public void BothTracksAreHeardTogetherToTheEndOfTheLongerOne()
    {
        Write("mic.wav", Soundtrack.Rate, 20000, 150);
        Write("system.wav", Soundtrack.Rate, 20000, 100, brokenLength: true);
        using var sound = new Soundtrack(folder);
        var samples = new short[100];
        sound.Seek(50.0 / Soundtrack.Rate);
        Assert.Equal(100, sound.Read(samples));
        Assert.Equal((short.MaxValue, 20000), (samples[49], samples[50]));
        Assert.Equal(0, sound.Read(samples));
        sound.Seek(1000);
        Assert.Equal(0, sound.Read(samples));
    }

    [Fact]
    public void SoundOfAnotherKindIsRefusedAndItsFileIsLeftAlone()
    {
        Write("mic.wav", 48000, 1, 10);
        Assert.Throws<InvalidDataException>(() => new Soundtrack(folder));
        File.Delete(Path.Combine(folder, "mic.wav"));
        Assert.Throws<FileNotFoundException>(() => new Soundtrack(folder));
    }

    [Fact]
    public void OnlyTheSameKindOfFileCanBeHeard()
    {
        Write("good.wav", Soundtrack.Rate, 1, 10);
        Write("other.wav", 48000, 1, 10);
        Write("sound.mp3", Soundtrack.Rate, 1, 10);
        File.WriteAllBytes(Path.Combine(folder, "cut.wav"), [1, 2]);
        bool Plays(string name)
        {
            var path = Path.Combine(folder, name);
            return Soundtrack.Problem(Work(File.Exists(path) ? Source(name) : new(name, path, null, 0, 0))) == null;
        }
        Assert.Equal((true, false, false, false, false), (Plays("good.wav"), Plays("other.wav"), Plays("sound.mp3"), Plays("cut.wav"), Plays("none.wav")));
        Assert.NotNull(Soundtrack.Problem(Work(null)));
        File.Delete(Path.Combine(folder, "good.wav"));
        Assert.False(Plays("good.wav"));
    }

    private FileSource Source(string name)
    {
        var path = Path.Combine(folder, name);
        File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch.AddDays(10000));
        var info = new FileInfo(path);
        return new(name, path, null, info.Length, (info.LastWriteTimeUtc.Ticks - DateTime.UnixEpoch.Ticks) * 100);
    }

    private static FileWork Work(FileSource? source) => new("done", "done", 1, 1, null, source);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReplacedSourceIsRefusedEvenAfterAValidProbe(bool sameSize)
    {
        Write("input.wav", Soundtrack.Rate, 1, 10);
        var source = Source("input.wav");
        Assert.Null(Soundtrack.Problem(Work(source)));
        Write("input.wav", Soundtrack.Rate, 2, sameSize ? 10 : 9);
        File.SetLastWriteTimeUtc(source.Path!, DateTime.UnixEpoch.AddDays(sameSize ? 10001 : 10000));
        Assert.Equal("different_file", Soundtrack.Problem(Work(source))?.Code);
        var error = Assert.ThrowsAny<IOException>(() => new Soundtrack(source));
        Assert.Equal("different_file", Soundtrack.Explain(error).Code);
    }

    [Fact]
    public void CloudDirectoryBehindALinkIsCheckedBeforeItsChildren()
    {
        var link = Path.Combine(folder, "link");
        var cloud = Path.Combine(folder, "cloud");
        var error = Assert.ThrowsAny<IOException>(() => Soundtrack.LocalPath(Path.Combine(link, "input.wav"), path =>
        {
            Assert.False(path.EndsWith(".wav", StringComparison.Ordinal));
            if (path == cloud) return FileAttributes.Directory | FileAttributes.Offline;
            return path == link ? FileAttributes.Directory | FileAttributes.ReparsePoint : FileAttributes.Directory;
        }, (path, _) =>
        {
            Assert.Equal(link, path);
            return cloud;
        }));
        Assert.Equal("offline", Soundtrack.Explain(error).Code);
    }

    [Fact]
    public void ImportedWaveNeverReadsTheListChunk()
    {
        const string name = "input.wav";
        Write(name, Soundtrack.Rate, 123, 10);
        using (var stream = File.OpenWrite(Path.Combine(folder, name)))
        using (var writer = new BinaryWriter(stream))
        {
            stream.Seek(0, SeekOrigin.End);
            writer.Write("LIST"u8);
            writer.Write(4);
            writer.Write("INFO"u8);
            stream.Position = 4;
            writer.Write((int)stream.Length - 8);
        }
        using var sound = new Soundtrack(Source(name));
        var samples = new short[20];
        Assert.Equal(10, sound.Read(samples));
        Assert.Equal(0, sound.Read(samples));
        sound.Seek(9.0 / Soundtrack.Rate);
        Assert.Equal(1, sound.Read(samples));
        Assert.Equal(123, samples[0]);
        sound.Seek(100);
        Assert.Equal(0, sound.Read(samples));
    }

    [Fact]
    public void CallsAreNamedByTheirDay()
    {
        var now = new DateTime(2026, 12, 16, 0, 5, 0);
        Assert.Equal("Сегодня, 0:01", CallsText.Title(new(2026, 12, 16, 0, 1, 0), now));
        Assert.Equal("Вчера, 23:59", CallsText.Title(new(2026, 12, 15, 23, 59, 0), now));
        Assert.Equal("14 декабря, 9:30", CallsText.Title(new(2026, 12, 14, 9, 30, 0), now));
        Assert.Equal("31 декабря 2025, 9:30", CallsText.Title(new(2025, 12, 31, 9, 30, 0), now));
        Assert.Equal(("59 с", "59 мин", "1 ч 05 мин"), (CallsText.Length(59), CallsText.Length(3599), CallsText.Length(3900)));
        Assert.Equal("2 мин, 4,0 МБ, есть протокол", CallsText.Facts(new("a", now, 125, 4 << 20, true, false, null, null, 9), false, now));
        Assert.Equal("2 мин, звука уже нет", CallsText.Facts(new("a", now, 125, 4 << 20, false, false, null, null), false, now));
    }

    [Fact]
    public void OnlyOldCallsWithSoundAreCounted()
    {
        var now = new DateTime(2026, 12, 17);
        SavedCall Call(string id, int days, bool away = false, long sound = 5) => new(id, now.AddDays(-days), 1, 9, false, away, null, null, sound);
        Assert.Equal(["old"], CallsText.Old([Call("new", 29), Call("old", 31), Call("away", 31, true), Call("silent", 31, sound: 0)], 30, now).Select(call => call.Id));
        Assert.Equal(("Всегда", "Месяц", "45 дней"), (CallsText.Days(null), CallsText.Days(30), CallsText.Days(45)));
    }

    [Fact]
    public void TheCallForAnAssistantSaysWhatIsUncertain()
    {
        static FeedRow Row(string track, double start, string text, int? speaker, string label, bool incomplete = false, bool overlap = false) =>
            new(0, track, start, new(0, start, start + 1, text, speaker, label, "certain", null, overlap, false, false, incomplete));
        FeedRow[] feed = [Row(Tracks.System, 6, "Привет", 1, "Вера"), Row(Tracks.Mic, 70, "Да", null, "Я", incomplete: true),
            Row(Tracks.System, 3700, "", 2, "Собеседник 2?", overlap: true)];
        var text = MinutesText.ForAi(new(2026, 12, 16, 9, 5, 0), 3900, [new(1, "Вера", 1), new(2, "Собеседник 2", 1), new(3, "Лишний", 0)], [], feed)
            .ReplaceLineEndings("\n");
        Assert.Contains("- Начало: 16 декабря 2026, 9:05\n- Длительность: 1 ч 05 мин\n- Участники: Я (веду запись), Вера, Собеседник 2\n", text);
        Assert.DoesNotContain("Протокол", text);
        Assert.EndsWith("## Разговор\n\n[0:06] **Вера:** Привет\n\n[1:10] **Я:** Да [часть не распознана]\n\n" +
                        "[1:01:40] **Собеседник 2?:** [не распознано] [говорят одновременно]", text);
    }

    [Fact]
    public async Task OpensASavedCallAndForgetsADeletedOne()
    {
        var core = new MinutesTests.Core();
        var client = new CallClient(core);
        core.Say("""{"type":"calls","calls":[{"id":"20261214-093000-000000001","started":"2026-12-14T09:30:00","length_s":5,"bytes":7,"minutes":true,"away":false,"topic":null,"words":"Да"}]}""");
        core.Say("""
            {"type":"session_started","session":{"id":"20261214-093000-000000001","folder":"C:\\x","past":true,"phase":"done","elapsed_s":5,
             "speakers":[{"id":1,"name":"Вера","count":1}],"can_undo":false,"minutes":null,"minutes_items":[],"utterances":[{"id":0,"track":"system","parts":[
             {"offset":0,"start":0.5,"end":1,"text":"Да","speaker":1,"label":"Вера","certainty":"certain","reason":null,"overlap":false,"manual":false,"pending":false,"incomplete":false}]}]}}
            """.ReplaceLineEndings(""));
        var reading = client.RunAsync();
        await client.DeleteCallAsync("x");
        Assert.Equal(new DateTime(2026, 12, 14, 9, 30, 0), client.Calls![0].Started);
        Assert.Equal((true, Phase.Done, 1), (client.Past, client.Phase, client.Feed.Count));
        Assert.Equal(client.Calls[0].Started, client.Started);
        core.Say("""{"type":"session_closed"}""");
        core.End();
        await reading;
        Assert.Null(client.Broken);
        Assert.Equal((false, Phase.Idle, 0), (client.Past, client.Phase, client.Feed.Count));
        Assert.Null(client.Started);
        Assert.Null(client.Folder);
    }
}
