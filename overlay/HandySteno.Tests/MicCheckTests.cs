using System.Text.Json;
using System.Threading.Channels;
using BusyGarden.Support;
using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class MicCheckTests
{
    private sealed class Core : ICoreChannel
    {
        public Channel<string> Lines { get; } = Channel.CreateUnbounded<string>();
        public List<JsonElement> Sent { get; } = [];
        public IAsyncEnumerable<string> ReadAsync() => Lines.Reader.ReadAllAsync();
        public Task SendAsync(string line)
        {
            var request = JsonDocument.Parse(line).RootElement;
            Sent.Add(request);
            Lines.Writer.TryWrite($$"""{"type":"reply","id":{{request.GetProperty("id")}},"ok":true,"changed":true}""");
            return Task.CompletedTask;
        }
        public Task<EventError?> FailureAsync() => Task.FromResult<EventError?>(null);
        public ValueTask DisposeAsync() => default;
    }

    private static async Task<Microphone?> Read(string microphone)
    {
        var core = new Core();
        var client = new CallClient(core);
        core.Lines.Writer.TryWrite($$"""{"type":"microphone","microphone":{{microphone}}}""");
        core.Lines.Writer.Complete();
        await client.RunAsync();
        Assert.Null(client.Broken);
        return client.Microphone;
    }

    [Fact]
    public async Task ReadsTheDoubtTheQuestionAndTheCheck()
    {
        var mic = (await Read("""
            {"muted":null,"left_off":false,"doubt":"heard","unreliable":true,"ask":"again","later":1,
             "check":{"step":2,"steps":4,"seen":["press","nothing"],"reading":true,"outcome":null,"later":1}}
            """.ReplaceLineEndings("")))!;
        Assert.True(mic is { Muted: null, Present: true, Heard: true, Unreliable: true, Ask: "again" });
        Assert.True(mic.Check is { Step: 2, Steps: 4, Reading: true, Outcome: null });
        Assert.Equal("Ответ принят. Ждём гарнитуру…", MicText.Seen(mic.Check!));
    }

    [Fact]
    public async Task OlderCoreHasNoDoubts()
    {
        Assert.Equal(new Microphone(true, false), await Read("""{"muted":true,"left_off":false}"""));
        Assert.False((await Read("""{"muted":null,"left_off":true}"""))!.Present);
    }

    [Fact]
    public async Task CommandsFollowTheContract()
    {
        var core = new Core();
        var client = new CallClient(core);
        var reading = client.RunAsync();
        await client.SyncMicAsync();
        await client.SkipMicCheckAsync();
        await client.StartMicCheckAsync();
        await client.AnswerMicCheckAsync(false);
        await client.CancelMicCheckAsync();
        core.Lines.Writer.Complete();
        await reading;
        Assert.Equal(["sync_mic", "skip_mic_check", "start_mic_check", "answer_mic_check", "cancel_mic_check"],
            core.Sent.Select(sent => sent.GetProperty("command").GetString()));
        Assert.Equal("""{"lamp":false}""", core.Sent[3].GetProperty("args").GetRawText());
    }

    [Fact]
    public void TheWarningIsSaidInEveryViewOfTheWindow()
    {
        var mic = new Microphone(null, false, "heard", Ask: "first");
        Assert.Contains("вас слышно", MicText.Doubt(mic));
        Assert.Contains("вас слышно", MicText.InBar(mic));
        Assert.Contains("неизвестно", MicText.Doubt(mic with { Doubt = "unknown", Ask = null }));
        Assert.Null(MicText.Doubt(new Microphone(true, false)));
        Assert.Null(MicText.InBar(new Microphone(true, false)));
        Assert.Null(MicText.InBar(null));
    }
}
