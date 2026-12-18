using HandySteno.Overlay;
using HandySteno.Client;
using Xunit;

namespace HandySteno.Tests;

public class ConversationSearchTests
{
    [Theory]
    [InlineData("КАРТА", "карта")]
    [InlineData("Подъём", "подъем")]
    [InlineData("ПОДЪЕМ", "подъём")]
    [InlineData("Ёж и ёлка", "еЖ")]
    public void FindsIgnoringCaseAndYo(string text, string query)
    {
        Assert.Equal(new SearchHit(0, 0, query.Length), Assert.Single(ConversationSearch.Find([text], query)));
    }

    [Fact]
    public void KeepsEveryOccurrenceAndOriginalOffsets()
    {
        var hits = ConversationSearch.Find(["Ещё, еще и ЕЩЁ", "", "Еще"], "ещё");
        Assert.Equal([new SearchHit(0, 0, 3), new(0, 5, 3), new(0, 11, 3), new(2, 0, 3)], hits);
    }

    [Theory]
    [InlineData(0, 3, 1, 1)]
    [InlineData(2, 3, 1, 0)]
    [InlineData(0, 3, -1, 2)]
    [InlineData(-1, 3, 1, 0)]
    [InlineData(-1, 3, -1, 2)]
    [InlineData(0, 1, 1, 0)]
    [InlineData(0, 0, 1, -1)]
    public void MovesAndWraps(int current, int count, int direction, int expected) =>
        Assert.Equal(expected, ConversationSearch.Move(current, count, direction));

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("нет")]
    public void EmptyAndMissingQueryHaveNoHits(string query) => Assert.Empty(ConversationSearch.Find(["Речь"], query));

    [Fact]
    public void TreatsQueryAsLiteralAndKeepsText()
    {
        const string text = "[Ёж] [еж]";
        Assert.Equal([new SearchHit(0, 0, 4), new(0, 5, 4)], ConversationSearch.Find([text], "[еж]"));
        Assert.Equal("[Ёж] [еж]", text);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(120, 122)]
    public void FoundRowPointsToItsPlaceOnThePlayer(double shift, double expected)
    {
        var part = new Part(0, 2, 3, "Ещё", 1, "Лектор", null, null, false, false, false, false);
        FeedRow[] rows = [new(0, Tracks.System, 0, part with { Text = "Начало" }, "a"), new(0, Tracks.System, 1, part, "b", shift)];
        var hit = Assert.Single(ConversationSearch.Find(rows.Select(row => row.Part.Text), "еще"));
        Assert.Equal("b", rows[hit.Row].Call);
        Assert.Equal(expected, rows[hit.Row].Start);
        Assert.Equal(2, rows[hit.Row].Part.Start);
    }
}
