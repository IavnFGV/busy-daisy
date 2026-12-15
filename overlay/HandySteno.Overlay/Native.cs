using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace HandySteno.Overlay;

/// <summary>Windows functions that WPF does not offer.</summary>
internal static class Native
{
    private const int HotkeyMessage = 0x0312, ShowWithoutFocus = 4, NoRepeat = 0x4000, Id = 1;

    /// <summary>Runs an action on a system-wide shortcut. False when the text is wrong or the shortcut is taken.</summary>
    public static bool OnHotkey(Window window, string shortcut, Action action)
    {
        KeyGesture gesture;
        try { gesture = (KeyGesture)new KeyGestureConverter().ConvertFromInvariantString(shortcut)!; }
        catch (Exception error) when (error is NotSupportedException or ArgumentException) { return false; }
        var source = (HwndSource)PresentationSource.FromVisual(window);
        // ModifierKeys has the same values as the MOD_ flags of Windows.
        if (!RegisterHotKey(source.Handle, Id, (uint)gesture.Modifiers | NoRepeat, (uint)KeyInterop.VirtualKeyFromKey(gesture.Key)))
            return false;
        source.AddHook((IntPtr _, int message, IntPtr id, IntPtr _, ref bool handled) =>
        {
            if (message != HotkeyMessage || id != Id) return IntPtr.Zero;
            handled = true;
            action();
            return IntPtr.Zero;
        });
        return true;
    }

    /// <summary>Brings a minimized window back and leaves the keyboard with the program in use.</summary>
    public static void ShowQuietly(Window window) => ShowWindow(new WindowInteropHelper(window).Handle, ShowWithoutFocus);

    /// <summary>False when the point is on a monitor that is no longer connected.</summary>
    public static bool OnScreen(Point pixel) => MonitorFromPoint(new NativePoint((int)pixel.X, (int)pixel.Y), 0) != IntPtr.Zero;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativePoint(int X, int Y);

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
}
