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
/// <summary>Where new calls are saved. Cloud: the folder is synchronised by OneDrive. SoundDays: older sound is thrown away, null is never.</summary>
public sealed record RecordingsFolder(string Folder, bool Default, bool Cloud, int? SoundDays = null);
/// <summary>Muted: the microphone of the call is off in Windows, null when there is none. LeftOff: one no longer used is still off.</summary>
public sealed record Microphone(bool? Muted, bool LeftOff);

/// <summary>A model that can keep the minutes. Place: cloud or local. Key: none, memory, saved, or null when no key is needed.</summary>
public sealed record MinutesModel(string Id, string Name, string Place, string Address, string Model, string? Key)
{
    public bool Cloud => Place == "cloud";
    public bool Ready => Key != "none";
}

/// <summary>Who keeps the minutes of this call and how it goes. Held: turns that may not be sent without asking.</summary>
public sealed record MinutesStatus(
    string State, string? Provider, string? Model, string? Place, int Waiting, int Held, bool Complete,
    MinutesError? Error, double? RetryS, int? UpdatedS, MinutesUsage Usage)
{
    public bool On => State != "off";
    public bool Cloud => Place == "cloud";
}

public sealed record MinutesError(string Code, string Message);
public sealed record MinutesUsage(int Requests, double? CostUsd);
/// <summary>Turns on the minutes. Consent: the text of this call may go to the cloud.</summary>
public sealed record MinutesRequest(string Provider, bool Consent);

/// <summary>A topic, question, decision or action. It points to the word of the turn where it was said.</summary>
public sealed record MinuteItem(
    string Id, string Kind, string Text, int? Utterance, int? Offset, int? Speaker, string? Label,
    MinuteOwner? Owner, string? Due, MinuteAnswer? Answer, MinutePlace? Cancelled)
{
    public bool Open => Kind == "question" && Answer == null;
}

public sealed record MinuteOwner(int? Speaker, string Label);
public sealed record MinuteAnswer(string Text);
public sealed record MinutePlace(int? Utterance);

/// <summary>A call in the folder. Topic and Words help to recognise it. Away: its files are only in the cloud.</summary>
public sealed record SavedCall(
    string Id, DateTime Started, int LengthS, long Bytes, bool Minutes, bool Away, string? Topic, string? Words, long Sound = 0);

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
