using System.Threading.Channels;
using HandySteno.Client;
using BusyGarden.Support;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

/// <summary>Damaged files and old sound that is the only copy of some words (#303).</summary>
public sealed class CareTests
{
    private static string Snapshot(string more) =>
        """{"type":"snapshot","state":{"processing":"local","devices":{"mic":[],"system":[]},"notices":[],"session":null,""" + more + "}}";

    private static string Folder(bool damaged = false) =>
        "\"recordings\":{\"folder\":\"D:/calls\",\"default\":true,\"cloud\":false,\"sound_days\":30" + (damaged ? ",\"damaged\":true}" : "}");

    private const string Waiting = """
        "sound_waiting":[{"id":"a","title":"Обед","why":{"state":"phrases","lost_after_s":[],"text_until_s":null,"sound_s":null,"phrases":2}},
        {"id":"b","title":null,"why":{"state":"partial","lost_after_s":[1.0],"text_until_s":3.0,"sound_s":60.0,"phrases":0}}]
        """;

    private static async Task With(string[] lines, Func<CallClient, Mute, Task> check)
    {
        var channel = new Mute();
        var client = new CallClient(channel);
        var reading = client.RunAsync();
        try
        {
            foreach (var line in lines) channel.Lines.Writer.TryWrite(line.ReplaceLineEndings(""));
            for (var i = 0; i < 300 && !(client.Connected && (lines.Length == 1 || client.Calls != null)); i++) await Task.Delay(10);
            await check(client, channel);
        }
        finally
        {
            channel.Lines.Writer.Complete();
            await reading;
        }
    }

    [Fact]
    public Task AnOlderCoreAsksNothing() => With([Snapshot(Folder())], (client, _) =>
    {
        Assert.Empty(client.SoundWaiting);
        Assert.Null(Care.Next(client));
        return Task.CompletedTask;
    });

    [Fact]
    public Task OneQuestionAtATime() => With([Snapshot(Folder(damaged: true) + "," + Waiting), """{"type":"calls","calls":[],"projects_damaged":true}"""], async (client, channel) =>
    {
        Assert.Equal(CareKind.Settings, Care.Next(client)!.Kind);
        Assert.Contains("D:/calls", Care.Next(client)!.Text);
        channel.Lines.Writer.TryWrite("""{"type":"recordings",""" + Folder() + "}");
        for (var i = 0; i < 300 && client.Recordings!.Damaged; i++) await Task.Delay(10);
        Assert.Equal(CareKind.Projects, Care.Next(client)!.Kind);
        Assert.Null(Care.Next(client)!.Yes);
        channel.Lines.Writer.TryWrite("""{"type":"calls","calls":[],"projects_damaged":false}""");
        for (var i = 0; i < 300 && client.ProjectsDamaged; i++) await Task.Delay(10);
        var sound = Care.Next(client)!;
        Assert.Equal(CareKind.Sound, sound.Kind);
        Assert.Equal("Срок хранения звука прошёл, но в 2 записях распознано не всё. Звук – единственная копия этих слов.\nОбед; Звонок", sound.Text);
        Assert.Equal("Обед\nЗвонок", sound.Details);
        channel.Lines.Writer.TryWrite("""{"type":"sound_waiting","sound_waiting":[]}""");
        for (var i = 0; i < 300 && client.SoundWaiting.Count > 0; i++) await Task.Delay(10);
        Assert.Null(Care.Next(client));
    });

    [Fact]
    public Task TheAnswerNamesTheRecordings() => With([Snapshot(Waiting)], async (client, channel) =>
    {
        var answer = client.ChooseSoundAsync(["a"], keep: false);
        var sent = await channel.Sent.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("\"command\":\"choose_sound\"", sent);
        Assert.Contains("\"calls\":[\"a\"],\"keep\":false", sent);
        channel.Lines.Writer.TryWrite("""{"type":"reply","id":1,"ok":true,"changed":true}""");
        Assert.True(await answer.WaitAsync(TimeSpan.FromSeconds(10)));
    });

    [Fact]
    public void AnIncompleteCallIsNotACallWithoutSpeech()
    {
        var call = new SavedCall("a", new(2026, 12, 20), 300, 9, false, false, null, null, Sound: 9);
        Assert.Equal("", Shelf.State(call));
        Assert.Equal("Восстановлено не всё", Shelf.State(call with { Unread = new("partial") }));
        Assert.Equal("Текст не восстановлен, есть звук", Shelf.State(call with { Unread = new("unread") }));
        Assert.Equal("Текст не восстановлен", Shelf.State(call with { Unread = new("unread"), Sound = 0 }));
    }

    private sealed class Mute : ICoreChannel
    {
        public Channel<string> Lines { get; } = Channel.CreateUnbounded<string>();
        public IAsyncEnumerable<string> ReadAsync() => Lines.Reader.ReadAllAsync();
        public Channel<string> Sent { get; } = Channel.CreateUnbounded<string>();
        public Task SendAsync(string line) { Sent.Writer.TryWrite(line); return Task.CompletedTask; }
        public Task<EventError?> FailureAsync() => Task.FromResult<EventError?>(null);
        public ValueTask DisposeAsync() => default;
    }
}
