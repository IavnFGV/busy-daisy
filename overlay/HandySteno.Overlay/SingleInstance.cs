namespace HandySteno.Overlay;

/// <summary>
/// One running copy per user. A second launch asks the first to show its window and leaves:
/// two copies would start two cores over the same files. The demo has a lock of its own.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly EventWaitHandle wake;
    private RegisteredWaitHandle? waiting;

    private SingleInstance(Mutex mutex, EventWaitHandle wake) => (this.mutex, this.wake) = (mutex, wake);

    /// <summary>Null when another copy runs; it has been asked to show itself.</summary>
    /// <param name="wait">After an update the new version starts while the old one is still closing.</param>
    public static SingleInstance? Take(string name, TimeSpan wait)
    {
        var mutex = new Mutex(false, name + "-one");
        bool owned;
        try { owned = mutex.WaitOne(wait); }
        catch (AbandonedMutexException) { owned = true; } // The copy before has crashed: the files are free.
        if (!owned)
        {
            try
            {
                using var other = EventWaitHandle.OpenExisting(name + "-show");
                other.Set();
            }
            catch (WaitHandleCannotBeOpenedException) { } // It is still starting or already leaving.
            mutex.Dispose();
            return null;
        }
        return new SingleInstance(mutex, new EventWaitHandle(false, EventResetMode.AutoReset, name + "-show"));
    }

    /// <summary>Runs on a pool thread each time another copy was started.</summary>
    public void OnSecondCopy(Action show) =>
        waiting = ThreadPool.RegisterWaitForSingleObject(wake, (_, _) => show(), null, Timeout.Infinite, false);

    /// <summary>On the thread that took the lock.</summary>
    public void Dispose()
    {
        waiting?.Unregister(null);
        wake.Dispose();
        mutex.ReleaseMutex();
        mutex.Dispose();
    }
}
