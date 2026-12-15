using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppSupport;

public sealed record EventError(string? Type, string? Message, string? Traceback);

/// <summary>Outcome of one operation, a line of report-hub/events.jsonl. Never put the user's content here.</summary>
public sealed record JournalEvent(string Id, string Status, string Operation, EventError? Error = null,
    string? UserMessage = null, Dictionary<string, JsonElement>? Attributes = null)
{
    public DateTimeOffset TimeUtc { get; init; } = DateTimeOffset.UtcNow;
    public int? Build { get; init; }
}

/// <summary>Remembers the last outcomes so that a report can tell what happened. Stays on this computer until then.</summary>
public sealed class Journal(AppInfo app)
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    private const int Keep = 500;
    private readonly object gate = new();
    private readonly string path = Path.Combine(app.DataFolder, "events.jsonl");

    public void Add(JournalEvent item)
    {
        item = item with
        {
            Build = app.Version.Released ? app.Version.Build : null,
            UserMessage = Cut(item.UserMessage, 5000),
            Error = item.Error is { } failed
                ? new EventError(Cut(failed.Type, 200), Cut(failed.Message, 10_000), Cut(failed.Traceback, 60_000)) : null,
        };
        lock (gate)
            try
            {
                using var turn = new Turn(path); // Two windows may share the folder.
                Directory.CreateDirectory(app.DataFolder);
                var lines = File.Exists(path) ? File.ReadAllLines(path).TakeLast(Keep - 1).ToList() : [];
                lines.Add(JsonSerializer.Serialize(item, Json));
                File.WriteAllLines(path + ".new", lines);
                File.Move(path + ".new", path, overwrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // A report will just know less.
    }

    public string Read()
    {
        lock (gate)
            try { return File.Exists(path) ? string.Concat(File.ReadAllLines(path).Where(Whole).Select(line => line + "\n")) : ""; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return ""; }
    }

    private static bool Whole(string line)
    {
        try { return JsonDocument.Parse(line).RootElement.ValueKind == JsonValueKind.Object; }
        catch (JsonException) { return false; }
    }

    private sealed class Turn : IDisposable
    {
        private readonly Mutex mutex;
        private readonly bool taken;

        public Turn(string path)
        {
            var name = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
            mutex = new Mutex(false, $"app-support-{name}");
            try { taken = mutex.WaitOne(TimeSpan.FromSeconds(2)); }
            catch (AbandonedMutexException) { taken = true; }
        }

        public void Dispose()
        {
            if (taken) mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }

    // The end of a long text is kept: that is where the error itself is.
    private static string? Cut(string? text, int length) => text?.Length > length ? text[^length..] : text;
}
