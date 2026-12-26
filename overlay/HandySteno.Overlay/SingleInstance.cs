namespace HandySteno.Overlay;

/// <summary>
/// One running copy per user. A second launch asks the first to show its window and leaves:
/// two copies would start two cores over the same files. The demo has a lock of its own.
/// </summary>
/// <remarks>Exit is set by the installer (installer/processes.ps1): closing a window only hides it.</remarks>
internal enum LaunchAction { Show, Prepare, Records, Recent, Exit }

internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly Dictionary<LaunchAction, EventWaitHandle> wakes;
    private readonly List<RegisteredWaitHandle> waiting = [];
    private readonly EventWaitHandle shown;

    private SingleInstance(Mutex mutex, string name)
    {
        this.mutex = mutex;
        wakes = Enum.GetValues<LaunchAction>().ToDictionary(action => action,
            action => new EventWaitHandle(false, EventResetMode.AutoReset, EventName(name, action)));
        // Manual: two copies may be asking at once, and each has to hear the answer.
        shown = new EventWaitHandle(false, EventResetMode.ManualReset, name + Shown);
    }

    private const string Shown = "-shown";

    private static string EventName(string name, LaunchAction action) => name + "-" + action.ToString().ToLowerInvariant();

    /// <summary>Null when another copy runs; it has been asked to show itself.</summary>
    /// <param name="wait">After an update the new version starts while the old one is still closing.</param>
    public static SingleInstance? Take(string name, TimeSpan wait, LaunchAction action = LaunchAction.Show) =>
        Take(name, wait, action, TimeSpan.Zero, out _);

    /// <param name="patience">How long the other copy may take to answer. It leaves meanwhile: this copy takes its place.</param>
    /// <param name="hung">The other copy has not answered. An older version cannot answer, so it is not blamed.</param>
    public static SingleInstance? Take(string name, TimeSpan wait, LaunchAction action, TimeSpan patience, out bool hung)
    {
        hung = false;
        var mutex = new Mutex(false, name + "-one");
        bool owned;
        try { owned = mutex.WaitOne(wait); }
        catch (AbandonedMutexException) { owned = true; } // The copy before has crashed: the files are free.
        if (!owned)
        {
            try
            {
                using var other = EventWaitHandle.OpenExisting(EventName(name, action));
                using var answer = EventWaitHandle.TryOpenExisting(name + Shown, out var found) ? found : null;
                answer?.Reset();
                other.Set();
                if (answer != null && patience > TimeSpan.Zero)
                {
                    int heard;
                    try { heard = WaitHandle.WaitAny([answer, mutex], patience); }
                    catch (AbandonedMutexException) { heard = 1; }
                    if (heard == 1)
                    {
                        other.Reset(); // Nobody has heard it, and it would come to this copy.
                        return new SingleInstance(mutex, name);
                    }
                    hung = heard == WaitHandle.WaitTimeout;
                }
            }
            catch (WaitHandleCannotBeOpenedException) { } // It is still starting or already leaving.
            mutex.Dispose();
            return null;
        }
        return new SingleInstance(mutex, name);
    }

    /// <summary>Runs on a pool thread each time another copy was started.</summary>
    public void OnSecondCopy(Action<LaunchAction> show)
    {
        foreach (var (action, wake) in wakes)
            waiting.Add(ThreadPool.RegisterWaitForSingleObject(wake, (_, _) => show(action), null, Timeout.Infinite, false));
    }

    /// <summary>To the copy that has asked. Only from the thread of the windows: a hung one must stay silent.</summary>
    public void Answer() => shown.Set();

    /// <summary>On the thread that took the lock.</summary>
    public void Dispose()
    {
        foreach (var wait in waiting) wait.Unregister(null);
        foreach (var wake in wakes.Values) wake.Dispose();
        shown.Dispose();
        mutex.ReleaseMutex();
        mutex.Dispose();
    }
}
