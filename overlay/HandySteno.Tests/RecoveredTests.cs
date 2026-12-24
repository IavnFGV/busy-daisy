using System.Threading.Channels;
using BusyGarden.Support;
using HandySteno.Client;
using Xunit;

namespace HandySteno.Tests;

public sealed class RecoveredTests
{
    private const string Snapshot = """
        {"type":"snapshot","state":{"processing":"local","devices":{"mic":[],"system":[]},"notices":[],"session":null,
         "recovered":[{"id":"20261219-100000-000000001","title":"Первый звонок"},{"id":"20261219-100001-000000002","title":null}]}}
        """;

    [Fact]
    public async Task SnapshotCarriesRecoveredCalls()
    {
        var channel = new Mute();
        var client = new CallClient(channel);
        var reading = client.RunAsync();
        try
        {
            channel.Lines.Writer.TryWrite(Snapshot);
            Assert.True(await Wait(() => client.Recovered.Count == 2));
            Assert.Equal("20261219-100000-000000001", client.Recovered[0].Id);
            Assert.Equal("Первый звонок", client.Recovered[0].Title);
            Assert.Null(client.Recovered[1].Title);
            Assert.Null(client.Broken);
        }
        finally
        {
            channel.Lines.Writer.Complete();
            await reading;
        }
    }

    [Fact]
    public async Task OldSnapshotWithoutRecoveredLeavesListEmpty()
    {
        var channel = new Mute();
        var client = new CallClient(channel);
        var reading = client.RunAsync();
        try
        {
            channel.Lines.Writer.TryWrite("""{"type":"snapshot","state":{"processing":"local","devices":{"mic":[],"system":[]},"notices":[],"session":null}}""");
            Assert.True(await Wait(() => client.Connected));
            Assert.Empty(client.Recovered);
            Assert.Null(client.Broken);
        }
        finally
        {
            channel.Lines.Writer.Complete();
            await reading;
        }
    }

    [Fact]
    public async Task ANewLanguageRedrawsAndIsToldToTheCore()
    {
        var channel = new Mute();
        var client = new CallClient(channel);
        var reading = client.RunAsync();
        try
        {
            channel.Lines.Writer.TryWrite(Snapshot);
            Assert.True(await Wait(() => client.Connected));
            var drawn = 0;
            client.PropertyChanged += (_, _) => drawn++;
            var change = client.ChangeLanguageAsync();
            Assert.Equal(1, drawn);
            var sent = await channel.Sent.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Contains("\"command\":\"language\"", sent);
            Assert.Contains("\"language\":\"ru\"", sent);
            channel.Lines.Writer.TryWrite("""{"type":"reply","id":1,"ok":true,"changed":false}""");
            await change.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            channel.Lines.Writer.Complete();
            await reading;
        }
    }

    [Fact]
    public async Task DismissSendsCommandAndClearsList()
    {
        var channel = new Mute();
        var client = new CallClient(channel);
        var reading = client.RunAsync();
        try
        {
            channel.Lines.Writer.TryWrite(Snapshot);
            Assert.True(await Wait(() => client.Recovered.Count == 2));
            var dismiss = client.DismissRecoveredAsync();
            var sent = await channel.Sent.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Contains("\"command\":\"dismiss_recovered\"", sent);
            channel.Lines.Writer.TryWrite("""{"type":"recovered","recovered":[]}""");
            channel.Lines.Writer.TryWrite("""{"type":"reply","id":1,"ok":true,"changed":true}""");
            Assert.True(await dismiss.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Empty(client.Recovered);
            Assert.Null(client.Broken);
        }
        finally
        {
            channel.Lines.Writer.Complete();
            await reading;
        }
    }

    private static async Task<bool> Wait(Func<bool> check)
    {
        for (var i = 0; i < 100; i++)
        {
            if (check()) return true;
            await Task.Delay(20);
        }
        return check();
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
