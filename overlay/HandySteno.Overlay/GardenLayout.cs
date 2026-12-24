using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>One sign above the scale: a daisy of whoever leads the talk from here, or a question.</summary>
/// <param name="X">Center of the sign, px from the left edge of the strip.</param>
/// <param name="Level">1 for a daisy, 0 for a question, which stands lower.</param>
/// <param name="Speaker">Null for a question.</param>
/// <param name="Pieces">Pieces the sign answers for: only this speaker's, or only unclear ones.</param>
public sealed record GardenMark(double X, int Level, int? Speaker, IReadOnlyList<WorkSpeakerPiece> Pieces)
{
    public double Start => Pieces[0].StartS;
    public string Label => Speaker switch
    {
        null when Pieces.All(p => p.Speaker != null && p.Speaker == Pieces[0].Speaker) => Speech.Of($"Похоже: {Name(Pieces[0].Speaker!.Value)}", $"Probably {Name(Pieces[0].Speaker!.Value)}"),
        null => Speech.Of("Не понятно, кто говорит", "Not clear who speaks"),
        { } speaker => Name(speaker),
    };

    private static string Name(int speaker) => speaker == 0 ? Speech.Of("Я", "Me") : Speech.Of($"Собеседник {speaker}", $"Speaker {speaker}");

    /// <summary>The same sign as it looks for another piece: before a change, for example.</summary>
    public GardenMark As(WorkSpeakerPiece piece) => this with { Speaker = piece.SureVoice, Level = piece.SureVoice == null ? 0 : 1 };
}

/// <summary>How high a sign stands in the zoom: those of the scale as there, those seen only in the zoom low, at the grass.</summary>
public enum GardenRow { New, Question, Daisy }

/// <summary>
/// Chooses the few places worth a sign. A sign at every change of speaker made a jungle of a real talk (#197):
/// 160-250 signs for half an hour. Pure, no WPF.
/// </summary>
public static class GardenLayout
{
    /// <summary>A shorter unclear voice is mostly a "yeah": it stays a gray blade of grass.</summary>
    public const double QuestionSeconds = 2;

    /// <summary>
    /// A daisy stands where a stretch of one speaker starts. The stretch must hold at least signWidth of the scale
    /// of that person's own speech, so daisies never touch and a closer look shows more of them.
    /// </summary>
    public static IReadOnlyList<GardenMark> Place(
        IReadOnlyList<WorkSpeakerPiece> pieces, double durationS, double width, double signWidth) =>
        durationS <= 0 ? [] : Place(pieces, width, signWidth, t => t / durationS * width, _ => 1, 0, durationS);

