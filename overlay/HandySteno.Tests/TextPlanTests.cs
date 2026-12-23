using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public class TextPlanTests
{
    private static FeedRow Row(int id, double start, double? end, string text, bool incomplete = false, bool pending = false) =>
        new(id, Tracks.System, start, new Part(0, start, end, text, 1, "", "certain", null, false, false, pending, incomplete));

    [Fact]
    public void GapsAreEmptyAndIncompleteRepliesInOrder()
    {
        var gaps = TextPlan.Gaps([Row(0, 40, 45, ""), Row(1, 10, 14, "слова", incomplete: true), Row(2, 20, 25, "слова"), Row(3, 50, null, ""), Row(4, 60, 61, "", pending: true)]);
        Assert.Equal([10, 40, 50], gaps.Select(gap => gap.Start));
        Assert.Equal([true, false, false], gaps.Select(gap => gap.Partly));
        Assert.Equal([4, 5, null], gaps.Select(gap => gap.Length));
    }

    [Theory]
    [InlineData(3, 1, "Распознали ещё 2 места. Осталось: 1.")]
    [InlineData(1, 0, "Распознали ещё 1 место. Теперь распознано всё.")]
    [InlineData(2, 2, "Послушали ещё раз: слов там не разобрать.")]
    public void ResultIsToldInWords(int before, int now, string words) => Assert.Equal(words, TextPlan.Heard(before, now));

    [Theory]
    [InlineData("Лекция: карта?", "Лекция  карта.txt")]
    [InlineData("  ...", "Запись.txt")]
    public void NameOfTheFileIsAcceptedByWindows(string title, string name) => Assert.Equal(name, TextPlan.FileName(title));

    [Theory]
    [InlineData(true, 2, "Текст получился таким же.")]
    [InlineData(false, 0, "Распознали заново.")]
    [InlineData(false, 2, "Распознали заново. Не распознано: 2 места.")]
    public void ResultOfTheWholeIsToldInWords(bool same, int gaps, string words) => Assert.Equal(words, TextPlan.HeardAll(same, gaps));

    [Fact]
    public void OnlyAnotherTextIsOffered()
    {
        Assert.Null(TextPlan.Other(null));
        Assert.Equal("Вернуть прежний текст", TextPlan.Other("earlier"));
        Assert.Equal("Вернуть новый текст", TextPlan.Other("later"));
    }
}
