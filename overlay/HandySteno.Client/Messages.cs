using System.Text.Json;
using System.Text.Json.Serialization;

namespace HandySteno.Client;

// The JSON contract from docs/architecture.md. Names are snake_case on the wire.

public sealed record Device(string Id, string Name)
{
    public override string ToString() => Name; // Shown by lists and read by screen readers.
}

public sealed record Notice(string Code, string Level, string Message);
/// <summary>A call the core finished from its journal after a crash. Title is null when the user never named it.</summary>
public sealed record RecoveredCall(string Id, string? Title);
/// <summary>What is missing from a text. State: partial, unread, or in a question also phrases, damaged and away.</summary>
public sealed record Lacks(string State, IReadOnlyList<double>? LostAfterS = null, double? TextUntilS = null, double? SoundS = null, int Phrases = 0);
/// <summary>Old sound that is the only copy of some words: it waits for the answer of a person.</summary>
public sealed record WaitingSound(string Call, string? Title, Lacks Why);
/// <summary>One question about all of them. Another folder, term, set or reason is another Id, and an answer to the old one is refused.</summary>
public sealed record SoundQuestion(string Id, IReadOnlyList<WaitingSound> Items);
public sealed record Speaker(int Id, string Name, int Count)
{
    public string Name { get => NameOnWire.Shown(field)!; init; } = Name;
}
/// <summary>One model being loaded: waiting, loading, ready or failed. Total is 0 when steps are unknown.</summary>
public sealed record Stage(string Id, string State, int Done, int Total);

/// <summary>Bytes of RAM: the core, everything in use on its computer, and all there is.</summary>
public sealed record Memory(long Core, long Used, long Total);
/// <summary>Where new calls are saved. Damaged: the settings could not be read, so the folder may be another one. Cloud: the folder is synchronised by OneDrive. SoundDays: older sound is thrown away, null is never.</summary>
public sealed record RecordingsFolder(string Folder, bool Default, bool Cloud, int? SoundDays = null, string SpeechModel = "parakeet", bool Damaged = false);
/// <summary>Muted: the microphone of the call is off in Windows, null when there is none. LeftOff: one no longer used is still off.</summary>
/// <param name="Doubt">The icon was wrong: "heard" while the user can be heard, otherwise "unknown". Null when there is no doubt.</param>
/// <param name="Unreliable">It went wrong again and again, so the core does not ask any more.</param>
/// <param name="Ask">A question to the user, "first" or "again", or null.</param>
public sealed record Microphone(
    bool? Muted, bool LeftOff, string? Doubt = null, bool Unreliable = false, string? Ask = null, MicCheck? Check = null)
{
    /// <summary>There is a microphone to switch, even if nobody knows its state.</summary>
    public bool Present => Muted != null || Doubt != null;
    public bool Heard => Doubt == "heard";
}

/// <summary>The check of the button, Step out of Steps. Seen: for each step nothing, press, windows or field.
/// Reading: the answer is taken, the next step is coming.</summary>
/// <param name="Outcome">Null until the end, then works, field, presses, nothing or unclear.</param>
public sealed record MicCheck(int Step, int Steps, string[] Seen, bool Reading, string? Outcome);

/// <summary>
/// A model that can keep the minutes. Place: local, network (a server at home) or cloud.
/// Key: none, optional, memory, saved, or null when no key is needed. Address: empty until the user enters that of the own server.
/// </summary>
public sealed record MinutesModel(
    string Id, string Name, string Place, string Address, string Model, string? Key, string[]? Models = null, MinutesCheck? Check = null)
{
    public const string OwnId = "own";
    public bool Own => Id == OwnId;
    /// <summary>The program Codex with the subscription of the user. It is asked once, after the call.</summary>
    public bool Codex => Id == "codex";
    /// <summary>The text leaves this computer, so the consent is needed.</summary>
    public bool Cloud => Place != "local";
    public bool Ready => Key != "none" && Address != "";
}

