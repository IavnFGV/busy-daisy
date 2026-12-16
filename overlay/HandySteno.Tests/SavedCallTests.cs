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
    public void CallsAreNamedByTheirDay()
    {
        var now = new DateTime(2026, 12, 16, 0, 5, 0);
        Assert.Equal("Сегодня, 0:01", CallsText.Title(new(2026, 12, 16, 0, 1, 0), now));
        Assert.Equal("Вчера, 23:59", CallsText.Title(new(2026, 12, 15, 23, 59, 0), now));
        Assert.Equal("14 декабря, 9:30", CallsText.Title(new(2026, 12, 14, 9, 30, 0), now));
        Assert.Equal("31 декабря 2025, 9:30", CallsText.Title(new(2025, 12, 31, 9, 30, 0), now));
        Assert.Equal(("59 с", "59 мин", "1 ч 05 мин"), (CallsText.Length(59), CallsText.Length(3599), CallsText.Length(3900)));
        Assert.Equal("2 мин, 4,0 МБ, есть протокол", CallsText.Facts(new("a", now, 125, 4 << 20, true, false, null, null), false));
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
