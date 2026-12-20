using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public class GardenFeedTests
{
    private readonly GardenFeed feed = new();

    private static WorkUpdate Update(string job, string state, int seq = 1, int queue = 0, string? reason = null,
        double? atS = null, double? durationS = null, int? from = null, double[]? loudness = null,
        WorkSpeakerPiece[]? speakers = null, WorkSpeakerPiece[]? revised = null) =>
        new(new WorkJob("2026-01-01_0900", job, state, reason, queue, atS, durationS, seq,
                new double[WorkJob.LoudnessLength], [], []),
            from, loudness ?? [], [], speakers ?? [], revised);

    private static readonly WorkSpeakerPiece Piece = new(1.5, 4.0, 2, null, WorkSigns.Sure);

    [Fact]
    public void QueuedGivesPlace()
    {
        var call = Assert.Single(feed.Map(Update("loudness", "queued", queue: 3)));
        Assert.Equal(GardenDemoAction.Queue, call.Action);
        Assert.Equal(3, call.Number);
    }

    [Fact]
    public void WorkingStartsOnce()
    {
        feed.Map(Update("loudness", "queued", queue: 1));
        var first = Assert.Single(feed.Map(Update("loudness", "working", seq: 2)));
        Assert.Equal(new GardenCall(GardenDemoAction.Queue, 0), first);
        Assert.Empty(feed.Map(Update("loudness", "working", seq: 3)));
    }

    [Fact]
    public void LoudnessAndPlow()
    {
        feed.Map(Update("loudness", "working"));
        double[] values = [0.2, 0.7];
        var calls = feed.Map(Update("loudness", "working", seq: 2, atS: 12.5, durationS: 600, from: 40, loudness: values));
        Assert.Equal([GardenDemoAction.Loudness, GardenDemoAction.Plow], calls.Select(c => c.Action));
        Assert.Equal(40, calls[0].Number);
        Assert.Equal(values, calls[0].Values);
        Assert.Equal((12.5, 600.0), (calls[1].At, calls[1].Duration));
    }

    [Fact]
    public void SpeakersJobDoesNotPlow()
    {
        feed.Map(Update("speakers", "working"));
        var call = Assert.Single(feed.Map(Update("speakers", "working", seq: 2, atS: 30, durationS: 600, speakers: [Piece])));
        Assert.Equal(GardenDemoAction.Speakers, call.Action);
        Assert.Equal([Piece], call.Pieces);
    }

    [Fact]
    public void SpeakersDoneRevisesWithoutFinish()
    {
        feed.Map(Update("speakers", "working"));
        var call = Assert.Single(feed.Map(Update("speakers", "done", seq: 2, revised: [Piece])));
        Assert.Equal(GardenDemoAction.Revise, call.Action);
        Assert.Equal([Piece], call.Pieces);
    }

    [Fact]
    public void LoudnessDoneFinishes()
    {
        feed.Map(Update("loudness", "working"));
        Assert.Equal(GardenDemoAction.Finish, Assert.Single(feed.Map(Update("loudness", "done", seq: 2))).Action);
    }

    [Theory]
    [InlineData("skipped", "busy")]
    [InlineData("skipped", "offline")]
    [InlineData("failed", "error")]
    public void EndWithoutDoneStops(string state, string reason)
    {
        feed.Map(Update("loudness", "working"));
        var call = Assert.Single(feed.Map(Update("loudness", state, seq: 2, reason: reason)));
        Assert.Equal(new GardenCall(GardenDemoAction.Stop, State: state, Reason: reason), call);
    }

    [Fact]
    public void BackAfterBusyStartsAgain()
    {
        feed.Map(Update("loudness", "working"));
        feed.Map(Update("loudness", "skipped", seq: 2, reason: "busy"));
        Assert.Equal(GardenDemoAction.Queue, Assert.Single(feed.Map(Update("loudness", "working", seq: 1))).Action);
    }

    [Theory]
    [InlineData("frames")]
    [InlineData("text")]
    public void OtherJobsIgnored(string job) =>
        Assert.Empty(feed.Map(Update(job, "done", from: 0, loudness: [0.5], speakers: [Piece])));
}