/// <summary>For the journal: a request of the core. Outcome: ok, stopped, waiting while there is still no answer, or the code of the error.</summary>
/// <param name="Size">Letters in the request.</param>
public sealed record Outside(string Operation, string Who, string Outcome, long Ms, int? Size = null);

/// <summary>State: checking, ok or failed. Message says what went wrong.</summary>
public sealed record MinutesCheck(string State, string? Message, double? Seconds);

/// <summary>For this call and the next ones. Detail: short, usual or full. The money is for this month and all clouds;
/// SpentUsd is null when it cannot be read, Unpriced counts requests whose price is unknown.</summary>
public sealed record MinutesOptions(int EveryS, string Detail, double? LimitUsd, double? SpentUsd, int Unpriced);

/// <summary>Who keeps the minutes of this call and how it goes. Held: turns that may not be sent without asking.</summary>
public sealed record MinutesStatus(
    string State, string? Provider, string? Model, string? Place, int Waiting, int Held, bool Complete,
    MinutesError? Error, double? RetryS, int? UpdatedS, MinutesUsage Usage)
{
    public bool On => State != "off";
    /// <summary>The text leaves this computer.</summary>
    public bool Cloud => Place != "local";
}

public sealed record MinutesQueueItem(string Call, string State, string? Reason)
{
    public bool Active => State is "waiting" or "running";
}

public sealed record MinutesError(string Code, string Message);
public sealed record MinutesUsage(int Requests, double? CostUsd);
/// <summary>Turns on the minutes. Consent: the text of this call may leave the computer, but only to the address, the model
/// and the place the user has seen. If the core knows others by now, it refuses.</summary>
public sealed record MinutesRequest(string Provider, bool Consent, string? Address = null, string? Model = null, string? Place = null)
{
    public static MinutesRequest For(MinutesModel shown) => new(shown.Id, shown.Cloud, shown.Address, shown.Model, shown.Place);
}

/// <summary>A topic, question, decision or action. It points to the word of the turn where it was said.</summary>
public sealed record MinuteItem(
    string Id, string Kind, string Text, int? Utterance, int? Offset, int? Speaker, string? Label,
    MinuteOwner? Owner, string? Due, MinuteAnswer? Answer, MinutePlace? Cancelled, string? Summary = null)
{
    public string? Label { get => NameOnWire.Shown(field); init; } = Label;
    public bool Open => Kind == "question" && Answer == null;
}

public sealed record MinuteOwner(int? Speaker, string Label)
{
    public string Label { get => NameOnWire.Shown(field)!; init; } = Label;
}
public sealed record MinuteAnswer(string Text);
public sealed record MinutePlace(int? Utterance);

/// <summary>A call in the folder. Topic and Words help to recognise it. Away: its files are only in the cloud.</summary>
/// <param name="Title">Null for a call of this program: the design names it.</param>
/// <param name="Kind">call, video or audio; an older core sends none.</param>
/// <param name="Marked">The user said this file is a call. Its kind stays as it is.</param>
/// <param name="Parts">Who spoke how long, in order. Null until the core knows.</param>
/// <param name="Frames">Pictures of a video, in the folder of the recording.</param>
public sealed record SavedCall(
    string Id, [property: JsonConverter(typeof(RecordingDateConverter))] DateTime Started, int LengthS, long Bytes, bool Minutes, bool Away, string? Topic, string? Words, long Sound = 0,
    FileWork? File = null, bool FromFile = false, string? Title = null, string? Kind = null, bool Marked = false,
    [property: JsonConverter(typeof(RecordingSharesConverter))] IReadOnlyList<SpeakerShare>? Parts = null, IReadOnlyList<RecordingFrame>? Frames = null,
    IReadOnlyList<SavedCall>? Items = null, double? DurationS = null, string? Project = null, int Index = 0,
    double StartS = 0, double EndS = 0, bool Missing = false, string? Folder = null, FileError? Error = null,
    string? NoSpeech = null, Lacks? Unread = null)
{
    public bool Imported => FromFile || File != null;

    /// <summary>The kind, guessed for an older core: a file without a known picture is sound.</summary>
    public string Sort => Kind ?? (Imported ? Kinds.Audio : Kinds.Call);

    /// <summary>Shown among calls: one of this program or a file the user has called one.</summary>
    public bool Call => Sort == Kinds.Call || Marked;
}

