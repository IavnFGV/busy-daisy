using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>One sign on the speakers ribbon: where it stands, how high its stem is and who it shows.</summary>
/// <param name="X">Center of the sign, px from the left edge of the strip.</param>
/// <param name="Level">Stem step, 0..GardenLayout.MaxLevel-1; 0 is the lowest.</param>
/// <param name="Sign">One of WorkSigns; a merged sign is WorkSigns.Overlap.</param>
/// <param name="Speakers">Speakers it shows, in order; empty for unknown.</param>
/// <param name="Pieces">Pieces it stands for; more than one when signs were merged.</param>
public sealed record GardenMark(
    double X, int Level, string Sign, IReadOnlyList<int> Speakers, IReadOnlyList<WorkSpeakerPiece> Pieces)
{
    public bool HasUnknown => Pieces.Any(p => p.Sign == WorkSigns.Unknown || (p.Speaker == null && (p.Speakers == null || p.Speakers.Length == 0)));

    public string Label
    {
        get
        {
            var names = Speakers.Select(s => $"Собеседник {s}").ToList();
            if (HasUnknown) names.Add("не понятно, кто говорит");
            string list = string.Join(", ", names);
            return Sign switch
            {
                WorkSigns.Unknown => "Не понятно, кто говорит",
                WorkSigns.Weak => $"Похоже: {list}",
                WorkSigns.Overlap when names.Count >= 2 => $"Говорят вместе: {list}",
                WorkSigns.Manual => $"Назначен вручную: {list}",
                _ => list.Length > 0 ? list : "Не понятно, кто говорит"
            };
        }
    }
}

/// <summary>Places speaker signs on the ribbon above the loudness scale. Pure, no WPF.</summary>
public static class GardenLayout
{
    public const int MaxLevel = 4;

    /// <summary>
    /// A sign stands where its speaker starts talking (a change of speaker), left to right.
    /// Signs closer than signWidth go one step up; past MaxLevel steps they merge into one overlap sign.
    /// </summary>
    public static IReadOnlyList<GardenMark> Place(
        IReadOnlyList<WorkSpeakerPiece> pieces, double durationS, double width, double signWidth) => Place(pieces, durationS, width, signWidth, t => t / durationS * width, _ => 1);

    internal static IReadOnlyList<GardenMark> Place(IReadOnlyList<WorkSpeakerPiece> pieces, double durationS, double width, double signWidth, Func<double, double> position, Func<double, double> size, int maxLevels = MaxLevel)
    {
        if (pieces.Count == 0 || durationS <= 0 || width <= 0)
            return Array.Empty<GardenMark>();

        var gap = Math.Max(0, signWidth);
        var half = gap / 2;
        var marks = new List<Mark>();
        WorkSpeakerPiece? previousPiece = null;
        IReadOnlyList<int> previousSpeakers = Array.Empty<int>();

        foreach (var piece in pieces.OrderBy(p => p.StartS))
        {
            var speakers = SpeakersOf(piece);
            var sameSureRun = piece.Sign == WorkSigns.Sure
                && previousPiece is { Sign: WorkSigns.Sure }
                && speakers.Count == 1
                && previousSpeakers.Count == 1
                && speakers[0] == previousSpeakers[0];

            if (sameSureRun)
            {
                marks[^1].Pieces.Add(piece);
            }
            else
            {
                double x;
                var lo = half;
                var hi = width - half;
                if (lo > hi)
                {
                    x = width / 2;
                }
                else
                {
                    x = position(piece.StartS);
                    x = Math.Min(Math.Max(x, lo), hi);
                }

                marks.Add(new Mark(x, speakers, piece));
            }

            previousPiece = piece;
            previousSpeakers = speakers;
        }

        var placed = new List<Mark>();
        var lastAtLevel = new Mark?[maxLevels];
        foreach (var mark in marks)
        {
            var level = -1;
            for (var l = 0; l < maxLevels; l++)
            {
                var other = lastAtLevel[l];
                if (other is null || Math.Abs(mark.X - other.X) >= gap * (size(mark.Pieces[0].StartS) + size(other.Pieces[0].StartS)) / 2)
                {
                    level = l;
                    break;
                }
            }

            if (level >= 0)
            {
                mark.Level = level;
                lastAtLevel[level] = mark;
                placed.Add(mark);
            }
            else
            {
                Merge(lastAtLevel[0]!, mark);
            }
        }

        return placed
            .Select(m => new GardenMark(m.X, m.Level, m.Sign, m.Speakers, m.Pieces))
            .ToList();
    }

    private static IReadOnlyList<int> SpeakersOf(WorkSpeakerPiece piece)
    {
        if (piece.Speakers is { Length: > 0 } many)
            return many;
        if (piece.Speaker is { } one)
            return new[] { one };
        return Array.Empty<int>();
    }

    private static void Merge(Mark left, Mark incoming)
    {
        var seen = new HashSet<int>(left.Speakers);
        foreach (var speaker in incoming.Speakers)
        {
            if (seen.Add(speaker))
                left.Speakers.Add(speaker);
        }

        left.Pieces.AddRange(incoming.Pieces);
        left.Sign = WorkSigns.Overlap;
    }

    private sealed class Mark
    {
        public Mark(double x, IReadOnlyList<int> speakers, WorkSpeakerPiece piece)
        {
            X = x;
            Speakers = new List<int>(speakers);
            Pieces = new List<WorkSpeakerPiece> { piece };
            Sign = piece.Sign;
        }

        public double X { get; }
        public int Level { get; set; }
        public string Sign { get; set; }
        public List<int> Speakers { get; }
        public List<WorkSpeakerPiece> Pieces { get; }
    }
}
