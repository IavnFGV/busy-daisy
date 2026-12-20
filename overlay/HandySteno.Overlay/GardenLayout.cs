using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>One sign on the speakers ribbon: where it stands, how high its stem is and who it shows.</summary>
/// <param name="X">Center of the sign, px from the left edge of the strip.</param>
/// <param name="Level">Stem step, 0..GardenLayout.MaxLevel-1; 0 is the lowest.</param>
/// <param name="Sign">One of WorkSigns; a merged sign is WorkSigns.Overlap.</param>
/// <param name="Speakers">Speakers it shows, in order; empty for unknown.</param>
/// <param name="Pieces">Pieces it stands for; more than one when signs were merged.</param>
public sealed record GardenMark(
    double X, int Level, string Sign, IReadOnlyList<int> Speakers, IReadOnlyList<WorkSpeakerPiece> Pieces);

/// <summary>Places speaker signs on the ribbon above the loudness scale. Pure, no WPF.</summary>
public static class GardenLayout
{
    public const int MaxLevel = 4;

    /// <summary>
    /// A sign stands where its speaker starts talking (a change of speaker), left to right.
    /// Signs closer than signWidth go one step up; past MaxLevel steps they merge into one overlap sign.
    /// </summary>
    public static IReadOnlyList<GardenMark> Place(
        IReadOnlyList<WorkSpeakerPiece> pieces, double durationS, double width, double signWidth)
    {
        // Stub: one level, no merging. The full rules come with GardenLayoutTests.
        var marks = new List<GardenMark>();
        if (durationS <= 0 || width <= 0)
            return marks;
        int? last = null;
        foreach (var piece in pieces.OrderBy(p => p.StartS))
        {
            var speakers = piece.Speakers is { Length: > 0 } many ? many
                : piece.Speaker is { } one ? new[] { one } : Array.Empty<int>();
            var key = speakers.Length == 1 ? speakers[0] : (int?)null;
            if (key is not null && key == last && piece.Sign == WorkSigns.Sure)
                continue;
            last = key;
            var x = Math.Clamp(piece.StartS / durationS * width, signWidth / 2, width - signWidth / 2);
            marks.Add(new GardenMark(x, 0, piece.Sign, speakers, new[] { piece }));
        }
        return marks;
    }
}
