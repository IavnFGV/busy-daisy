using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace HandySteno.Overlay;

/// <summary>
/// While the menu near the clock is open without the keyboard: a click outside it, another window coming forward
/// or a key ends this state. The menu does not take the keyboard at once, because Windows closes the flyout
/// of hidden icons when another window does (docs/decisions.md).
/// </summary>
internal sealed class TrayMenuWatch : IDisposable
{
    private const int MouseLowLevel = 14, KeyboardLowLevel = 13;
    private readonly IntPtr menu, foreground, mouseHook, keyHook, foregroundHook;
    private readonly Action away;
    private readonly Func<int, bool> key;
    private readonly HookProc mouseProc, keyProc; // Kept alive while the hooks exist.
    private readonly WinEventProc foregroundProc;

    /// <param name="key">Gets the virtual key of each key press; true swallows it.</param>
    public TrayMenuWatch(Window window, Action away, Func<int, bool> key)
    {
        menu = new WindowInteropHelper(window).Handle;
        (this.away, this.key) = (away, key);
        foreground = GetForegroundWindow();
        var module = GetModuleHandle(null);
        mouseHook = SetWindowsHookEx(MouseLowLevel, mouseProc = Mouse, module, 0);
        keyHook = SetWindowsHookEx(KeyboardLowLevel, keyProc = Key, module, 0);
        foregroundHook = SetWinEventHook(3, 3, IntPtr.Zero, foregroundProc = Foreground, 0, 0, 0); // EVENT_SYSTEM_FOREGROUND
    }

    private IntPtr Mouse(int code, IntPtr message, IntPtr data)
    {
        // Button down: left, right, middle, side.
        if (code >= 0 && (int)message is 0x201 or 0x204 or 0x207 or 0x20B)
        {
            var point = Marshal.PtrToStructure<Point>(data);
            if (!GetWindowRect(menu, out var box) || point.X < box.Left || point.X >= box.Right || point.Y < box.Top || point.Y >= box.Bottom)
                away();
        }
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private IntPtr Key(int code, IntPtr message, IntPtr data) =>
        code >= 0 && (int)message is 0x100 or 0x104 && key(Marshal.ReadInt32(data)) ? 1 : CallNextHookEx(IntPtr.Zero, code, message, data);

    private void Foreground(IntPtr hook, uint kind, IntPtr window, int item, int child, uint thread, uint time)
    {
        if (window == foreground || window == IntPtr.Zero) return;
        GetWindowThreadProcessId(window, out var process);
        if (process != Environment.ProcessId) away();
    }

    public void Dispose()
    {
        UnhookWindowsHookEx(mouseHook);
        UnhookWindowsHookEx(keyHook);
        UnhookWinEvent(foregroundHook);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    private delegate void WinEventProc(IntPtr hook, uint kind, IntPtr window, int item, int child, uint thread, uint time);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int kind, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