/// <summary>Video Descriptor is on this computer. Offered: the user has answered the offer to move its records.</summary>
/// <param name="Progress">Null when nothing is being moved.</param>
public sealed record VdImport(bool Found, bool Offered, VdProgress? Progress = null);
/// <summary>Records looked through. Total: null while they are still being counted.</summary>
public sealed record VdProgress(int Done, int? Total);

/// <summary>How the move went. Before: moved by an earlier run. Notes: moved, but with something to know.</summary>
/// <param name="Folder">Where the records were read. Shown to the user only, never sent with reports.</param>
public sealed record VdReport(int Moved, int Before, int Projects, IReadOnlyList<VdProblem> Failed, IReadOnlyList<VdProblem> Notes, string? Folder = null);
public sealed record VdProblem(string Title, string Reason);

public static class Kinds
{
    public const string Call = "call";
    public const string Video = "video";
    public const string Audio = "audio";
    public const string Project = "project";
}

public sealed class RecordingDateConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        reader.GetString() is "" ? DateTime.MinValue : reader.GetDateTime();
    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}

public sealed class RecordingSharesConverter : JsonConverter<IReadOnlyList<SpeakerShare>>
{
    public override IReadOnlyList<SpeakerShare>? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        return Read(document.RootElement, options);
    }

    public static IReadOnlyList<SpeakerShare>? Read(JsonElement value, JsonSerializerOptions options)
    {
        if (value.ValueKind == JsonValueKind.Null) return null;
        var entries = value.EnumerateArray().ToArray();
        if (entries.Length == 0 || entries[0].ValueKind == JsonValueKind.Array)
            return entries.Select(e => e.Deserialize<SpeakerShare>(options)).ToArray();
        var total = entries.Sum(e => Math.Max(0, e.GetProperty("end_s").GetDouble() - e.GetProperty("start_s").GetDouble()));
        return entries.SelectMany(e =>
        {
            var weight = total > 0 ? Math.Max(0, e.GetProperty("end_s").GetDouble() - e.GetProperty("start_s").GetDouble()) / total : 0;
            var shares = e.GetProperty("parts").Deserialize<SpeakerShare[]>(options) ?? [];
            return shares.Length == 0 ? new[] { new SpeakerShare(null, weight) }
                : shares.Select(p => p with { Share = p.Share * weight });
        }).ToArray();
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<SpeakerShare> value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value.ToArray(), options);
}

/// <summary>A share of the whole recording said by one speaker, null when nobody is known. On the wire: [speaker, share].</summary>
[JsonConverter(typeof(SpeakerShareConverter))]
public readonly record struct SpeakerShare(int? Speaker, double Share);

/// <summary>A picture of a video. File is relative to the folder of the recording, Cover marks the one for the list.</summary>
public sealed record RecordingFrame(string File, double AtS, bool Cover);

public sealed class SpeakerShareConverter : JsonConverter<SpeakerShare>
{
    public override SpeakerShare Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("A share is [speaker, share].");
        reader.Read();
        int? speaker = reader.TokenType == JsonTokenType.Null ? null : reader.GetInt32();
        reader.Read();
        var share = reader.GetDouble();
        if (!reader.Read() || reader.TokenType != JsonTokenType.EndArray) throw new JsonException("A share has two values.");
        return new(speaker, share);
    }

    public override void Write(Utf8JsonWriter writer, SpeakerShare value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        if (value.Speaker is { } speaker) writer.WriteNumberValue(speaker);
        else writer.WriteNullValue();
        writer.WriteNumberValue(value.Share);
        writer.WriteEndArray();
    }
}

