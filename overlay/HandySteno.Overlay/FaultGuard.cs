using System.Reflection;
using System.Runtime.InteropServices;

namespace HandySteno.Overlay;

internal enum FaultNews { Nothing, Note, Serious }

/// <summary>
/// Decides what to do with an error that nobody caught in the window. The window goes on, because the recording
/// stops together with it. The same error again and again is told once as an ordinary one and once as a serious one.
/// </summary>
internal sealed class FaultGuard
{
    internal const int Often = 10, KindsKept = 20;
    internal static readonly TimeSpan Window = TimeSpan.FromSeconds(30);
    private readonly HashSet<string> kinds = [];
    private readonly Queue<DateTime> recent = [];
    private DateTime? noted;
    private bool serious;

    /// <summary>The state of the process itself is in doubt: going on could spoil the recording.</summary>
    public static bool Fatal(Exception error) => error switch
    {
        InsufficientMemoryException => false, // Asked in advance, nothing has been broken.
        OutOfMemoryException or StackOverflowException or AccessViolationException or InvalidProgramException
            or BadImageFormatException or TypeLoadException or SEHException => true,
        TargetInvocationException or TypeInitializationException => error.InnerException is { } inner && Fatal(inner),
        AggregateException many => many.InnerExceptions.Any(Fatal),
        _ => false,
    };

    /// <summary>New: this kind is not in the journal yet.</summary>
    public (bool New, FaultNews News) Add(Exception error, DateTime now)
    {
        var first = kinds.Count < KindsKept && kinds.Add(Kind(error));
        recent.Enqueue(now);
        while (recent.Count > Often || now - recent.Peek() > Window) recent.Dequeue();
        if (serious) return (first, FaultNews.Nothing);
        if (recent.Count == Often)
        {
            serious = true;
            return (first, FaultNews.Serious);
        }
        if (!first || now - noted < Window) return (first, FaultNews.Nothing);
        noted = now;
        return (first, FaultNews.Note);
    }

    private static string Kind(Exception error)
    {
        var trace = error.StackTrace ?? "";
        var end = trace.IndexOf('\n');
        return error.GetType().FullName + (end < 0 ? trace : trace[..end]);
    }
}
