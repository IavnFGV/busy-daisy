using System.Text.Json;
using System.Threading.Channels;
using BusyGarden.Support;
using HandySteno.Client;
using Xunit;

namespace HandySteno.Tests;

public sealed class WorkStreamTests
{
    private static string Work(string call, string job, int seq, string state, string? add = null, string? extra = null) =>
        "{\"type\":\"work\",\"work\":{\"call\":\"" + call + "\",\"job\":\"" + job + "\",\"seq\":" + seq +
        ",\"state\":\"" + state + "\"" +
        (add is null ? "" : ",\"add\":" + add) +
        (extra is null ? "" : "," + extra) + "}}";

    private static async Task<WorkUpdate> Next(Channel<WorkUpdate> updates) =>
        await updates.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

    private static async Task<string> NextSent(Channel<string> sent) =>
        await sent.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

    [Fact]
    public async Task WorkPiecesAppendInOrder()
    {
        var channel = new Mute();
        var client = new CallClient(channel);
        var updates = Channel.CreateUnbounded<WorkUpdate>();
        client.WorkChanged += (_, update) => updates.Writer.TryWrite(update);
        var reading = client.RunAsync();
        try
        {
            channel.Lines.Writer.TryWrite(Work("c1", "speakers", 1, "working",
                """{"loudness":{"from":10,"values":[0.1,0.2]},"frames":[{"file":"frame-01.jpg","at_s":1.5,"cover":true}],"speakers":[{"start_s":0.0,"end_s":1.0,"speaker":0,"sign":"sure"}]}"""));
            var first = await Next(updates);
            Assert.Equal(10, first.AddedLoudnessFrom);
            Assert.Equal(new[] { 0.1, 0.2 }, first.AddedLoudness);
            Assert.Equal(WorkJob.LoudnessLength, first.Work.Loudness.Length);
            Assert.Equal(0.0, first.Work.Loudness[0]);
            Assert.Equal(0.1, first.Work.Loudness[10]);
            Assert.Equal(0.2, first.Work.Loudness[11]);
            var frame = Assert.Single(first.AddedFrames);
            Assert.True(frame.Cover);
            Assert.Equal("frame-01.jpg", frame.File);
            Assert.Equal(1.5, frame.AtS);
            var piece = Assert.Single(first.AddedSpeakers);
            Assert.Equal(0.0, piece.StartS);
            Assert.Equal(1.0, piece.EndS);
            Assert.Equal(0, piece.Speaker);
            Assert.Equal(WorkSigns.Sure, piece.Sign);
            Assert.Single(first.Work.Speakers);

            channel.Lines.Writer.TryWrite(Work("c1", "speakers", 2, "working",
                """{"loudness":{"from":12,"values":[0.3]},"frames":[{"file":"frame-02.jpg","at_s":2.5,"cover":false}],"speakers":[{"start_s":1.0,"end_s":2.5,"speaker":2,"sign":"weak"}]}"""));
            var second = await Next(updates);
            Assert.Equal(12, second.AddedLoudnessFrom);
            Assert.Equal(new[] { 0.3 }, second.AddedLoudness);
            Assert.Equal(0.2, second.Work.Loudness[11]);
            Assert.Equal(0.3, second.Work.Loudness[12]);
            Assert.Equal(2, second.Work.Frames.Count);
            Assert.Equal(2, second.Work.Speakers.Count);
            Assert.Equal("frame-02.jpg", second.Work.Frames[1].File);
            var nextPiece = second.Work.Speakers[1];
            Assert.Equal(1.0, nextPiece.StartS);
            Assert.Equal(2.5, nextPiece.EndS);
            Assert.Equal(2, nextPiece.Speaker);
            Assert.Equal(WorkSigns.Weak, nextPiece.Sign);
            Assert.Equal("c1", second.Work.Call);
            Assert.Equal("speakers", second.Work.Job);
            Assert.Equal(2, second.Work.Seq);
            Assert.Equal("working", second.Work.State);
            Assert.Single(second.AddedSpeakers);
            Assert.Null(client.Broken);
        }
        finally
        {
            channel.Lines.Writer.Complete();
            await reading;
        }
    }

