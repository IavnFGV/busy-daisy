using System.Text.Json;
using System.Threading.Channels;
using BusyGarden.Support;
using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class ProjectTests
{
    private static SavedCall Call(string id, double start, double end, string kind = Kinds.Audio) =>
        new(id, DateTime.Today, (int)(end - start), 0, false, false, null, null,
            Kind: kind, Title: id, StartS: start, EndS: end, DurationS: end - start);

    [Theory]
    [InlineData(0, "a")]
    [InlineData(9.99, "a")]
    [InlineData(10, "b")]
    [InlineData(30, "b")]
    public void BoundaryBelongsToTheNextRecording(double at, string expected) =>
        Assert.Equal(expected, ProjectTimeline.At([Call("a", 0, 10), Call("b", 10, 30)], at)?.Id);

    [Fact]
    public void MissingAndEmptyPartsKeepTheirPlace()
    {
        SavedCall[] items = [Call("a", 0, 10) with { Missing = true }, Call("empty", 10, 10), Call("b", 10, 20)];
        Assert.True(ProjectTimeline.At(items, 5)!.Missing);
        Assert.Equal("b", ProjectTimeline.At(items, 10)!.Id);
        Assert.Null(ProjectTimeline.At([], 0));
    }

    [Fact]
    public void ReorderKeepsLocalTimeAndRemovalReturnsToTheBeginning()
    {
        SavedCall[] before = [Call("a", 0, 10), Call("b", 10, 30)];
        SavedCall[] after = [Call("b", 0, 20), Call("a", 20, 30)];
        Assert.Equal(2.5, ProjectTimeline.Preserve(before, after, 12.5));
        Assert.Equal(25.0, ProjectTimeline.Preserve(before, after, 5));
        Assert.Equal(0, ProjectTimeline.Preserve(before, [Call("a", 0, 10)], 12.5));
        Assert.Equal(1, ProjectTimeline.Preserve(before, [Call("b", 0, 1)], 12.5));
    }

    [Fact]
    public void ControlTogglesAndShiftSelectsTheVisibleRange()
    {
        var selection = new ProjectSelection();
        string[] order = ["a", "b", "c", "d"];
        selection.Choose("b", order, false);
        selection.Choose("d", order, true);
        Assert.Equal(["b", "c", "d"], selection.Ids.Order());
        selection.Choose("c", order, false);
        Assert.Equal(["b", "d"], selection.Ids.Order());
        selection.Choose("project", order, false);
        Assert.Equal(2, selection.Ids.Count);
        selection.Clear();
        Assert.Empty(selection.Ids);
    }

    [Fact]
    public void KindFiltersShowMembersWithTheirOwnerAndProjectsStayOneRow()
    {
        var project = Call("p", 0, 30, Kinds.Project) with { Items = [Call("a", 0, 10), Call("b", 10, 30, Kinds.Video)] };
        Assert.Single(Shelf.Group([project], ShelfFilter.All, DateTime.Today).Single().Calls);
        Assert.Single(Shelf.Group([project], ShelfFilter.Projects, DateTime.Today).Single().Calls);
        var video = Shelf.Group([project], ShelfFilter.Video, DateTime.Today).Single().Calls.Single();
        Assert.Equal(("b", "p"), (video.Id, video.Project));
    }

    [Fact]
    public void ProjectSharesAreWeightedByDurationAndEmptyProjectsDeserialize()
    {
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
        var row = JsonSerializer.Deserialize<SavedCall>("""
            {"id":"p","started":"","kind":"project","items":[],"parts":[
              {"start_s":0,"end_s":10,"parts":[[1,0.5],[2,0.5]]},
              {"start_s":10,"end_s":40,"parts":[[3,1]]}]}
            """, options)!;
        Assert.Equal(DateTime.MinValue, row.Started);
        Assert.Equal([new SpeakerShare(1, .125), new SpeakerShare(2, .125), new SpeakerShare(3, .75)], row.Parts);
    }

    [Fact]
    public async Task RepeatedLocalUtteranceNumbersStaySeparateAndOriginalTimesDoNotChange()
    {
        var core = new MinutesTests.Core();
        var client = new CallClient(core);
        core.Say("""
            {"type":"session_started","session":{"id":"p","kind":"project","phase":"done","past":true,"read_only":true,
             "elapsed_s":40,"items":[{"id":"a","title":"Первая","start_s":0,"end_s":10},{"id":"b","title":"Вторая","start_s":10,"end_s":40}],
             "parts":[],"utterances":[
              {"id":"a:0","call":"a","utterance":0,"start_s":0,"track":"system","parts":[{"offset":0,"start":2,"end":3,"text":"Один","label":"Лектор"}]},
              {"id":"b:0","call":"b","utterance":0,"start_s":10,"track":"system","parts":[{"offset":0,"start":2,"end":3,"text":"Два","label":"Лектор"}]}]}}
            """);
        core.End(); await client.RunAsync();
        Assert.Null(client.Broken);
        Assert.True(client.Project);
        Assert.Equal(2, client.Feed.Count);
        Assert.Equal(["a", "b"], client.Feed.Select(row => row.Call));
        Assert.Equal([2.0, 2.0], client.Feed.Select(row => row.Part.Start));
        Assert.Equal([2.0, 12.0], client.Feed.Select(row => row.Start));
        Assert.Equal(1, PlayerPlan.Heard(client.Feed, 12));
        Assert.Equal(["Первая", "Вторая"], client.Feed.Select(row => row.Heading));
    }

    [Fact]
    public async Task ProjectCommandsUseTheContract()
    {
        var core = new MinutesTests.Core();
        var client = new CallClient(core);
        var reading = client.RunAsync();
        await client.OpenProjectAsync("p");
        await client.RenameProjectAsync("p", "Лекция");
        await client.AddToProjectAsync("p", ["a", "b"]);
        await client.MoveInProjectAsync("p", "b", 0);
        await client.RemoveFromProjectAsync("p", "a");
        await client.DissolveProjectAsync("p");
        await client.DeleteProjectWithCallsAsync("p");
        core.End(); await reading;
        Assert.Equal(["open_project", "rename_project", "add_to_project", "move_in_project", "remove_from_project", "dissolve_project", "delete_project_with_calls"],
            core.Sent.Select(r => r.GetProperty("command").GetString()));
        Assert.All(core.Sent, r => Assert.Equal("p", r.GetProperty("args").GetProperty("project").GetString()));
        Assert.Equal(0, core.Sent[3].GetProperty("args").GetProperty("index").GetInt32());
    }

    [Fact]
    public void SeamsUseExactDurationAndDisappearAboveSixParts()
    {
        var project = Call("p", 0, 20.5, Kinds.Project) with { Items = [Call("a", 0, 10), Call("b", 10, 20.5)] };
        Assert.Equal(10 / 20.5, Shelf.Sign(project, null).Seams!.Single());
        Assert.Null(Shelf.Sign(project with { Items = Enumerable.Range(0, 7).Select(i => Call(i.ToString(), i, i + 1)).ToArray() }, null).Seams);
    }

    [Fact]
    public void StaleSelectionDoesNotOfferRecordingsNowInsideAProject()
    {
        var selection = new ProjectSelection();
        selection.Choose("a", ["a", "b"], false);
        selection.Choose("b", ["a", "b"], false);
        selection.Retain(["b"]);
        Assert.Equal(["b"], selection.Ids);
    }

    [Fact]
    public void CopyPreservesSectionAndLocalTime()
    {
        var part = new Part(0, 2, 3, "Слова", 1, "Лектор", null, null, false, false, false, false);
        FeedRow[] feed = [new(0, "system", 12, part, "b", 10, "Часть 2")];
        Assert.Contains("Часть 2" + Environment.NewLine + "[0:02]", MinutesText.Copy(feed));
        var forAi = MinutesText.ForAi(null, 30, [], [], feed);
        Assert.Contains("### Часть 2", forAi);
        Assert.Contains("[0:02]", forAi);
    }

    [Fact]
    public async Task CreationReturnsTheIdFromTheCoreAndSendsEverySelectedCall()
    {
        var core = new CreationCore();
        var client = new CallClient(core);
        var reading = client.RunAsync();
        Assert.Equal("project-created", await client.CreateProjectAsync(["a", "b"]));
        Assert.Equal(["a", "b"], core.Request.GetProperty("args").GetProperty("calls").EnumerateArray().Select(c => c.GetString()));
        core.Lines.Writer.Complete(); await reading;
    }

    private sealed class CreationCore : ICoreChannel
    {
        public Channel<string> Lines { get; } = Channel.CreateUnbounded<string>();
        public JsonElement Request { get; private set; }
        public IAsyncEnumerable<string> ReadAsync() => Lines.Reader.ReadAllAsync();
        public Task SendAsync(string line)
        {
            Request = JsonSerializer.Deserialize<JsonElement>(line);
            Lines.Writer.TryWrite($$"""{"type":"reply","id":{{Request.GetProperty("id")}},"ok":true,"changed":true,"project":"project-created"}""");
            return Task.CompletedTask;
        }
        public Task<EventError?> FailureAsync() => Task.FromResult<EventError?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
