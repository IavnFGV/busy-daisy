using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public class GardenDemoStreamTests
{
    private readonly GardenDemoStream stream = new();

    [Theory]
    [InlineData("20000000-lekcia", 0, 1980, 10)]
    [InlineData("20000000-planerka", 2.5, 1500, 10)]
    [InlineData("20000000-zametka", 5, 240, 5)]
    public void StepsFollowCoreTempo(string call, double start, int duration, int count)
    {
        var events = stream.Events.Where(e => e.Call == call).ToArray();
        var chunks = events.Where(e => e.Action == GardenDemoAction.Loudness).ToArray();
        Assert.Equal(count, chunks.Length);
        for (int step = 0; step < count; step++)
        {
            var chunk = chunks[step];
            Assert.Equal(start + (step + 1) * .25, chunk.Time);
            Assert.Equal(step * 100, chunk.Number);
            Assert.Equal(100, chunk.Values!.Length);
            var next = events[Array.IndexOf(events, chunk) + 1];
            Assert.Equal(GardenDemoAction.Plow, next.Action);
            Assert.Equal(chunk.Time, next.Time);
            Assert.Equal(duration * (step + 1) / 10.0, next.At);
            Assert.Equal((double)duration, next.Duration);
        }
        Assert.Equal(count == 10 ? GardenDemoAction.Finish : GardenDemoAction.Stop, events[^1].Action);
        if (count == 5) Assert.Equal("failed", events[^1].State);
    }

    [Fact]
    public void QueuesAndRevisionFollowWorkOrder()
    {
        var events = stream.Events;
        Assert.Equal(events.OrderBy(e => e.Time), events);
        var queue = events.Where(e => e.Call == "20000000-staroe" && e.Action == GardenDemoAction.Queue);
        Assert.Equal(new[] { 3, 2, 1 }, queue.Select(e => e.Number));
        Assert.Equal("offline", events.Last(e => e.Call == "20000000-staroe").Reason);
        var lecture = events.Where(e => e.Call == "20000000-lekcia").ToArray();
        var pieces = lecture.Where(e => e.Action == GardenDemoAction.Speakers).SelectMany(e => e.Pieces!).ToArray();
        Assert.Equal(new[] { WorkSigns.Sure, WorkSigns.Weak, WorkSigns.Unknown, WorkSigns.Overlap, WorkSigns.Manual }, pieces.Take(5).Select(p => p.Sign));
        Assert.Equal(GardenDemoAction.Revise, lecture[^2].Action);
        Assert.Equal(WorkSigns.Weak, lecture[^2].Pieces![0].Sign);
        Assert.Equal(1, lecture[^2].Pieces![1].Speaker);
    }

    [Fact]
    public void SilenceAndBusyHaveDistinctEndings()
    {
        var silence = stream.Events.Where(e => e.Call == GardenDemoStream.Silence).ToArray();
        Assert.All(silence.Where(e => e.Action == GardenDemoAction.Loudness).SelectMany(e => e.Values!), value => Assert.Equal(0d, value));
        Assert.Equal(GardenDemoAction.NoSpeech, silence[^2].Action);
        Assert.Equal("silence", silence[^2].Reason);
        var busy = stream.Events.Where(e => e.Call == GardenDemoStream.Busy).ToArray();
        var pause = busy.Single(e => e.Action == GardenDemoAction.Stop);
        var resume = busy.Last(e => e.Action == GardenDemoAction.Queue && e.Number == 0);
        Assert.Equal("busy", pause.Reason);
        Assert.Equal(3, resume.Time - pause.Time);
        var continued = busy.First(e => e.Action == GardenDemoAction.Loudness && e.Time > resume.Time);
        Assert.Equal(resume.Time + .25, continued.Time);
        Assert.Equal(500, continued.Number);
        Assert.Equal(stream.End, busy[^1].Time);
        Assert.Equal(GardenDemoAction.Finish, busy[^1].Action);
    }
}
