using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public class SpeakersPlanTests
{
    private static FeedRow Row(int id, double start, double end, int? speaker, string track = Tracks.System) =>
        new(id, track, start, new Part(0, start, end, "слова", speaker, "", "certain", null, false, false, false, false));

    [Fact]
    public void LinesGiveSharesOfSpeech()
    {
        var lines = SpeakersPlan.Lines([Row(0, 0, 10, null, Tracks.Mic), Row(1, 10, 20, 2), Row(2, 20, 60, 1), Row(3, 60, 80, 1), Row(4, 80, 100, null)],
            [new(1, "Собеседник 1", 2), new(2, "Собеседник 2", 1)]);
        Assert.Equal(["Я", "Собеседник 1", "Собеседник 2", "Не понятно, кто"], lines.Select(line => line.Name));
        Assert.Equal([.1, .6, .1, .2], lines.Select(line => Math.Round(line.Share, 6)));
        Assert.Equal([true, false, false, false], lines.Select(line => line.Mine));
        Assert.Null(lines[^1].Id);
        // «Послушать» starts from the longest reply.
        Assert.Equal(20, lines[1].Longest);
    }

    [Fact]
    public void SomebodyWithoutRepliesStaysInTheList()
    {
        var line = Assert.Single(SpeakersPlan.Lines([], [new(1, "Собеседник 1", 0)]));
        Assert.Equal((0, null), (line.Share, line.Longest));
    }

    [Fact]
    public void DanceComesBackToTheFirstHand()
    {
        var start = DanceShape.Frame(0);
        Assert.Equal(DanceShape.Count, start.Length);
        Assert.Equal(start, DanceShape.Frame(DanceShape.Seconds));
        Assert.True(start[0].X < 0 && DanceShape.Frame(DanceShape.Seconds / 2)[0].X > 0);
    }

    [Fact]
    public void DanceNeverJumpsAndStaysInTheButton()
    {
        var before = DanceShape.Frame(0);
        for (var t = 1 / 60.0; t <= DanceShape.Seconds; t += 1 / 60.0)
        {
            var now = DanceShape.Frame(t);
            for (var i = 0; i < now.Length; i++)
            {
                Assert.True(Math.Abs(now[i].X) + now[i].Half < 1.35 && Math.Abs(now[i].Y) + now[i].Half < 1.35);
                Assert.True(Math.Max(Math.Abs(now[i].X - before[i].X), Math.Abs(now[i].Y - before[i].Y)) < .12, $"Ray {i} at {t:0.00}");
            }
            before = now;
        }
    }
}
