using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class GardenLayoutTests
{
    private const double Sign = 14;

    private static WorkSpeakerPiece One(double start, int? speaker, string sign = WorkSigns.Sure) =>
        new(start, start + 1, speaker, null, sign);

    [Fact]
    public void SignsGoLeftToRightAndOneSureRunIsOneSign()
    {
        var marks = GardenLayout.Place(new[] { One(500, 2), One(0, 1), One(100, 1), One(800, 2, WorkSigns.Weak) }, 1000, 420, Sign);

        Assert.Equal(new[] { 1, 2, 2 }, marks.Select(m => m.Speakers.Single()));
        Assert.Equal(2, marks[0].Pieces.Count);
        Assert.True(marks.Zip(marks.Skip(1)).All(p => p.First.X <= p.Second.X));
    }

    [Fact]
    public void CrowdedSignsStepUpThenMerge()
    {
        var pieces = Enumerable.Range(0, 5).Select(i => One(i, i + 1)).ToArray();

        var marks = GardenLayout.Place(pieces, 1000, 420, Sign);

        Assert.Equal(new[] { 0, 1, 2, 3 }, marks.Select(m => m.Level));
        Assert.Equal(WorkSigns.Overlap, marks[0].Sign);
        Assert.Equal(new[] { 1, 5 }, marks[0].Speakers);
        Assert.Equal(2, marks[0].Pieces.Count);
    }

    [Fact]
    public void UnknownHasNoSpeakersAndOverlapKeepsBoth()
    {
        var marks = GardenLayout.Place(new[]
        {
            One(0, null, WorkSigns.Unknown),
            new WorkSpeakerPiece(500, 600, null, new[] { 1, 2 }, WorkSigns.Overlap),
        }, 1000, 420, Sign);

        Assert.Empty(marks[0].Speakers);
        Assert.Equal(new[] { 1, 2 }, marks[1].Speakers);
    }

    [Fact]
    public void NothingToPlace()
    {
        Assert.Empty(GardenLayout.Place(Array.Empty<WorkSpeakerPiece>(), 1000, 420, Sign));
        Assert.Empty(GardenLayout.Place(new[] { One(0, 1) }, 0, 420, Sign));
        Assert.Empty(GardenLayout.Place(new[] { One(0, 1) }, 1000, 0, Sign));
    }

    [Theory]
    [InlineData(372)]
    [InlineData(420)]
    [InlineData(900)]
    public void SignsStayInsideAndNeverTouchOnOneLevel(double width)
    {
        // An invented 30-minute recording: 40 pieces, 7 speakers, every kind of sign.
        var signs = new[] { WorkSigns.Sure, WorkSigns.Weak, WorkSigns.Unknown, WorkSigns.Overlap, WorkSigns.Manual };
        var pieces = Enumerable.Range(0, 40).Select(i =>
        {
            var start = i * 45.0 + i % 3 * 7;
            var sign = signs[i * 7 % signs.Length];
            return sign == WorkSigns.Overlap
                ? new WorkSpeakerPiece(start, start + 30, null, new[] { i % 7 + 1, (i + 3) % 7 + 1 }, sign)
                : new WorkSpeakerPiece(start, start + 30, sign == WorkSigns.Unknown ? null : i % 7 + 1, null, sign);
        }).ToArray();

        var marks = GardenLayout.Place(pieces, 1800, width, Sign);

        Assert.NotEmpty(marks);
        Assert.All(marks, m => Assert.InRange(m.X, Sign / 2, width - Sign / 2));
        Assert.All(marks, m => Assert.InRange(m.Level, 0, GardenLayout.MaxLevel - 1));
        foreach (var level in marks.GroupBy(m => m.Level))
        {
            var xs = level.Select(m => m.X).OrderBy(x => x).ToArray();
            Assert.All(xs.Zip(xs.Skip(1)), p => Assert.True(p.Second - p.First >= Sign - 1e-9));
        }
        Assert.Equal(pieces.Length, marks.Sum(m => m.Pieces.Count));
    }
    [Fact]
    public void MergeKeepsUnknownInLabel()
    {
        var marks = GardenLayout.Place(new[] { One(0, 1), One(1, 2), One(2, 3), One(3, 4), One(4, null, WorkSigns.Unknown) }, 1000, 420, Sign);
        Assert.True(marks[0].HasUnknown);
        Assert.Contains("Собеседник 1", marks[0].Label);
        Assert.Contains("не понятно", marks[0].Label);
    }
}
