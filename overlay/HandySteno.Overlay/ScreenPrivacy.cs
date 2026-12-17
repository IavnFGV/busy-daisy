using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace HandySteno.Overlay;

/// <summary>
/// Keeps the windows of the program out of screen sharing and screenshots. Menus, lists and hints have windows
/// of their own, so every window is hidden just before it appears. Windows refuses to do it at the creation itself.
/// </summary>
internal sealed class ScreenPrivacy : IDisposable
{
    private const uint Shown = 0x00, Excluded = 0x11; // Excluded needs Windows 10 2004.
    private const int CbtHook = 5, WindowCreated = 3, SentMessages = 4, ShowWindow = 0x18, PlaceChanging = 0x46, ShowFlag = 0x40;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly HookProc created, appearing; // Windows calls them, so they must not be collected.
    private IntPtr hook, messages;
    private bool on, checking;

    public ScreenPrivacy() => (created, appearing) = (Created, Appearing);

    /// <summary>Windows did not hide a window that is on the screen now.</summary>
    public bool Refused { get; private set; }

    public event Action? Changed;

    public void Set(bool value)
    {
        on = value;
        if (on && hook == IntPtr.Zero) hook = SetWindowsHookEx(CbtHook, created, IntPtr.Zero, GetCurrentThreadId());
        else if (!on) Unhook();
        Check();
    }

    public void Dispose() => Unhook();

    private void Unhook()
    {
        Unhook(ref hook);
        Unhook(ref messages);
    }

    private static void Unhook(ref IntPtr hook)
    {
        if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
        hook = IntPtr.Zero;
    }

    private IntPtr Created(int code, IntPtr window, IntPtr data)
    {
        if (code == WindowCreated)
        {
            // Every message goes through this hook, so it lives only until the new window has been checked.
            if (messages == IntPtr.Zero) messages = SetWindowsHookEx(SentMessages, appearing, IntPtr.Zero, GetCurrentThreadId());
            if (!checking)
            {
                checking = true;
                dispatcher.BeginInvoke(Check, DispatcherPriority.Loaded);
            }
        }
        return CallNextHookEx(hook, code, window, data);
    }

    private IntPtr Appearing(int code, IntPtr word, IntPtr data)
    {
        if (code >= 0)
        {
            var sent = Marshal.PtrToStructure<SentMessage>(data);
            if (sent.Message == ShowWindow && sent.Word != IntPtr.Zero ||
                sent.Message == PlaceChanging && (Marshal.PtrToStructure<WindowPlace>(sent.Data).Flags & ShowFlag) != 0)
                SetWindowDisplayAffinity(sent.Window, Excluded); // Refused for parts of a window, which need no hiding.
        }
        return CallNextHookEx(messages, code, word, data);
    }

    private void Check()
    {
        checking = false;
        Unhook(ref messages);
        var refused = on && hook == IntPtr.Zero;
        var wanted = on ? Excluded : Shown;
        EnumThreadWindows(GetCurrentThreadId(), (window, _) =>
        {
            if (GetWindowDisplayAffinity(window, out var now) && now == wanted) return true;
            if (!SetWindowDisplayAffinity(window, wanted) && on && IsWindowVisible(window)) refused = true;
            return true;
        }, IntPtr.Zero);
        if (Refused == refused) return;
        Refused = refused;
        Changed?.Invoke();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SentMessage
    {
        public IntPtr Data, Word;
        public int Message;
        public IntPtr Window;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlace
    {
        public IntPtr Window, After;
        public int X, Y, Width, Height, Flags;
    }

    private delegate IntPtr HookProc(int code, IntPtr window, IntPtr data);
    private delegate bool WindowProc(IntPtr window, IntPtr data);

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr window, out uint affinity);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, WindowProc each, IntPtr data);
    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW")] private static extern IntPtr SetWindowsHookEx(int kind, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr window, IntPtr data);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
