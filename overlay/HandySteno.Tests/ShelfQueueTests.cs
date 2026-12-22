using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

/// <summary>The queue of files in the list: places, the filter «В работе» and the words of the state (design/queue-rows.html).</summary>
public sealed class ShelfQueueTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 12, 0, 0);

    private static SavedCall Call(string id, int minutesAgo = 0, string? kind = null) =>
        new(id, Now.AddMinutes(-minutesAgo), 300, 9, false, false, null, null, 0, null, true, null, kind ?? Kinds.Audio);

    private static FileWork Job(string call, string state, double? progress = null) =>
        new(state, "speech", 0, 300, null, null, call, call, progress);

    [Fact]
    public void WaitingFilesAreNumberedInTheOrderOfTheCore()
    {
        FileWork[] jobs = [Job("run", "running"), Job("b", "waiting"), Job("done", "done"), Job("a", "waiting")];
        Assert.Equal(1, Shelf.QueuePlace(jobs, "b"));
        Assert.Equal(2, Shelf.QueuePlace(jobs, "a"));
        Assert.Null(Shelf.QueuePlace(jobs, "run"));
        Assert.Null(Shelf.QueuePlace(jobs, "nothing"));
    }

    [Fact]
    public void QueueGoesRunningThenWaitingByPlaceThenStopped()
    {
        FileWork[] jobs = [Job("w2", "waiting"), Job("run", "running", 44), Job("w1", "waiting"), Job("stop", "paused", 20), Job("done", "done")];
        // The core keeps w2 before w1, so w2 is first in the queue whatever their dates.
        var project = Call("p", kind: Kinds.Project) with { Items = [Call("w1", 5), Call("old", 9)] };
        SavedCall[] calls = [Call("stop", 1), Call("w2", 2), project, Call("run", 3), Call("done", 4)];
        var queue = Shelf.Queue(calls, call => jobs.FirstOrDefault(job => job.Call == call.Id), jobs);
        Assert.Equal("", queue.Name);
        Assert.Equal(["run", "w2", "w1", "stop"], queue.Calls.Select(call => call.Id));
        Assert.Equal("p", queue.Calls.Single(call => call.Id == "w1").Project);
    }

    [Fact]
    public void StateSaysThePlaceAndWhereItStopped()
    {
        Assert.Equal("В очереди: 2-й", Shelf.State(Job("a", "waiting"), place: 2));
        Assert.Equal("Ждёт очереди", Shelf.State(Job("a", "waiting")));
        Assert.Equal("Ждёт конца звонка", Shelf.State(Job("a", "waiting"), call: true, place: 1));
        Assert.Equal("Остановлено на 20%", Shelf.State(Job("a", "paused", 20)));
        Assert.True(Shelf.InWork(Job("a", "paused")));
        Assert.False(Shelf.InWork(Job("a", "done")));
        Assert.False(Shelf.InWork(null));
    }
}
