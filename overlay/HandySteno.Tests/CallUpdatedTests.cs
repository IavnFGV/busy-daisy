using System.Threading.Channels;
using AppSupport;
using HandySteno.Client;
using Xunit;

namespace HandySteno.Tests;

public sealed class CallUpdatedTests
{
    private const string Calls = """
        {"type":"calls","calls":[{"id":"c1","started":"2026-12-17T10:00:00","length_s":60,"bytes":100,"sound":100,"minutes":false,"away":false,"topic":null,"words":null,"title":"Старое","kind":"audio","marked":false}]}
        """;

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

    private sealed class Mute : ICoreChannel
    {
        public Channel<string> Lines { get; } = Channel.CreateUnbounded<string>();
        public IAsyncEnumerable<string> ReadAsync() => Lines.Reader.ReadAllAsync();
        public Task SendAsync(string line) => Task.CompletedTask;
        public Task<EventError?> FailureAsync() => Task.FromResult<EventError?>(null);
        public ValueTask DisposeAsync() => default;
    }
}
