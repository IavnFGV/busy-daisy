using HandySteno.Client;
using HandySteno.Motion;

namespace HandySteno.Overlay;

/// <summary>
/// The bed beside the name (#275): grass while the second model listens, a gardener who mows it when the check is over,
/// daisies for the doubtful words. Only time and numbers live here, BedView draws them.
/// </summary>
internal sealed class PhraseBed(double readyAt, string text)
{
    /// <summary>A shorter reply has no bed: its letters just darken.</summary>
    public const int LongWords = 6;
    public const double WordWidth = 13, LetterFade = .3;
    private const double PauseBeforeFade = .2, DaisyStep = .12;
    private static readonly double Grow = MotionTimings.Seconds("phrase-grow"), LongRun = MotionTimings.Seconds("phrase-run"),
        ShortRun = MotionTimings.Seconds("phrase-run-short"), Bloom = MotionTimings.Seconds("phrase-daisy"),
        PickTime = MotionTimings.Seconds("phrase-pick"), Fade = MotionTimings.Seconds("phrase-fade");

    private readonly List<(double Place, double At)> picks = [];

    /// <summary>The words shown while they were grey. A Ukrainian phrase gets others after the check.</summary>
    public string Text { get; set; } = text;
    public double? RunAt { get; private set; }
    /// <summary>As drawn; before the first picture, as wide as the words ask.</summary>
    public double Length { get; set; } = Count(text) * WordWidth;
    public IReadOnlyList<(double Place, double At)> Picks => picks;

    public static int Count(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
    public static double Unit(double value) => Math.Clamp(value, 0, 1);
    /// <summary>Where a doubtful word stands in the text, 0..1.</summary>
    public static double Place(Doubt doubt, string text) => Unit((doubt.At + doubt.Length / 2.0) / Math.Max(1, text.Length));
    public static double Ease(double p) => p * p * (3 - 2 * p);

    /// <summary>A bed that has been ready for long: a saved call, or no animation.</summary>
    public static PhraseBed Settled(string text) => new(double.NegativeInfinity, text) { RunAt = double.NegativeInfinity };

    public double Run => Count(Text) < LongWords ? 0 : Math.Clamp(Length / 230, ShortRun, LongRun);
    private double End => RunAt!.Value + Run;

    /// <summary>The second model has heard the phrase.</summary>
    public void Start(double now, bool animated) => RunAt ??= animated ? now : double.NegativeInfinity;

    /// <summary>The gardener is late: the phrase is ready without him.</summary>
    public void Finish(double now)
    {
        if (Running(now)) RunAt = double.NegativeInfinity;
    }

    public void Pick(double place, double now) => picks.Add((place, now));
    public void Unpick(double place) => picks.RemoveAll(pick => pick.Place == place);

    /// <summary>A daisy long gone is forgotten: when the choice is undone, it stands there again.</summary>
    public void Forget(double now) => picks.RemoveAll(pick => now >= pick.At + PickTime + Fade);

    public bool Running(double now) => RunAt != null && now < End;
    public double Grown(double now) => Ease(Unit((now - readyAt) / Grow));
    /// <summary>How much of the bed is mown, 0..1.</summary>
    public double Mown(double now) => RunAt == null ? 0 : now >= End ? 1 : Unit((now - RunAt.Value) / Run);
    /// <summary>How dark a word is, 0..1. It follows the gardener.</summary>
    public double Dark(int word, int words, double now) =>
        RunAt is not { } at ? 0 : Unit((now - at - Run * (word + .5) / Math.Max(1, words)) / LetterFade);
    public bool Read(double now) => RunAt != null && now >= End + LetterFade;
    public double Bloomed(int daisy, double now) => RunAt == null ? 0 : Unit((now - End - DaisyStep * daisy) / Bloom);
    public static double Picked(double at, double now) => Unit((now - at) / PickTime);

    /// <summary>What is left of the mown grass: all of it while there are doubtful words, then it fades.</summary>
    public double Stays(int doubts, double now)
    {
        if (RunAt == null || doubts > 0) return 1;
        var from = picks.Count > 0 ? picks.Max(pick => pick.At) + PickTime : End + PauseBeforeFade;
        return 1 - Unit((now - from) / Fade);
    }

    public bool Moving(double now) => now < readyAt + Grow
        || RunAt != null && now < End + Math.Max(PauseBeforeFade + Fade, Bloom + DaisyStep * 8)
        || picks.Any(pick => now < pick.At + PickTime + Fade);
}

/// <summary>The low grass over a draft. New blades come with new words.</summary>
internal sealed class DraftBed
{
    private static readonly double Grow = MotionTimings.Seconds("phrase-grow");
    private readonly List<double> born = [];

    public int Words => born.Count;

    public void Hear(string text, double now)
    {
        var words = PhraseBed.Count(text);
        if (words == 0) born.Clear();
        if (words < PhraseBed.LongWords) return;
        while (born.Count < words) born.Add(now);
    }

    public double Grown(int word, double now) => PhraseBed.Ease(PhraseBed.Unit((now - born[Math.Min(word, born.Count - 1)]) / Grow));
    public bool Moving(double now) => born.Count > 0 && now < born[^1] + Grow;
}
