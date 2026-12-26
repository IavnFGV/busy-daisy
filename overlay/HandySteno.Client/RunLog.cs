using System.Diagnostics;
using System.Text.Json;
using BusyGarden.Support;

namespace HandySteno.Client;

/// <summary>
/// What the journal tells about one run of the program, so that a failure on another computer can be repeated: the start, the choices,
/// the place, the calls to others and the end. Only numbers, choices and words of the program, never what the user has typed or named.
/// </summary>
/// <param name="demo">The invented call: its lines are marked, for they lie among the real ones.</param>
public sealed class RunLog(Journal journal, bool demo = false)
{
    private const int MuchSlower = 3, Noticeable = 1000;
    private readonly string run = Guid.NewGuid().ToString("N")[..12];
    private readonly long began = Stopwatch.GetTimestamp();
    private readonly object gate = new();
    private readonly Dictionary<string, string> states = [];
    private readonly Dictionary<string, (string Outcome, long Ms)> told = [];
    private string? why;
    private bool ended;

    public Journal Journal { get; } = journal;

    public void Start(string mode, string by) => Add("start", null, ("mode", mode), ("by", by));

    /// <summary>The window or the icon near the clock is there.</summary>
    public void Ready() => Add("ready", null, ("ms", Since(began)));

    /// <summary>Why the program is about to end. The first reason is the true one, the others follow from it.</summary>
    public void Leaving(string reason)
    {
        lock (gate) why ??= reason;
    }

    /// <summary>A run without this line was stopped, hung or cut off.</summary>
    public void Exit()
    {
        lock (gate)
        {
            if (ended) return;
            ended = true;
        }
        Add("exit", null, ("why", why ?? "person"), ("ms", Since(began)));
    }

    /// <summary>What is chosen. The same choices are not written twice.</summary>
    public void State(string part, params (string Name, object? Value)[] choices)
    {
        var now = string.Join('|', choices);
        lock (gate)
        {
            if (states.GetValueOrDefault(part) == now) return;
            states[part] = now;
        }
        Add("state", null, [("part", part), .. choices]);
    }

    /// <summary>A call to another program or service. One that is made again and again is written when it ends in another way or takes much longer.</summary>
    /// <param name="who">Which of them, when the operation has several.</param>
    public void Work(string operation, string? who, string outcome, long ms, bool failed = false, params (string Name, object? Value)[] more)
    {
        var key = operation + "|" + who;
        lock (gate)
        {
            if (told.TryGetValue(key, out var last) && last.Outcome == outcome && (ms < Noticeable || ms < last.Ms * MuchSlower)) return;
            told[key] = (outcome, ms);
        }
        Add(operation, failed ? new EventError(outcome, null, null) : null, [("who", who), ("outcome", outcome), ("ms", ms), .. more]);
    }

    public void Add(string operation, EventError? error, params (string Name, object? Value)[] more) =>
        Write(error == null ? "succeeded" : "failed", operation, error,
            more.Where(one => one.Value != null).ToDictionary(one => one.Name, one => JsonSerializer.SerializeToElement(one.Value)));

    internal void Write(string status, string operation, EventError? error, Dictionary<string, JsonElement> fields)
    {
        fields["run"] = JsonSerializer.SerializeToElement(run);
        if (demo) fields["demo"] = JsonSerializer.SerializeToElement(true);
        Journal.Add(new JournalEvent(Guid.NewGuid().ToString(), status, operation, error, Attributes: fields));
    }

    internal static long Since(long moment) => (long)Stopwatch.GetElapsedTime(moment).TotalMilliseconds;
}
