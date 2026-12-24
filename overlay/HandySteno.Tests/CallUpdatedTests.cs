using System.Threading.Channels;
using BusyGarden.Support;
using HandySteno.Client;
using Xunit;

namespace HandySteno.Tests;

public sealed class CallUpdatedTests
{
    private const string Calls = """
        {"type":"calls","calls":[{"id":"c1","started":"2026-12-17T10:00:00","length_s":60,"bytes":100,"sound":100,"minutes":false,"away":false,"topic":null,"words":null,"title":"Старое","kind":"audio","marked":false}]}
        """;

    [Theory]
    [InlineData(1, "1 запись", "1 записи")]
    [InlineData(2, "2 записи", "2 записей")]
    [InlineData(5, "5 записей", "5 записей")]
    [InlineData(11, "11 записей", "11 записей")]
    [InlineData(21, "21 запись", "21 записи")]
    [InlineData(22, "22 записи", "22 записей")]
    public void QueueRecordCounts(int count, string normal, string genitive)
    {
        Assert.Equal(normal, HandySteno.Overlay.BulkDelete.Records(count));
        Assert.Equal(genitive, HandySteno.Overlay.BulkDelete.Records(count, genitive: true));
    }

    [Fact]
    public async Task MinutesQueueCommandIncludesOnlyChosenCallsAndShownModel()
    {
        var channel = new Mute();
        var client = new CallClient(channel);
        var reading = client.RunAsync();
        try
        {
            var start = client.StartMinutesQueueAsync(["c2", "c1"], new("gemini", true, "demo.invalid", "demo", "cloud"));
            using var command = System.Text.Json.JsonDocument.Parse(await channel.Sent.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
            var args = command.RootElement.GetProperty("args");
            Assert.Equal("start_minutes_queue", command.RootElement.GetProperty("command").GetString());
            Assert.Equal(new[] { "c2", "c1" }, args.GetProperty("calls").EnumerateArray().Select(call => call.GetString()));
            Assert.True(args.GetProperty("consent").GetBoolean());
            Assert.Equal("demo", args.GetProperty("model").GetString());
            Assert.Equal("demo.invalid", args.GetProperty("address").GetString());
            channel.Lines.Writer.TryWrite("""{"type":"reply","id":1,"ok":true,"changed":true}""");
            Assert.True(await start.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            channel.Lines.Writer.Complete();
            await reading;
        }
    }

    [Fact]
    public async Task MinutesQueueTracksWorkAndTerminalReasons()
    {
        var channel = new Mute();
        var client = new CallClient(channel);
        var reading = client.RunAsync();
        try
        {
            var listing = client.ListCallsAsync();
            channel.Lines.Writer.TryWrite("""{"type":"minutes_queue","minutes_queue":[{"call":"c1","state":"running","reason":null},{"call":"c2","state":"waiting","reason":null}]}""");
            channel.Lines.Writer.TryWrite("""{"type":"reply","id":1,"ok":true,"changed":true}""");
            await listing.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(client.Working);
            Assert.Equal(2, client.MinutesQueue.Count);
            client.HideMinutesQueue();
            Assert.Equal(2, client.VisibleMinutesQueue.Count);
            var stopping = client.StopMinutesQueueAsync();
            channel.Lines.Writer.TryWrite("""{"type":"minutes_queue","minutes_queue":[{"call":"c1","state":"failed","reason":"Сбой"},{"call":"c2","state":"stopped","reason":null}]}""");
            channel.Lines.Writer.TryWrite("""{"type":"reply","id":2,"ok":true,"changed":true}""");
            await stopping.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(client.Working);
            Assert.Equal("Сбой", client.MinutesQueue[0].Reason);
            Assert.Equal(2, client.VisibleMinutesQueue.Count);
            client.HideMinutesQueue();
            Assert.Empty(client.VisibleMinutesQueue);
            Assert.Equal(2, client.MinutesQueue.Count);

            var refresh = client.ListCallsAsync();
            channel.Lines.Writer.TryWrite("""{"type":"minutes_queue","minutes_queue":[{"call":"c1","state":"failed","reason":"Сбой"},{"call":"c2","state":"stopped","reason":null}]}""");
            channel.Lines.Writer.TryWrite("""{"type":"reply","id":3,"ok":true,"changed":true}""");
            await refresh.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Empty(client.VisibleMinutesQueue);

            var next = client.ListCallsAsync();
            channel.Lines.Writer.TryWrite("""{"type":"minutes_queue","minutes_queue":[{"call":"c1","state":"waiting","reason":null}]}""");
            channel.Lines.Writer.TryWrite("""{"type":"reply","id":4,"ok":true,"changed":true}""");
            await next.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Single(client.VisibleMinutesQueue);
            Assert.True(client.Working);
        }
        finally
        {
            channel.Lines.Writer.Complete();
            await reading;
        }
    }

    [Fact]
    public async Task MediaUpdateWithoutTitleKeepsTheTitleAndLeavesTheClientAlive()
    {
        var channel = new Mute();
        var client = new CallClient(channel);
        var reading = client.RunAsync();
        try
        {
            var listing = client.ListCallsAsync();
            channel.Lines.Writer.TryWrite(Calls);
            channel.Lines.Writer.TryWrite("""{"type":"call_updated","call_updated":{"call":"c1","parts":[[null,0.5],[1,0.5]],"frames":[]}}""");
            channel.Lines.Writer.TryWrite("""{"type":"reply","id":1,"ok":true,"changed":true}""");
            try { await listing.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (CoreException) { }

            Assert.Null(client.Broken);
            Assert.False(client.CoreLost);
            var call = Assert.Single(client.Calls!);
            Assert.Equal("c1", call.Id);
            Assert.Equal("Старое", call.Title);
        }
        finally
        {
            channel.Lines.Writer.Complete();
            await reading;
        }
    }

    [Fact]
    public async Task MetadataUpdateChangesTitleAndMarkedFlag()
    {
        var channel = new Mute();
        var client = new CallClient(channel);
        var reading = client.RunAsync();
        try
        {
            var listing = client.ListCallsAsync();
            channel.Lines.Writer.TryWrite(Calls);
            channel.Lines.Writer.TryWrite("""{"type":"call_updated","call_updated":{"call":"c1","title":"Новое","kind":"call","marked":true}}""");
            channel.Lines.Writer.TryWrite("""{"type":"reply","id":1,"ok":true,"changed":true}""");
            try { await listing.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (CoreException) { }

            Assert.Null(client.Broken);
            Assert.False(client.CoreLost);
            var call = Assert.Single(client.Calls!);
            Assert.Equal("c1", call.Id);
            Assert.Equal("Новое", call.Title);
            Assert.Equal("call", call.Kind);
            Assert.True(call.Marked);
        }
        finally
        {
            channel.Lines.Writer.Complete();
            await reading;
        }
    }

    [Fact]
    public async Task NoSpeechIsReadFromListAndOpenSession()
    {
        var channel = new Mute();
        var client = new CallClient(channel);
        var reading = client.RunAsync();
        try
        {
            var listing = client.ListCallsAsync();
            channel.Lines.Writer.TryWrite("""{"type":"calls","calls":[{"id":"c1","started":"2026-12-17T10:00:00","length_s":60,"bytes":100,"sound":100,"minutes":false,"away":false,"topic":null,"words":null,"title":"Старое","kind":"audio","marked":false,"no_speech":"unknown"}]}""");
            channel.Lines.Writer.TryWrite("""{"type":"reply","id":1,"ok":true,"changed":true}""");
            try { await listing.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (CoreException) { }
            Assert.Null(client.Broken);
            Assert.Equal("unknown", Assert.Single(client.Calls!).NoSpeech);

            channel.Lines.Writer.TryWrite("""{"type":"session_started","session":{"id":"c1","phase":"done","past":true,"no_speech":"sound","utterances":[]}}""");
            var next = client.ListCallsAsync();
            channel.Lines.Writer.TryWrite("""{"type":"reply","id":2,"ok":true,"changed":true}""");
            try { await next.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (CoreException) { }
            Assert.Equal("sound", client.NoSpeech);
        }
        finally
        {
            channel.Lines.Writer.Complete();
            await reading;
        }
    }

    [Fact]
    public async Task CallUpdatedRefinesNoSpeechInListAndOpenSession()
    {
        var channel = new Mute();
        var client = new CallClient(channel);
        var reading = client.RunAsync();
        try
        {
            var listing = client.ListCallsAsync();
            channel.Lines.Writer.TryWrite(Calls);
            channel.Lines.Writer.TryWrite("""{"type":"call_updated","call_updated":{"call":"c1","no_speech":"silence"}}""");
            channel.Lines.Writer.TryWrite("""{"type":"reply","id":1,"ok":true,"changed":true}""");
            try { await listing.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (CoreException) { }
            Assert.Null(client.Broken);
            Assert.Equal("silence", Assert.Single(client.Calls!).NoSpeech);

            channel.Lines.Writer.TryWrite("""{"type":"session_started","session":{"id":"c1","phase":"done","past":true,"no_speech":"unknown","utterances":[]}}""");
            channel.Lines.Writer.TryWrite("""{"type":"call_updated","call_updated":{"call":"c1","no_speech":"silence"}}""");
            var next = client.ListCallsAsync();
            channel.Lines.Writer.TryWrite("""{"type":"reply","id":2,"ok":true,"changed":true}""");
            try { await next.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (CoreException) { }
            Assert.Equal("silence", client.NoSpeech);
        }
        finally
        {
            channel.Lines.Writer.Complete();
            await reading;
        }
    }

    [Fact]
    public async Task DetachedRecordingDoesNotReplaceCurrentSession()
    {
        var channel = new Mute();
        var client = new CallClient(channel);
        var reading = client.RunAsync();
        try
        {
            channel.Lines.Writer.TryWrite("""{"type":"session_started","session":{"id":"current","phase":"live","utterances":[]}}""");
            var request = client.ReadCallAsync("saved");
            channel.Lines.Writer.TryWrite("""{"type":"reply","id":1,"ok":true,"changed":false,"session":{"id":"saved","phase":"done","past":true,"utterances":[]}}""");
            var detached = await request.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("current", client.Id);
            Assert.Equal("saved", detached.Id);
            Assert.True(detached.Detached);
            Assert.True(client.Busy);
            var editing = detached.RenameAsync(1, "Имя");
            channel.Lines.Writer.TryWrite("""{"type":"reply","id":2,"ok":true,"changed":true}""");
            await channel.Sent.Reader.ReadAsync();
            var edit = await channel.Sent.Reader.ReadAsync();
            Assert.Contains("\"command\":\"edit_read_call\"", edit);
            Assert.Contains("\"call\":\"saved\"", edit);
            await channel.Sent.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            channel.Lines.Writer.TryWrite("""{"type":"reply","id":3,"ok":true,"changed":false,"session":{"id":"saved","phase":"done","past":true,"utterances":[]}}""");
            Assert.True(await editing.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal("current", client.Id);
            await Assert.ThrowsAsync<CoreException>(() => detached.StopAsync());
        }
        finally
        {
            channel.Lines.Writer.Complete();
            await reading;
        }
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
