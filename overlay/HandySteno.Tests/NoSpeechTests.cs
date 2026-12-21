using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

/// <summary>The words of a recording without speech: the row says them shortly, the window — in full (#155).</summary>
public sealed class NoSpeechTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 12, 0, 0);

    private static SavedCall Call(string id, string? noSpeech = null, bool missing = false) =>
        new SavedCall(id, Now, 300, 9, false, false, null, null) with { NoSpeech = noSpeech, Missing = missing };

    private static FileWork Work(string state, string stage = "speech", double? progress = null) =>
        new(state, stage, 0, 300, null, null, "a", "talk.mp4", progress);

    [Fact]
    public void RowTextsAreShortForEveryReason()
    {
        Assert.Equal("Речи нет: тишина", NoSpeech.Row("silence"));
        Assert.Equal("Звук есть, речи не найдено", NoSpeech.Row("sound"));
        Assert.Equal("Речи не найдено", NoSpeech.Row("unknown"));
    }

    [Fact]
    public void WindowTextsAreFullForEveryReason()
    {
        Assert.Equal("Речи не найдено: в записи тишина", NoSpeech.Window("silence"));
        Assert.Equal("Звук есть, но речи не найдено", NoSpeech.Window("sound"));
        Assert.Equal("Речи не найдено", NoSpeech.Window("unknown"));
    }

    [Fact]
    public void AReadyCallWithoutSpeechHasItsRowWords()
    {
        Assert.Equal("Речи нет: тишина", Shelf.State(Call("a", "silence")));
        Assert.Equal("Звук есть, речи не найдено", Shelf.State(Call("a", "sound")));
        Assert.Equal("Речи не найдено", Shelf.State(Call("a", "unknown")));
        // A file that is already done is ready too.
        Assert.Equal("Речи нет: тишина", Shelf.State(Call("a", "silence"), Work("done", "done")));
    }

    [Fact]
    public void WorkInProgressWinsOverNoSpeech()
    {
        var call = Call("a", "silence");
        Assert.Equal("Распознаётся, 44%", Shelf.State(call, Work("running", progress: 44.9)));
        Assert.Equal("Ждёт очереди", Shelf.State(call, Work("waiting")));
        Assert.Equal("Остановлено на 20%", Shelf.State(call, Work("paused", progress: 20)));
        Assert.Equal("Не распозналось", Shelf.State(call, Work("failed")));
    }

    [Fact]
    public void ProjectsAndErrorsSayTheirOwnState()
    {
        var project = Call("p", "silence") with { Kind = Kinds.Project };
        Assert.Equal("", Shelf.State(project, null));
        Assert.Equal("", Shelf.State(Call("a", "silence", missing: true)));
        Assert.Equal("", Shelf.State(Call("a")));
    }
}
