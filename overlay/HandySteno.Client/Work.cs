namespace HandySteno.Client;

/// <summary>Signs of a speaker piece: sure, weak, unknown, overlap or manual.</summary>
public static class WorkSigns
{
    public const string Sure = "sure";
    public const string Weak = "weak";
    public const string Unknown = "unknown";
    public const string Overlap = "overlap";
    public const string Manual = "manual";

    internal static string Normalize(string? sign) =>
        sign is Sure or Weak or Unknown or Overlap or Manual ? sign : Unknown;
}

/// <summary>A piece of voice detection. Overlap has two or more Speakers instead of Speaker.</summary>
public sealed record WorkSpeakerPiece(
    double StartS, double EndS, int? Speaker, int[]? Speakers, string Sign = WorkSigns.Unknown)
{
    /// <summary>Whose voice it is, the first one when several talk at once. Null when nobody is sure.</summary>
    public int? SureVoice => Sign is WorkSigns.Unknown or WorkSigns.Weak ? null : Speaker ?? (Speakers is { Length: > 0 } ? Speakers[0] : null);
}

/// <summary>One background work over a recording, with all pieces collected so far.</summary>
public sealed record WorkJob(
    string Call, string Job, string State, string? Reason, int Queue, double? AtS, double? DurationS, int Seq,
    double[] Loudness, IReadOnlyList<RecordingFrame> Frames, IReadOnlyList<WorkSpeakerPiece> Speakers)
{
    public const int LoudnessLength = 1000;
}

/// <summary>Raised for every work message: the whole work and only the pieces that just arrived.
/// RevisedSpeakers holds the final pieces when revise.speakers came; null otherwise.</summary>
public sealed record WorkUpdate(
    WorkJob Work, int? AddedLoudnessFrom, IReadOnlyList<double> AddedLoudness,
    IReadOnlyList<RecordingFrame> AddedFrames, IReadOnlyList<WorkSpeakerPiece> AddedSpeakers,
    IReadOnlyList<WorkSpeakerPiece>? RevisedSpeakers = null);
