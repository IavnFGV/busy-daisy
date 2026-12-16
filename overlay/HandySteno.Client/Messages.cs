namespace HandySteno.Client;

// The JSON contract from docs/architecture.md. Names are snake_case on the wire.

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
/// <summary>Where new calls are saved. Cloud: the folder is synchronised by OneDrive.</summary>
public sealed record RecordingsFolder(string Folder, bool Default, bool Cloud);
/// <summary>Muted: the microphone of the call is off in Windows, null when there is none. LeftOff: one no longer used is still off.</summary>
public sealed record Microphone(bool? Muted, bool LeftOff);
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
