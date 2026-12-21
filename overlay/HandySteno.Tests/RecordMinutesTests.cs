using System.Text.Json;
using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public class RecordMinutesTests
{
    private static SavedCall Call(string? words = "Добрый день", string? kind = null, bool minutes = false, bool away = false, bool missing = false) =>
        new("a", DateTime.Now, 60, 0, minutes, away, null, words, Kind: kind, Missing: missing);

    [Fact]
    public void RowOffersItOnlyWithTextAndWithoutMinutes()
    {
        Assert.True(RecordMinutes.Offered(Call()));
        Assert.True(RecordMinutes.Offered(Call(kind: Kinds.Video)));
        Assert.False(RecordMinutes.Offered(Call(minutes: true)));
        Assert.False(RecordMinutes.Offered(Call(words: null)));
        Assert.False(RecordMinutes.Offered(Call(words: " ")));
        Assert.False(RecordMinutes.Offered(Call(kind: Kinds.Project)));
    }

    [Fact]
    public void RowWaitsForTheCallAndForTheRecognition()
    {
        Assert.True(RecordMinutes.Allowed(Call(), null, busy: false));
        Assert.True(RecordMinutes.Allowed(Call(), new("done", "done", 0, 60, null), busy: false));
        Assert.False(RecordMinutes.Allowed(Call(), null, busy: true));
        foreach (var state in new[] { "waiting", "running", "paused", "failed" })
            Assert.False(RecordMinutes.Allowed(Call(), new(state, "speech", 0, 60, null), busy: false));
        Assert.False(RecordMinutes.Allowed(Call(missing: true), null, busy: false));
        Assert.False(RecordMinutes.Allowed(Call(away: true), null, busy: false));
    }

    private static async Task<CallClient> Opened(string? file = null, string phase = "done", int? speaker = 1, string kind = "call",
        bool readOnly = false, string? minutes = null, bool words = true)
    {
        var core = new MinutesTests.Core();
        var client = new CallClient(core);
        core.Say(JsonSerializer.Serialize(new
        {
            type = "session_started",
            session = new
            {
                id = "a", past = phase == "done", phase, kind, read_only = readOnly,
                file = file == null ? null : new { state = file, stage = file == "done" ? "done" : "speech", processed_s = 0, duration_s = 60 },
                minutes = minutes == null ? null : new { state = minutes, waiting = 0, held = 0, complete = false, usage = new { requests = 0, cost_usd = 0 } },
                utterances = !words || kind == Kinds.Project ? Array.Empty<object>() : new object[]
                {
                    new { id = 0, track = "system", parts = new[] { new { offset = 0, start = 1, end = 2, text = "Добрый день", speaker, label = "Собеседник",
                        overlap = false, manual = false, pending = false, incomplete = false } } },
                },
            },
        }));
        _ = client.RunAsync(); // Not ended: a lost core allows nothing.
        for (var i = 0; i < 200 && client.Id == null; i++) await Task.Delay(10);
        Assert.Null(client.Broken);
        Assert.Equal("a", client.Id);
        return client;
    }

    [Fact]
    public async Task OpenedRecordingFollowsTheSameRules()
    {
        var ready = await Opened(file: "done");
        Assert.True(RecordMinutes.Offered(ready) && RecordMinutes.Allowed(ready));
        Assert.True(RecordMinutes.Allowed(await Opened()));
        Assert.False(RecordMinutes.Allowed(await Opened(phase: "live")));
        Assert.False(RecordMinutes.Allowed(await Opened(file: "running", readOnly: true)));
        Assert.False(RecordMinutes.Allowed(await Opened(file: "running")));
        Assert.True(RecordMinutes.Offered(await Opened(minutes: "off")));
        Assert.False(RecordMinutes.Offered(await Opened(minutes: "finishing")));
        Assert.False(RecordMinutes.Offered(await Opened(words: false)));
        Assert.False(RecordMinutes.Offered(await Opened(kind: Kinds.Project)));
    }

    [Fact]
    public async Task SpeakersComeFirstOnlyWhereTheyCanBeFound()
    {
        Assert.True(RecordMinutes.NeedsSpeakers(await Opened(file: "done", speaker: null)));
        Assert.False(RecordMinutes.NeedsSpeakers(await Opened(file: "done", speaker: 1)));
        // A call of this program has no source file to look through.
        Assert.False(RecordMinutes.NeedsSpeakers(await Opened(speaker: null)));
    }
}
