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

    [Fact]
    public void ALongPlaceWithoutTextSaysWhereItEndsAndNamesNobody()
    {
        var gap = Row(0, 5, 3005, "", incomplete: true) with { Track = Tracks.Mic };
        var phrase = Row(1, 20, 30, "слова");
        Assert.Equal("не распознано до 50:05", MinutesText.Unheard(gap));
        Assert.Equal("[не распознано до 50:05]", MinutesText.Words(gap));
        foreach (var other in new[] { Row(2, 5, 19.9, ""), Row(3, 5, null, "") })
        {
            Assert.Equal("не распознано", MinutesText.Unheard(other));
            Assert.Equal("[не распознано]", MinutesText.Words(other));
        }
        Assert.False((gap with { Part = gap.Part with { Text = "вписано" } }).Unheard);
        // Nobody has listened there: it is not fifty minutes of my speech.
        Assert.Equal([1], SpeakersPlan.Lines([gap, phrase], [new Speaker(1, "Анна", 1)]).Select(line => line.Id));
        Assert.Equal([1], PlayerPlan.GardenSpeakers([gap, phrase], 3005).Select(piece => piece.Speaker));
        Assert.Null(PlayerPlan.Voice([gap], 100));
        Assert.Null(PlayerPlan.VoiceOf([gap])(100));
    }

    [Theory]
    [InlineData("\"phase\":\"done\",\"past\":true", true)] // A saved call has no file, its tracks lie beside the text (#302).
    [InlineData("\"phase\":\"done\",\"past\":false", true)] // It has just ended.
    [InlineData("\"phase\":\"live\",\"past\":false", false)]
    [InlineData("\"phase\":\"save_failed\",\"past\":false", false)]
    [InlineData("\"phase\":\"done\",\"past\":true,\"kind\":\"project\"", false)]
    [InlineData("\"phase\":\"done\",\"past\":true,\"read_only\":true", false)]
    [InlineData("\"phase\":\"done\",\"past\":true,\"file\":{\"state\":\"done\",\"stage\":\"done\",\"processed_s\":1,\"duration_s\":1,\"error\":null}", true)]
    [InlineData("\"phase\":\"done\",\"past\":true,\"file\":{\"state\":\"paused\",\"stage\":\"speech\",\"processed_s\":1,\"duration_s\":1,\"error\":null}", false)]
    public async Task TextOfACallIsHeardAgainLikeThatOfAFile(string fields, bool ready)
    {
        var core = new MinutesTests.Core();
        var client = new CallClient(core);
        core.Say("""{"type":"session_started","session":{"id":"a","folder":null,"elapsed_s":5,"lag_s":0,"queue":0,"speakers_state":"off","speakers":[],"can_undo":false,"drafts":{"mic":"","system":""},"stages":[],"utterances":[],"minutes":null,"minutes_items":[],"""
            + fields + "}}");
        core.End();
        await client.RunAsync();
        Assert.Null(client.Broken);
        Assert.Equal(ready, TextPlan.Ready(client));
    }

    [Theory]
    [InlineData(3, 1, "Распознали ещё 2 места. Осталось: 1.")]
    [InlineData(1, 0, "Распознали ещё 1 место. Теперь распознано всё.")]
    [InlineData(2, 2, "Послушали ещё раз: слов там не разобрать.")]
    public void ResultIsToldInWords(int before, int now, string words) => Assert.Equal(words, TextPlan.Heard(before, now));

    [Theory]
    [InlineData(1, 1, "Распознали часть. Осталось: 1.")] // A word was found, and the phrase is still incomplete.
    [InlineData(1, 3, "Распознали часть. Осталось: 3.")] // Words in the middle of a long place.
    [InlineData(2, 1, "Распознали ещё 1 место. Осталось: 1.")]
    public void APartOfAPlaceIsNotNothing(int before, int now, string words) => Assert.Equal(words, TextPlan.Heard(before, now, more: true));

    [Theory]
    [InlineData("", true)]
    [InlineData(""","file":{"state":"done","stage":"done","processed_s":1,"duration_s":1,"error":null}""", false)]
    public async Task WhatWasMissedInsideAPhraseIsHeardAgainInACall(string file, bool offered)
    {
        var core = new MinutesTests.Core();
        var client = new CallClient(core);
        core.Say("""{"type":"session_started","session":{"id":"a","folder":null,"elapsed_s":5,"lag_s":0,"queue":0,"speakers_state":"off","speakers":[],"can_undo":false,"drafts":{"mic":"","system":""},"stages":[],"utterances":[],"minutes":null,"minutes_items":[],"phase":"done","past":true"""
            + file + "}}");
        core.End();
        await client.RunAsync();
        Assert.Null(client.Broken);
        Assert.Equal(offered, TextPlan.Retries(client, TextPlan.Gaps([Row(1, 10, 14, "слова", incomplete: true)])));
        Assert.True(TextPlan.Retries(client, TextPlan.Gaps([Row(1, 10, 14, "")])));
        Assert.False(TextPlan.Retries(client, []));
    }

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