    [Fact]
    public async Task SnapshotMidWorkAndFurtherMessagesGiveFullResult()
    {
        var channel = new Mute();
        var client = new CallClient(channel);
        var updates = Channel.CreateUnbounded<WorkUpdate>();
        client.WorkChanged += (_, update) => updates.Writer.TryWrite(update);
        var reading = client.RunAsync();
        try
        {
            channel.Lines.Writer.TryWrite("""
                {"type":"snapshot","state":{"processing":"local","devices":{"mic":[],"system":[]},"notices":[],"session":null,"work":[
                  {"call":"c1","job":"speakers","seq":2,"state":"working","queue":0,"at_s":12.0,"duration_s":60.0,
                   "add":{"speakers":[
                     {"start_s":0.0,"end_s":2.0,"speaker":0,"sign":"sure"},
                     {"start_s":2.0,"end_s":4.0,"speaker":1,"sign":"manual"}]}}
                ]}}
                """);
            var snapshot = await Next(updates);
            Assert.Equal(2, snapshot.Work.Seq);
            Assert.Equal(12.0, snapshot.Work.AtS);
            Assert.Equal(60.0, snapshot.Work.DurationS);
            Assert.Equal(2, snapshot.Work.Speakers.Count);
            Assert.Equal(2, snapshot.AddedSpeakers.Count);
            Assert.Equal(WorkSigns.Manual, snapshot.Work.Speakers[1].Sign);

            channel.Lines.Writer.TryWrite(Work("c1", "speakers", 3, "done",
                """{"speakers":[{"start_s":4.0,"end_s":7.0,"speaker":2,"sign":"sure"}]}"""));
            var done = await Next(updates);
            Assert.Equal("done", done.Work.State);
            Assert.Equal(3, done.Work.Seq);
            Assert.Equal(3, done.Work.Speakers.Count);
            Assert.Equal(4.0, done.Work.Speakers[2].StartS);
            Assert.Single(done.AddedSpeakers);
            Assert.Equal("done", client.Works[("c1", "speakers")].State);
            Assert.Null(client.Broken);
            Assert.False(client.CoreLost);
        }
        finally
        {
            channel.Lines.Writer.Complete();
            await reading;
        }
    }

    [Fact]
    public async Task SeqGapRequestsSnapshotAndFullReplyReplacesPieces()
    {
        var channel = new Mute();
        var client = new CallClient(channel);
        var updates = Channel.CreateUnbounded<WorkUpdate>();
        client.WorkChanged += (_, update) => updates.Writer.TryWrite(update);
        var reading = client.RunAsync();
        try
        {
            channel.Lines.Writer.TryWrite(Work("c1", "speakers", 1, "working",
                """{"speakers":[{"start_s":0.0,"end_s":1.0,"speaker":0,"sign":"sure"}]}"""));
            var first = await Next(updates);
            Assert.Single(first.Work.Speakers);

            channel.Lines.Writer.TryWrite(Work("c1", "speakers", 3, "working",
                """{"speakers":[{"start_s":2.0,"end_s":3.0,"speaker":2,"sign":"weak"}]}"""));
            var gap = await Next(updates);
            Assert.Equal(2, gap.Work.Speakers.Count);
            Assert.Equal(3, gap.Work.Seq);

            using var command = JsonDocument.Parse(await NextSent(channel.Sent));
            Assert.Equal("work_snapshot", command.RootElement.GetProperty("command").GetString());
            Assert.Equal("c1", command.RootElement.GetProperty("args").GetProperty("call").GetString());
            var requestId = command.RootElement.GetProperty("id").GetInt32();

            // Until the snapshot reply, ordinary messages still append as usual.
            channel.Lines.Writer.TryWrite(Work("c1", "speakers", 4, "working",
                """{"speakers":[{"start_s":3.0,"end_s":4.0,"speaker":1,"sign":"sure"}]}"""));
            var ordinary = await Next(updates);
            Assert.Equal(3, ordinary.Work.Speakers.Count);

            channel.Lines.Writer.TryWrite(Work("c1", "speakers", 4, "working", """
                {"speakers":[
                  {"start_s":0.0,"end_s":1.0,"speaker":0,"sign":"sure"},
                  {"start_s":1.0,"end_s":2.0,"speaker":1,"sign":"weak"},
                  {"start_s":2.0,"end_s":3.0,"speaker":2,"sign":"weak"},
                  {"start_s":3.0,"end_s":4.0,"speaker":1,"sign":"sure"}]}
                """));
            var replaced = await Next(updates);
            Assert.Equal(4, replaced.Work.Speakers.Count);
            Assert.Equal(new[] { 0.0, 1.0, 2.0, 3.0 }, replaced.Work.Speakers.Select(piece => piece.StartS).ToArray());
            Assert.Equal(4, replaced.AddedSpeakers.Count);

            channel.Lines.Writer.TryWrite(
                "{\"type\":\"reply\",\"id\":" + requestId + ",\"ok\":true,\"changed\":false}");
            channel.Lines.Writer.TryWrite(Work("c1", "speakers", 5, "done",
                """{"speakers":[{"start_s":4.0,"end_s":5.0,"speaker":0,"sign":"manual"}]}"""));
            var done = await Next(updates);
            Assert.Equal("done", done.Work.State);
            Assert.Equal(5, done.Work.Speakers.Count);
            Assert.Null(client.Broken);
        }
        finally
        {
            channel.Lines.Writer.Complete();
            await reading;
        }
    }

