using HandySteno.Client;
using HandySteno.Motion;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class GardenLayoutTests
{
    private const double Sign = 12;

    private static WorkSpeakerPiece One(double start, double end, int? speaker, string sign = WorkSigns.Sure) =>
        new(start, end, speaker, null, speaker == null ? WorkSigns.Unknown : sign);

    [Fact]
    public void OneDaisyPerStretchAndShortRepliesDoNotBreakIt()
    {
        // 1000 s over 1000 px: a stretch needs 12 s of one person's own speech.
        var marks = GardenLayout.Place([One(0, 40, 1), One(40, 43, 2), One(43, 80, 1), One(80, 120, 2), One(120, 121, 3)], 1000, 1000, Sign);

        Assert.Equal(new int?[] { 1, 2 }, marks.Select(m => m.Speaker));
        Assert.Equal(new double[] { 0, 80 }, marks.Select(m => m.Start));
        // The menu of the daisy covers only the replies of its own person.
        Assert.Equal(new double[] { 0, 43 }, marks[0].Pieces.Select(p => p.StartS));
    }

    [Fact]
    public void TheSameTalkShowsMoreDaisiesWhenEnlarged()
    {
        var pieces = Enumerable.Range(0, 100).Select(i => One(i * 10, i * 10 + 9, i % 4 + 1)).ToArray();
        var whole = GardenLayout.Place(pieces, 1000, 400, Sign);
        var part = GardenLayout.Place(pieces, 400, Sign, t => (t - 100) * 4, _ => 1, 100, 200);

        Assert.InRange(whole.Count, 1, 3);
        Assert.InRange(part.Count, 9, 12);
    }

    [Fact]
    public void ZoomKeepsTheSignsOfTheScaleHighAndDoesNotPullInTheOneBefore()
    {
        var pieces = Enumerable.Range(0, 100).Select(i => One(i * 10, i * 10 + 9, i % 4 + 1)).Append(One(1000, 1400, 5)).Append(One(1400, 1900, 6)).ToArray();
        var scale = GardenLayout.Place(pieces, 1900, 400, Sign);
        Assert.Contains(scale, m => m.Start == 1000);
        IReadOnlyList<(GardenMark Mark, GardenRow Row)> Part(double from, double to)
        {
            Func<double, double> place = t => (t - from) * 400 / (to - from);
            return GardenLayout.Zoomed(scale, GardenLayout.Place(pieces, 400, Sign, place, _ => 1.2, from, to), Sign, place, _ => 1.2, from, to, _ => 0);
        }

        var seam = Part(905, 1105);
        Assert.Equal(1000, Assert.Single(seam, m => m.Row == GardenRow.Daisy).Mark.Start);
        Assert.Contains(seam, m => m.Row == GardenRow.New && m.Mark.Start < 1000);
        Assert.All(seam, m => Assert.InRange(m.Mark.Start, 905, 1105));
        // Inside one long stretch there is nothing to show: its daisy stands earlier.
        Assert.Empty(Part(1100, 1300));
        // Squeezed signs do not pile up.
        var talk = Enumerable.Range(0, 20).Select(i => One(i * 50, i * 50 + 50, i % 2 + 1)).ToArray();
        var many = GardenLayout.Place(talk, 1000, 400, Sign);
        Assert.Equal(20, many.Count);
        var squeezed = GardenLayout.Zoomed(many, [], Sign, t => t * .1, _ => 1, 0, 1000, _ => 0).Select(s => s.Mark.X).ToArray();
        Assert.InRange(squeezed.Length, 5, 12);
        Assert.All(squeezed.Zip(squeezed.Skip(1)), p => Assert.True(p.Second - p.First >= Sign * .7));
    }

    [Fact]
    public void OnlyALongUnclearVoiceGetsAQuestion()
    {
        var marks = GardenLayout.Place([One(0, 100, 1), One(100, 100.5, null), One(101, 200, 1), One(200, 203, null),
            One(203, 300, 1), One(300, 304, 2, WorkSigns.Weak), One(304, 400, 1)], 400, 1000, Sign);

        var questions = marks.Where(m => m.Speaker == null).ToArray();
        Assert.Equal(new double[] { 200, 300 }, questions.Select(m => m.Start));
        Assert.Equal(new[] { "Не понятно, кто говорит", "Похоже: Собеседник 2" }, questions.Select(m => m.Label));
        Assert.Single(marks, m => m.Speaker == 1);
        Assert.All(questions, m => Assert.Equal(0, m.Level));
    }

    [Fact]
    public void NamedByHandAndTalkingTogetherAreOrdinaryDaisies()
    {
        var marks = GardenLayout.Place([One(0, 50, 2, WorkSigns.Manual), new(50, 100, null, [3, 1], WorkSigns.Overlap)], 100, 400, Sign);
        Assert.Equal(new int?[] { 2, 3 }, marks.Select(m => m.Speaker));
    }

    [Fact]
    public void NothingToPlaceAndAShortTalkStillHasADaisy()
    {
        Assert.Empty(GardenLayout.Place([], 1000, 420, Sign));
        Assert.Empty(GardenLayout.Place([One(0, 1, 1)], 0, 420, Sign));
        Assert.Empty(GardenLayout.Place([One(0, 1, 1)], 1000, 0, Sign));
        Assert.Equal(2, Assert.Single(GardenLayout.Place([One(0, 1, 1), One(1, 3, 2)], 1000, 420, Sign)).Speaker);
    }

    [Theory]
    [InlineData(372)]
    [InlineData(420)]
    [InlineData(1130)]
    public void ALongRealisticTalkStaysCalmAndDaisiesNeverTouch(double width)
    {
        // An invented talk as dense as real ones: 600 pieces in 50 minutes, a third of them short and unclear.
        var random = new Random(5);
        var pieces = new List<WorkSpeakerPiece>();
        double t = 0;
        while (t < 3000)
        {
            int lead = 1 + (int)(t / 200) * 5 % 6;
            double d = 2 + random.NextDouble() * 12;
            pieces.Add(One(t, t + d, lead));
            t += d;
            d = .3 + random.NextDouble();
            pieces.Add(One(t, t + d, random.Next(3) == 0 ? null : random.Next(1, 7)));
            t += d;
        }
        var marks = GardenLayout.Place(pieces, t, width, Sign);

        Assert.InRange(marks.Count, 3, 25);
        Assert.All(marks, m => Assert.InRange(m.X, Sign / 2, width - Sign / 2));
        var xs = marks.Where(m => m.Speaker != null).Select(m => m.X).ToArray();
        Assert.All(xs.Zip(xs.Skip(1)), p => Assert.True(p.Second - p.First >= Sign - 1e-6));
    }

    private static GardenScene Scene(params double[] signs) => new() { ChooseSigns = (_, _) => signs.ToHashSet() };

    [Fact]
    public void GardenerStopsOnlyWhereASignWillStand()
    {
        var scene = Scene(0, 60);
        WorkSpeakerPiece[] pieces = [One(0, 30, 1), One(30, 60, 2), One(60, 100, 3)];
        scene.OpenReady(100, new double[1000]);
        scene.FindSpeakers();
        Speakers(scene, "working", pieces);
        var planted = new HashSet<double>();
        for (double now = .05; now < 20; now += .05)
        {
            scene.Advance(now);
            foreach (var sign in scene.Signs) if (sign.Motion.State == "растёт") planted.Add(sign.Piece.StartS);
        }
        Assert.Equal(new double[] { 0, 60 }, planted.Order());
        // The one walked by still colors its grass.
        Assert.Equal("итог", scene.Signs[1].Motion.State);
    }

    [Fact]
    public void AnsweredQuestionIsReplacedOrJustTakenAway()
    {
        WorkSpeakerPiece[] before = [One(0, 50, 1), One(50, 60, null), One(60, 100, 1)];
        WorkSpeakerPiece[] after = [before[0], One(50, 60, 1, WorkSigns.Manual), before[2]];
        double[] left = [0];
        var scene = new GardenScene { ChooseSigns = (p, _) => p.Any(x => x.SureVoice == null) ? new HashSet<double> { 0, 50 } : left.ToHashSet() };
        scene.OpenReady(100, new double[1000], before);
        scene.ReviseReadySpeakers(after);
        Assert.Equal("GD-19", scene.Heroes[2].TransitionId);
        Assert.True(scene.Signs[1].Gone);
        Assert.Equal(before[1], scene.Signs[1].Previous);
        for (double now = .05; now < 10; now += .05)
        {
            scene.Advance(now);
            Assert.NotEqual("растёт", scene.Signs[1].Motion.State);
        }
        Assert.All(scene.Signs, s => Assert.False(s.Gone || s.Fresh || s.Previous != null));

        left = [0, 50];
        scene = new GardenScene { ChooseSigns = (_, _) => left.ToHashSet() };
        scene.OpenReady(100, new double[1000], before);
        scene.ReviseReadySpeakers(after);
        Assert.False(scene.Signs[1].Gone);
        Assert.Equal(before[1], scene.Signs[1].Previous);
    }

    private static void Speakers(GardenScene scene, string state, IReadOnlyList<WorkSpeakerPiece> added) =>
        scene.Apply(new WorkUpdate(new WorkJob("x", "speakers", state, null, 0, 100, 100, 1, [], [], []), null, [], [], added));
}
