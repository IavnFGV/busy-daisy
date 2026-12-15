namespace HandySteno.Client;

// The JSON contract from ARCHITECTURE.md. Names are snake_case on the wire.

public sealed record Device(string Id, string Name)
{
    public override string ToString() => Name; // Shown by lists and read by screen readers.
}

public sealed record Notice(string Code, string Level, string Message);
public sealed record Speaker(int Id, string Name, int Count);
/// <summary>One model being loaded: waiting, loading, ready or failed. Total is 0 when steps are unknown.</summary>
public sealed record Stage(string Id, string State, int Done, int Total);

/// <summary>Bytes of RAM: the core, everything in use on its computer, and all there is.</summary>
public sealed record Memory(long Core, long Used, long Total);
public sealed record Utterance(int Id, string Track, Part[] Parts);

public sealed record Part(
    int Offset, double Start, double? End, string Text, int? Speaker, string Label, string? Certainty,
    string? Reason, bool Overlap, bool Manual, bool Pending, bool Incomplete);

/// <summary>One bubble of the conversation: a phrase, or a piece of it said by one person.</summary>
public sealed record FeedRow(int Utterance, string Track, double Order, Part Part)
{
    public bool Mine => Track == Tracks.Mic;
}

public static class Tracks
{
    public const string Mic = "mic";
    public const string System = "system";
}

public enum Phase { Idle, Loading, Live, Saving, Done }

public sealed class CoreException(string message) : Exception(message);