    [Fact]
    public async Task UnknownJobDoesNotBreakClient()
    {
        var channel = new Mute();
        var client = new CallClient(channel);
        var updates = Channel.CreateUnbounded<WorkUpdate>();
        client.WorkChanged += (_, update) => updates.Writer.TryWrite(update);
        var reading = client.RunAsync();
        try
        {
            channel.Lines.Writer.TryWrite(Work("c1", "text", 1, "working",
                """{"text":[{"start_s":0.0,"end_s":1.0}]}""", "\"at_s\":695.0,\"duration_s\":3096.0"));
            var text = await Next(updates);
            Assert.Equal("text", text.Work.Job);
            Assert.Equal(695.0, text.Work.AtS);
            channel.Lines.Writer.TryWrite(Work("c1", "mystery", 1, "failed", extra: "\"reason\":\"error\""));
            channel.Lines.Writer.TryWrite(Work("c1", "speakers", 1, "working",
                """{"future":{"x":1},"speakers":[{"start_s":0.0,"end_s":1.0,"speaker":0,"sign":"sure"}]}"""));

            var update = await Next(updates);
            Assert.Equal("speakers", update.Work.Job);
            Assert.Single(update.Work.Speakers);
            Assert.False(updates.Reader.TryRead(out _));
            Assert.Null(client.Broken);
            Assert.False(client.CoreLost);
            Assert.True(client.Works.ContainsKey(("c1", "text")));
            Assert.False(client.Works.ContainsKey(("c1", "mystery")));
        }
        finally
        {
            channel.Lines.Writer.Complete();
            await reading;
        }
    }

    [Fact]
    public async Task SeqOneResetsPiecesAndFinishedWorkStays()
    {
        var channel = new Mute();
        var client = new CallClient(channel);
        var updates = Channel.CreateUnbounded<WorkUpdate>();
        client.WorkChanged += (_, update) => updates.Writer.TryWrite(update);
        var reading = client.RunAsync();
        try
        {
            channel.Lines.Writer.TryWrite(Work("c1", "speakers", 1, "working",
                """{"loudness":{"from":0,"values":[0.5,0.6]},"frames":[{"file":"frame-01.jpg","at_s":1.0,"cover":true}],"speakers":[{"start_s":0.0,"end_s":1.0,"speaker":0,"sign":"sure"}]}"""));
            await Next(updates);
            channel.Lines.Writer.TryWrite(Work("c1", "speakers", 2, "done"));
            var done = await Next(updates);
            Assert.Equal("done", done.Work.State);
            Assert.Equal("done", client.Works[("c1", "speakers")].State);
            Assert.Single(done.Work.Speakers);

            channel.Lines.Writer.TryWrite(Work("c1", "speakers", 1, "queued",
                """{"loudness":{"from":5,"values":[0.9]},"frames":[{"file":"frame-02.jpg","at_s":3.0,"cover":false}],"speakers":[{"start_s":2.0,"end_s":3.0,"speaker":1,"sign":"manual"}]}"""));
            var reset = await Next(updates);
            Assert.Equal(1, reset.Work.Seq);
            Assert.Equal("queued", reset.Work.State);
            Assert.Equal(0.0, reset.Work.Loudness[0]);
            Assert.Equal(0.9, reset.Work.Loudness[5]);
            var frame = Assert.Single(reset.Work.Frames);
            Assert.Equal("frame-02.jpg", frame.File);
            var piece = Assert.Single(reset.Work.Speakers);
            Assert.Equal(2.0, piece.StartS);
            Assert.Single(reset.AddedSpeakers);
            Assert.Single(reset.AddedFrames);
            Assert.Null(client.Broken);
        }
        finally
        {
            channel.Lines.Writer.Complete();
            await reading;
        }
    }

