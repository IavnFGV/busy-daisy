using System.Text.Json;
using System.Threading.Channels;
using BusyGarden.Support;
using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public class BulkDeleteTests
{
    private static SavedCall Call(string id, bool file = false, string? project = null) =>
        new(id, DateTime.Today, 60, 0, false, false, null, null, FromFile: file, Title: id, Project: project);

    private static SavedCall Project(string id, params SavedCall[] items) =>
        Call(id) with { Kind = Kinds.Project, Items = items.Select(item => item with { Project = id }).ToArray() };

    private static readonly SavedCall[] Library = [Call("a"), Call("b", file: true), Project("P", Call("c"), Call("d")), Project("Q", Call("e"), Call("f"))];

    private static BulkPlan Plan(string ids, bool keep = false, string busy = "") =>
        BulkDelete.Plan(Library, ids.Select(id => id.ToString()).ToArray(), keep, call => busy.Contains(call.Id) ? "занята" : null);

    private static string Ids(IEnumerable<SavedCall> calls) => string.Concat(calls.Select(call => call.Id).Order());

    [Fact]
    public void EveryRecordingIsCountedOnce()
    {
        var plan = Plan("acP");
        Assert.Equal(("acd", "P", ""), (Ids(plan.Records), Ids(plan.Projects), Ids(plan.Owners)));
        Assert.Equal("Удалить 3 записи и 1 проект?", BulkDelete.Question(plan));
        var (records, projects) = BulkDelete.Chosen(Library, ["a", "c", "P"]);
        Assert.Equal(("a", "P"), (Ids(records), Ids(projects)));
    }

    [Fact]
    public void KeptRecordsOfAProjectAreNotDeletedEvenWhenChosen()
    {
        var plan = Plan("acP", keep: true);
        Assert.Equal(("a", "P"), (Ids(plan.Records), Ids(plan.Projects)));
        Assert.Equal("Удалить 1 запись и 1 проект? Записи проекта останутся", BulkDelete.Question(plan));
        Assert.Equal("Удалить 2 проекта, а записи оставить?", BulkDelete.Question(Plan("PQ", keep: true)));
        Assert.DoesNotContain("корзину", BulkDelete.Details(Plan("PQ", keep: true)));
    }

    [Fact]
    public void BusyRecordingsStayWithTheirProjectAndTheReason()
    {
        var plan = Plan("aPe", busy: "ad");
        Assert.Equal(("ce", "", "P", "Q"), (Ids(plan.Records), Ids(plan.Projects), Ids(plan.KeptProjects), Ids(plan.Owners)));
        var text = BulkDelete.Details(plan, hidden: 1);
        Assert.Contains("Останутся: «a» — занята; «d» — занята.", text);
        Assert.Contains("останется проект «P»", text);
        Assert.Contains("исчезнут и из проекта «Q»", text);
        Assert.Contains("не видно в списке: 1", text);
        Assert.True(Plan("a", busy: "a").Nothing);
        Assert.Equal("Сейчас удалить нельзя", BulkDelete.Question(Plan("a", busy: "a")));
    }

    [Fact]
    public void ReasonsAreSaidInOrder()
    {
        Assert.Null(BulkDelete.Reason(Call("a"), null, false, false));
        Assert.Contains("идёт", BulkDelete.Reason(Call("a"), "a", true, true));
        Assert.Contains("окне", BulkDelete.Reason(Call("a"), "b", true, true));
        Assert.Contains("распознаётся", BulkDelete.Reason(Call("a"), null, true, false));
    }

    [Fact]
    public void OnlyLooseRecordingsGatherIntoAProject()
    {
        Assert.True(BulkDelete.CanGather(Library, ["a", "b"]));
        Assert.False(BulkDelete.CanGather(Library, ["a"]));
        Assert.False(BulkDelete.CanGather(Library, ["a", "b", "c"]));
        Assert.False(BulkDelete.CanGather(Library, ["a", "b", "P"]));
    }

    [Theory]
    [InlineData(1, 0, "1 запись")]
    [InlineData(22, 0, "22 записи")]
    [InlineData(11, 5, "11 записей и 5 проектов")]
    [InlineData(0, 2, "2 проекта")]
    public void CountsAreRussian(int records, int projects, string words) => Assert.Equal(words, BulkDelete.Count(records, projects));

    [Fact]
    public void TheResultNamesWhatHasStayed()
    {
        var answer = new DeletedItems(["a"], [], [new("b", "busy", "Сначала закройте окно записи.")], "u");
        Assert.Equal("Удалено: 1 запись. Остались: «Б» — сначала закройте окно записи.", BulkDelete.Result(answer, _ => "Б"));
        var many = new DeletedItems([], [], Enumerable.Range(0, 7).Select(i => new ItemError($"{i}", "busy", "Занята.")).ToArray());
        Assert.StartsWith("Ничего не удалено. Остались: «0» — занята; ", BulkDelete.Result(many, id => id));
        Assert.EndsWith(" и ещё 2.", BulkDelete.Result(many, id => id));
        Assert.Equal("Возвращено: 1 запись и 1 проект. Ещё в корзине: «b» — нет.",
            BulkDelete.Returned(new(["a"], ["P"], [new("b", "storage", "Нет.")]), id => id));
    }

    [Fact]
    public void SelectAllReplacesTheChoiceAndForgetsTheAnchor()
    {
        var selection = new ProjectSelection();
        selection.Choose("a", ["a", "b", "c"], false);
        selection.Set(["b", "c"]);
        Assert.Equal(["b", "c"], selection.Ids.Order());
        selection.Choose("a", ["a", "b", "c"], true);
        Assert.Equal(["a", "b", "c"], selection.Ids.Order());
    }

    [Fact]
    public async Task CommandsUseTheContract()
    {
        var core = new Answers();
        var client = new CallClient(core);
        var reading = client.RunAsync();
        var gone = await client.DeleteItemsAsync(["a"], ["P"], keepCalls: true);
        Assert.Equal(("mark", "project_kept", "a"), (gone.Undo, gone.Skipped.Single().Code, gone.Deleted.Single()));
        var back = await client.RestoreItemsAsync("mark");
        Assert.Equal(("a", "b"), (back.Restored.Single(), back.Failed.Single().Id));
        var args = core.Sent[0].GetProperty("args");
        Assert.Equal(("a", "P", true), (args.GetProperty("calls")[0].GetString(), args.GetProperty("projects")[0].GetString(), args.GetProperty("keep_calls").GetBoolean()));
        Assert.Equal("mark", core.Sent[1].GetProperty("args").GetProperty("undo").GetString());
        core.Lines.Writer.Complete();
        await reading;
    }

    private sealed class Answers : ICoreChannel
    {
        public Channel<string> Lines { get; } = Channel.CreateUnbounded<string>();
        public List<JsonElement> Sent { get; } = [];
        public IAsyncEnumerable<string> ReadAsync() => Lines.Reader.ReadAllAsync();
        public Task SendAsync(string line)
        {
            var request = JsonDocument.Parse(line).RootElement.Clone();
            Sent.Add(request);
            var body = request.GetProperty("command").GetString() == "delete_items"
                ? """ "deleted":["a"],"projects":[],"skipped":[{"id":"P","code":"project_kept","message":"Занято."}],"undo":"mark" """
                : """ "restored":["a"],"projects":[],"failed":[{"id":"b","code":"storage","message":"Нет."}] """;
            Lines.Writer.TryWrite($$"""{"type":"reply","id":{{request.GetProperty("id")}},"ok":true,"changed":true,{{body}}}""");
            return Task.CompletedTask;
        }
        public Task<EventError?> FailureAsync() => Task.FromResult<EventError?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
