using System.Windows;
using HandySteno.Client;

namespace HandySteno.Overlay;

internal sealed class RecordingWindows(MinutesWindow library, CallClient client, Listening mainSound, Func<bool> starting) : IDisposable
{
    private readonly Dictionary<string, (MinutesWindow Window, Listening Sound, CallClient Reader)> windows = [];
    private readonly HashSet<string> pending = [];
    private readonly HashSet<string> closeRequested = [];
    private bool disposed;

    internal bool Contains(string id) => windows.ContainsKey(id) || pending.Contains(id);

    internal bool Raise(string id)
    {
        if (!windows.TryGetValue(id, out var entry)) return false;
        if (!pending.Contains(id)) entry.Window.Restore();
        return true;
    }

    internal async Task Open(string id, FrameworkElement sign)
    {
        if (disposed || pending.Contains(id)) return;
        if (Raise(id)) return;
        pending.Add(id);
        library.CallsPage.RedrawSeparate();
        CallClient? reader = null;
        try
        {
            reader = await client.ReadCallAsync(id);
            if (disposed) { await client.CloseReadCallAsync(id); return; }
            var sound = new Listening(reader, () => starting() || client.Busy);
            sound.BeforePlay = () =>
            {
                mainSound.Stop();
                foreach (var other in windows.Values.Where(other => other.Sound != sound)) other.Sound.Stop();
            };
            var window = new MinutesWindow(reader, sound, new FileDesk(reader, () => null), _ => { }, () => starting() || client.Busy)
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen, WindowState = WindowState.Normal,
                ShowActivated = false, Opacity = 0,
            };
            window.BackToLibrary = () => library.Open(calls: true);
            window.CloseDetached = () => CloseAsync(id);
            window.DeleteDetached = async () =>
            {
                await CloseAsync(id);
                if (!disposed && !windows.ContainsKey(id)) await library.DeleteRow(id);
            };
            var blocked = client.Busy || starting();
            var job = client.FileJobs.LastOrDefault(item => item.Call == id);
            var refreshing = false;
            System.ComponentModel.PropertyChangedEventHandler follow = async (_, _) =>
            {
                var now = client.Busy || starting();
                if (now != blocked) { blocked = now; window.RefreshDetachedPlayback(); }
                var next = client.FileJobs.LastOrDefault(item => item.Call == id);
                if (next == job || refreshing || !windows.ContainsKey(id)) return;
                refreshing = true;
                try
                {
                    while (next != job && windows.ContainsKey(id))
                    {
                        job = next;
                        await reader.RefreshReadCallAsync();
                        next = client.FileJobs.LastOrDefault(item => item.Call == id);
                    }
                }
                catch (CoreException) { }
                finally { refreshing = false; }
            };
            mainSound.PlayingStarted += sound.Stop;
            client.PropertyChanged += follow;
            window.Closed += (_, _) => { client.PropertyChanged -= follow; mainSound.PlayingStarted -= sound.Stop; sound.Release(); };

            windows[id] = (window, sound, reader);
            // Laid out and captured unseen: a plain window ignores Opacity and would flash in place.
            var cloaked = Native.Cloak(window, true);
            window.PrepareDetached();
            var bounds = DesktopFlight.ScreenBounds(window);
            var target = window.DetachedLanding();
            // The picture is taken without the track, as the unroll will start: the last flight frame matches the window.
            window.HideTrackForUnroll();
            var preview = DesktopFlight.Capture(window, window.DetachedSign);
            window.Opacity = 1;
            window.ShowActivated = true;
            // Cloaked, the window stays shown and drawn during the flight and appears with its last frame:
            // shown only after the flight, its first frame would be empty.
            if (!cloaked) window.Hide();
            var revealed = false;
            Task unroll = Task.CompletedTask;
            void Reveal()
            {
                if (revealed) return;
                revealed = true;
                if (!windows.ContainsKey(id)) return;
                window.Restore();
                // The unroll hides the finished track in its first frame: start it before the window is seen.
                unroll = window.DetachedUnroll(reverse: false);
                if (cloaked) Native.Cloak(window, false);
            }
            try { await DesktopFlight.Play(DesktopFlight.ScreenBounds(sign), bounds, target, preview, state: window.DetachedSign.State, reveal: Reveal); }
            finally { Reveal(); }
            await unroll;
        }
        catch
        {
            if (windows.Remove(id, out var failed)) failed.Window.CloseForGood();
            if (reader != null)
                try { await reader.CloseReaderAsync(); }
                catch (CoreException) { }
            throw;
        }
        finally
        {
            pending.Remove(id);
            if (!disposed)
            {
                library.CallsPage.RedrawSeparate();
                if (closeRequested.Remove(id)) await CloseAsync(id);
            }
        }
    }

    internal void Close(string id) => _ = CloseAsync(id);

    private async Task CloseAsync(string id)
    {
        if (disposed) return;
        if (pending.Contains(id)) { closeRequested.Add(id); return; }
        if (!windows.TryGetValue(id, out var entry)) return;
        pending.Add(id);
        try
        {
            entry.Window.CloseProtocolWindow();
            entry.Sound.Stop();
            await entry.Window.DetachedUnroll(reverse: true);
            if (disposed) return;
            var from = entry.Window.WindowState == WindowState.Minimized ? null : DesktopFlight.ScreenBounds(entry.Window);
            var target = from == null ? null : entry.Window.DetachedLanding();
            var preview = from == null ? null : DesktopFlight.Capture(entry.Window, entry.Window.DetachedSign);
            // The list comes forward now; the closing window stays above it until the flight covers it.
            entry.Window.Topmost = true;
            library.Open(calls: true);
            var row = library.CallsPage.ReturnSign(id);
            // The window goes once the flight covers it, or the list would show through for a few frames.
            await DesktopFlight.Play(row == null ? null : DesktopFlight.ScreenBounds(row), from, target, preview, reverse: true,
                state: entry.Window.DetachedSign.State, shown: entry.Window.Hide);
            entry.Window.Hide();
        }
        finally
        {
            if (windows.Remove(id))
            {
                entry.Window.CloseForGood();
                try { await entry.Reader.CloseReaderAsync(); }
                catch (CoreException) { }
            }
            pending.Remove(id);
            closeRequested.Remove(id);
            if (!disposed) { library.CallsPage.RedrawSeparate(); library.CallsPage.FocusRow(id); }
        }
    }

    internal void StopSound()
    {
        foreach (var entry in windows.Values) entry.Window.RefreshDetachedPlayback();
    }

    internal void CloseProtocols()
    {
        foreach (var entry in windows.Values) entry.Window.CloseProtocolWindow();
    }

    public void Dispose()
    {
        disposed = true;
        foreach (var entry in windows.Values) entry.Window.CloseForGood();
        windows.Clear();
    }
}