/// <summary>A recording or a project that has stayed as it was, and why.</summary>
public sealed record ItemError(string Id, string Code, string Message);

/// <summary>The answer of delete_items. Undo: the mark for restore_items, null when nothing can come back.</summary>
public sealed record DeletedItems(IReadOnlyList<string> Deleted, IReadOnlyList<string> Projects, IReadOnlyList<ItemError> Skipped, string? Undo = null);

/// <summary>The answer of restore_items.</summary>
public sealed record RestoredItems(IReadOnlyList<string> Restored, IReadOnlyList<string> Projects, IReadOnlyList<ItemError> Failed);

/// <summary>One file of import_files. Call: a new recording; Same: the one made from this file before; Error: why not.</summary>
public sealed record ImportedFile(string Path, bool Changed, string? Call = null, string? Same = null, FileError? Error = null);

/// <summary>A recording made from a file on the disk. State: waiting, running, paused, failed, done. Stage: loading, speech, speakers, done.</summary>
/// <param name="Call">Comes with the progress only, which in turn has no source.</param>
/// <param name="Progress">Percent from 0 to 100 of the current pass, speech or speakers, when it is known, otherwise null.</param>
/// <param name="Stages">Models loading for this file, as in the call start; only at the stage loading, otherwise null.</param>
public sealed record FileWork(
    string State, string Stage, double ProcessedS, double? DurationS, FileError? Error, FileSource? Source = null, string? Call = null,
    string? Name = null, double? Progress = null, IReadOnlyList<Stage>? Stages = null)
{
    /// <summary>It is being transcribed or will be as soon as the call ends.</summary>
    public bool Active => State is "waiting" or "running";
}

/// <summary>Path is null when the file has gone, has changed or is only in the cloud: then there is an error.</summary>
public sealed record FileSource(string Name, string? Path, FileError? Error, long? Size = null, long? MtimeNs = null);
public sealed record FileError(string Code, string Message);

public sealed record Utterance(int Id, string Track, Part[] Parts);

/// <summary>A place in the text of a part that the second model heard differently. Word is counted inside the utterance.</summary>
public sealed record Doubt(int At, int Length, string Text, int Word, double? Start = null);

/// <param name="Heard">What the model wrote here, when a person has corrected the text. Otherwise null.</param>
/// <param name="Checking">The second model has not heard this phrase yet.</param>
/// <param name="Unchecked">And it never will: it was late or has stopped (#15).</param>
public sealed record Part(
    int Offset, double Start, double? End, string Text, int? Speaker, string Label, string? Certainty,
    string? Reason, bool Overlap, bool Manual, bool Pending, bool Incomplete, string? Heard = null,
    IReadOnlyList<Doubt>? Doubts = null, bool Checking = false, bool Unchecked = false)
{
    public string Label { get => NameOnWire.Shown(field)!; init; } = Label;
}

/// <summary>One bubble of the conversation: a phrase, or a piece of it said by one person.</summary>
public sealed record FeedRow(int Utterance, string Track, double Order, Part Part, string? Call = null, double StartS = 0, string? Heading = null)
{
    public bool Mine => Track == Tracks.Mic;
    public double Start => StartS + Part.Start;
    public double? End => Part.End is { } end ? StartS + end : null;

    /// <summary>A long place without any text, not one missed phrase (#300). The same as `is_unheard` in the core.</summary>
    public bool Unheard => Part.Text == "" && Part.End - Part.Start >= 15;

    /// <summary>The same row to look at. A list inside a record is compared by its place in memory, so it goes apart.</summary>
    public bool Shows(FeedRow other) => this with { Part = Part with { Doubts = null } } == other with { Part = other.Part with { Doubts = null } }
        && (Part.Doubts ?? []).SequenceEqual(other.Part.Doubts ?? []);
}

public static class Tracks
{
    public const string Mic = "mic";
    public const string System = "system";
}

public enum Phase { Idle, Loading, Live, Saving, SaveFailed, Done }

public sealed class CoreException(string message) : Exception(message);
