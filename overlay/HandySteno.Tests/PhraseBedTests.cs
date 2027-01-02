using System.Text.Json;
using System.Threading.Channels;
using BusyGarden.Support;
using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

/// <summary>The bed beside the name (#275).</summary>
public sealed class PhraseBedTests
{
    private const string Long = "один два три четыре пять шесть семь восемь";

    [Fact]
    public void LettersStayGreyUntilTheSecondModelHasHeard()
    {
        var bed = new PhraseBed(10, Long);
        Assert.Equal(0, bed.Dark(0, 8, 1000));
        Assert.False(bed.Read(1000));
        Assert.Equal(0, bed.Mown(1000));
        Assert.False(bed.Moving(1000)); // A long wait costs no frames.
    }

    [Fact]
    public void WordsDarkenBehindTheGardener()
    {
        var bed = new PhraseBed(10, Long);
        bed.Start(11, animated: true);
        var middle = 11 + bed.Run / 2;
        Assert.InRange(bed.Mown(middle), .49, .51);
        Assert.True(bed.Dark(0, 8, middle) > bed.Dark(3, 8, middle));
        Assert.Equal(0, bed.Dark(7, 8, middle));
        Assert.True(bed.Read(11 + bed.Run + .31));
        Assert.All(Enumerable.Range(0, 8), word => Assert.Equal(1, bed.Dark(word, 8, 11 + bed.Run + .31)));
    }

    [Fact]
    public void ShortReplyHasNoRunAndALongOneRunsAtMostASecond()
    {
        var brief = new PhraseBed(0, "да, хорошо");
        brief.Start(1, animated: true);
        Assert.Equal(0, brief.Run);
        Assert.False(brief.Running(1));
        Assert.True(brief.Read(1.31));
        Assert.Equal(1, new PhraseBed(0, string.Join(' ', Enumerable.Repeat("слово", 90))).Run);
        Assert.InRange(new PhraseBed(0, "а б в г д е").Run, .34, .36);
    }

    [Fact]
    public void LateGardenerLeavesThePhraseReady()
    {
        var bed = new PhraseBed(0, Long);
        bed.Finish(1); // Not checked yet: it must stay grey.
        Assert.False(bed.Read(1));
        bed.Start(1, animated: true);
        bed.Finish(1.1);
        Assert.True(bed.Read(1.1));
    }

    [Fact]
    public void WithoutAnimationEverythingIsReadyAtOnce()
    {
        var bed = new PhraseBed(double.NegativeInfinity, Long);
        bed.Start(5, animated: false);
        Assert.True(bed.Read(5));
        Assert.Equal((1, 1, 1), (bed.Mown(5), bed.Bloomed(3, 5), bed.Dark(7, 8, 5)));
        Assert.Equal(0, bed.Stays(0, 5));
        Assert.False(bed.Moving(5));
    }

    [Fact]
    public void BedGoesWithTheLastDoubt()
    {
        var bed = PhraseBed.Settled(Long);
        Assert.Equal(1, bed.Stays(1, 100));
        bed.Pick(.5, 100);
        Assert.Equal(1, bed.Stays(0, 100.4));
        Assert.True(bed.Moving(100.4));
        Assert.Equal(0, bed.Stays(0, 101.2));
        Assert.False(bed.Moving(101.2));
        bed.Unpick(.5);
        Assert.Empty(bed.Picks);
    }

    [Fact]
    public void DaisyComesBackWhenTheChoiceIsUndone()
    {
        var bed = PhraseBed.Settled(Long);
        bed.Pick(.5, 100);
        bed.Forget(100.3); // The answer of the core comes while it still flies.
        Assert.Single(bed.Picks);
        bed.Forget(102);
        Assert.Empty(bed.Picks);
        Assert.Equal(1, bed.Stays(1, 102));
    }

    [Fact]
    public void GrassOfADraftStartsWithALongPhraseAndNeverShrinks()
    {
        var bed = new DraftBed();
        bed.Hear("раз два три", 1);
        Assert.Equal(0, bed.Words);
        bed.Hear("раз два три четыре пять шесть", 2);
        bed.Hear("пять шесть семь восемь девять десять", 3);
        Assert.Equal(6, bed.Words);
        Assert.True(bed.Moving(2.1));
        Assert.False(bed.Moving(3));
        bed.Hear("", 4);
        Assert.Equal(0, bed.Words);
    }

    [Fact]
    public void RowsWithTheSameDoubtsLookTheSame()
    {
        FeedRow Row(params Doubt[] doubts) => new(1, "mic", 0, new Part(0, 0, 1, "ворнинг", null, "Я", null, null, false, false, false, false, null, doubts));
        Assert.True(Row(new Doubt(0, 7, "warning", 0)).Shows(Row(new Doubt(0, 7, "warning", 0))));
        Assert.False(Row(new Doubt(0, 7, "warning", 0)).Shows(Row()));
        Assert.Equal(.5, PhraseBed.Place(new Doubt(0, 7, "warning", 0), "ворнинг"));
    }

    [Fact]
    public async Task APhraseWithoutACheckIsToldApartFromACheckedOne()
    {
        var core = new Core();
        var client = new CallClient(core);
        string Phrase(string state) => $$$"""{"type":"utterance","utterance":{"id":1,"track":"mic","parts":[{"offset":0,"start":0,"end":1,"text":"ворнинг","label":"Я"{{{state}}}}]}}""";
        core.Lines.Writer.TryWrite("""{"type":"session_started","session":{"id":"c1","phase":"live","utterances":[]}}""");
        List<FeedRow> seen = [];
        client.Feed.CollectionChanged += (_, e) => seen.AddRange(e.NewItems?.OfType<FeedRow>() ?? []);
        foreach (var state in new[] { ",\"checking\":true", ",\"checking\":false,\"unchecked\":true", "" }) core.Lines.Writer.TryWrite(Phrase(state));
        core.Lines.Writer.Complete();
        await client.RunAsync();
        Assert.Null(client.Broken);
        Assert.Equal([(true, false), (false, true), (false, false)], seen.Select(row => (row.Part.Checking, row.Part.Unchecked)));
    }

    private sealed class Core : ICoreChannel
    {
        public Channel<string> Lines { get; } = Channel.CreateUnbounded<string>();
        public IAsyncEnumerable<string> ReadAsync() => Lines.Reader.ReadAllAsync();
        public Task SendAsync(string line) => Task.CompletedTask;
        public Task<EventError?> FailureAsync() => Task.FromResult<EventError?>(null);
        public ValueTask DisposeAsync() => default;
    }
}