    /// <param name="position">Place of a moment on the strip, px. Needs to grow with time only between from and to.</param>
    /// <param name="size">How many times larger a sign is drawn there.</param>
    internal static IReadOnlyList<GardenMark> Place(IReadOnlyList<WorkSpeakerPiece> pieces, double width, double signWidth,
        Func<double, double> position, Func<double, double> size, double from, double to)
    {
        if (width <= 0) return [];
        var seen = pieces.Where(p => p.EndS >= from && p.StartS <= to).OrderBy(p => p.StartS).ToArray();
        double Px(double time) => position(Math.Clamp(time, from, to));
        // Measured in signs: 1 is the width of one sign at that place.
        double Length(WorkSpeakerPiece p) => (Px(p.EndS) - Px(p.StartS)) / Math.Max(1, signWidth * size(Math.Clamp(p.StartS, from, to)));

        var stretches = new List<Stretch>();
        foreach (var piece in seen)
        {
            if (piece.SureVoice is not { } speaker) continue;
            if (stretches.Count == 0 || stretches[^1].Speaker != speaker) stretches.Add(new(speaker));
            stretches[^1].Pieces.Add(piece);
            stretches[^1].Length += Length(piece);
        }
        // Drop the shortest first: the ones around it may turn out to be one long stretch.
        while (stretches.Count > 1)
        {
            int shortest = 0;
            for (int i = 1; i < stretches.Count; i++) if (stretches[i].Length < stretches[shortest].Length) shortest = i;
            if (stretches[shortest].Length >= 1) break;
            stretches.RemoveAt(shortest);
            if (shortest == 0 || shortest == stretches.Count || stretches[shortest - 1].Speaker != stretches[shortest].Speaker) continue;
            stretches[shortest - 1].Pieces.AddRange(stretches[shortest].Pieces);
            stretches[shortest - 1].Length += stretches[shortest].Length;
            stretches.RemoveAt(shortest);
        }

        double Inside(double time)
        {
            double half = Math.Min(signWidth * size(Math.Clamp(time, from, to)), width) / 2;
            return Math.Clamp(Px(time), half, width - half);
        }
        var daisies = stretches.Select(s => new GardenMark(Inside(s.Pieces[0].StartS), 1, s.Speaker, s.Pieces)).ToList();

        var questions = new List<GardenMark>();
        foreach (var run in Unclear(seen))
        {
            if (run.Sum(p => p.EndS - p.StartS) < QuestionSeconds) continue;
            double need = signWidth * size(Math.Clamp(run[0].StartS, from, to));
            double x = Inside(run[0].StartS);
            // Step aside from a stem or a head of a daisy.
            foreach (var daisy in daisies)
                if (Math.Abs(daisy.X - x) < need * .75) x = daisy.X + need * .75 <= width - need / 2 ? daisy.X + need * .75 : daisy.X - need * .75;
            if (questions.Count > 0 && x - questions[^1].X < need) questions[^1] = questions[^1] with { Pieces = [.. questions[^1].Pieces, .. run] };
            else questions.Add(new(x, 0, null, run));
        }
        return [.. daisies.Concat(questions).OrderBy(m => m.X)];
    }

    /// <summary>
    /// The signs of a zoomed part: every sign of the scale that starts there, and between them the ones the zoom has room for.
    /// A stretch that began before the part keeps its daisy there: it is not pulled in to the edge.
    /// </summary>
    /// <param name="closer">What <see cref="Place(IReadOnlyList{WorkSpeakerPiece}, double, double, Func{double, double}, Func{double, double}, double, double)"/> found for the part.</param>
    /// <param name="signOffset">How far a sign of the scale stands aside from its moment, px.</param>
    internal static IReadOnlyList<(GardenMark Mark, GardenRow Row)> Zoomed(IReadOnlyList<GardenMark> scale, IReadOnlyList<GardenMark> closer,
        double signWidth, Func<double, double> position, Func<double, double> size, double from, double to, Func<GardenMark, double> signOffset)
    {
        var known = new List<(GardenMark Mark, GardenRow Row)>();
        foreach (var mark in scale.Where(m => m.Start >= from && m.Start <= to))
        {
            var row = mark.Speaker == null ? GardenRow.Question : GardenRow.Daisy;
            double x = position(mark.Start) + signOffset(mark);
            // At the rim of the fisheye the scale is squeezed: heads must not pile up there.
            if (known.FindLastIndex(k => k.Row == row) is var last and >= 0 && x - known[last].Mark.X < signWidth * .7) continue;
            known.Add((mark with { X = x }, row));
        }
        var added = closer.Where(m => m.Start >= from && m.Start <= to && size(m.Start) > 1.05
            // A tall stem may pass by a low head, but not through it; the row of questions is too near for that.
            && known.All(k => k.Mark.Start != m.Start
                && Math.Abs(k.Mark.X - m.X) >= signWidth * size(m.Start) * (k.Row == GardenRow.Question ? 1 : .55)));
        return [.. added.Select(m => (m, GardenRow.New)).Concat(known)];
    }

    private static IEnumerable<List<WorkSpeakerPiece>> Unclear(IEnumerable<WorkSpeakerPiece> pieces)
    {
        var run = new List<WorkSpeakerPiece>();
        foreach (var piece in pieces)
        {
            if (piece.SureVoice == null) { run.Add(piece); continue; }
            if (run.Count > 0) yield return run;
            run = [];
        }
        if (run.Count > 0) yield return run;
    }

    private sealed class Stretch(int speaker)
    {
        public int Speaker { get; } = speaker;
        public List<WorkSpeakerPiece> Pieces { get; } = [];
        public double Length { get; set; }
    }
}