    [Fact]
    public async Task OverlapPieceHasTwoSpeakers()
    {
        var channel = new Mute();
        var client = new CallClient(channel);
        var updates = Channel.CreateUnbounded<WorkUpdate>();
        client.WorkChanged += (_, update) => updates.Writer.TryWrite(update);
        var reading = client.RunAsync();
        try
        {
            channel.Lines.Writer.TryWrite(Work("c1", "speakers", 1, "working",
                """{"speakers":[{"start_s":0.0,"end_s":4.2,"speakers":[0,2],"sign":"overlap"}]}"""));
            var update = await Next(updates);
            var piece = Assert.Single(update.Work.Speakers);
            Assert.Null(piece.Speaker);
            Assert.Equal(new[] { 0, 2 }, piece.Speakers);
            Assert.Equal(WorkSigns.Overlap, piece.Sign);
            Assert.Equal(4.2, piece.EndS);
            Assert.Null(client.Broken);
        }
        finally
        {
            channel.Lines.Writer.Complete();
            await reading;
        }
    }

    [Fact]
    public async Task ReviseReplacesAccumulatedSpeakers()
    {
        var channel = new Mute();
        var client = new CallClient(channel);
        var updates = Channel.CreateUnbounded<WorkUpdate>();
        client.WorkChanged += (_, update) => updates.Writer.TryWrite(update);
        var reading = client.RunAsync();
        try
        {
            channel.Lines.Writer.TryWrite(Work("c1", "speakers", 1, "working",
                """{"speakers":[{"start_s":0.0,"end_s":1.0,"speaker":0,"sign":"sure"},{"start_s":1.0,"end_s":2.0,"speaker":2,"sign":"weak"}]}"""));
            var first = await Next(updates);
            Assert.Null(first.RevisedSpeakers);
            Assert.Equal(2, first.Work.Speakers.Count);

            channel.Lines.Writer.TryWrite(Work("c1", "speakers", 2, "done", extra:
                """
                "revise":{"speakers":[
                  {"start_s":0.0,"end_s":1.0,"speaker":0,"sign":"weak"},
                  {"start_s":1.0,"end_s":2.0,"speaker":1,"sign":"sure"}]}
                """));
            var done = await Next(updates);
            var revised = done.RevisedSpeakers;
            Assert.NotNull(revised);
            Assert.Equal(2, revised!.Count);
            Assert.Equal(0.0, revised[0].StartS);
            Assert.Equal(1.0, revised[0].EndS);
            Assert.Equal(WorkSigns.Weak, revised[0].Sign);
            Assert.Equal(1, revised[1].Speaker);
            Assert.Equal(WorkSigns.Sure, revised[1].Sign);
            Assert.Equal(revised, done.Work.Speakers);
            Assert.Empty(done.AddedSpeakers);
            var stored = client.Works[("c1", "speakers")];
            Assert.Equal(2, stored.Speakers.Count);
            Assert.Equal(1, stored.Speakers[1].Speaker);
            Assert.Null(client.Broken);
        }
        finally
        {
            channel.Lines.Writer.Complete();
            await reading;
        }
    }

    [Fact]
    public async Task FindSpeakersSendsCall()
    {
        var channel = new Mute();
        var client = new CallClient(channel);
        var reading = client.RunAsync();
        try
        {
            var found = client.FindSpeakersAsync("2026-12-20_1405");
            using var command = JsonDocument.Parse(await NextSent(channel.Sent));
            Assert.Equal("find_speakers", command.RootElement.GetProperty("command").GetString());
            Assert.Equal("2026-12-20_1405", command.RootElement.GetProperty("args").GetProperty("call").GetString());
            var id = command.RootElement.GetProperty("id").GetInt32();
            channel.Lines.Writer.TryWrite("{\"type\":\"reply\",\"id\":" + id + ",\"ok\":true,\"changed\":true}");
            Assert.True(await found.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Null(client.Broken);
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
