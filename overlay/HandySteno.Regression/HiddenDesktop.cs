using System.ComponentModel;
using System.Runtime.InteropServices;

namespace HandySteno.Regression;

/// <summary>
/// A desktop of Windows that nobody sees: the program opens its windows there, so the check takes neither the screen,
/// nor the mouse, nor the focus from the person at the computer. Programs started from there stay there.
/// </summary>
internal static partial class HiddenDesktop
{
    /// <summary>Runs this very program again on a hidden desktop and waits for it.</summary>
    public static int RunSelf(string[] args, TimeSpan limit)
    {
        var name = "steno-check-" + Environment.ProcessId;
        var desktop = CreateDesktopW(name, 0, 0, 0, 0x10000000, 0); // GENERIC_ALL
        if (desktop == 0) throw new Win32Exception();
        try
        {
            var start = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = Marshal.StringToHGlobalUni(name), Flags = 0x100,
                Input = GetStdHandle(-10), Output = GetStdHandle(-11), Error = GetStdHandle(-12) };
            var line = string.Join(' ', args.Prepend(Environment.ProcessPath!).Select(arg => $"\"{arg}\"")) + " --here\0";
            if (!CreateProcessW(null, line.ToCharArray(), 0, 0, true, 0, 0, null, ref start, out var made)) throw new Win32Exception();
            var ended = WaitForSingleObject(made.Process, (uint)limit.TotalMilliseconds) == 0;
            if (!ended) TerminateProcess(made.Process, 3);
            GetExitCodeProcess(made.Process, out var code);
            CloseHandle(made.Process);
            CloseHandle(made.Thread);
            return ended ? code : 3;
        }
        finally { CloseDesktop(desktop); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, Reserved2;
        public nint Reserved3, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { public nint Process, Thread; public int ProcessId, ThreadId; }

    [LibraryImport("user32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint security);
    [LibraryImport("user32")] private static partial int CloseDesktop(nint desktop);
    [LibraryImport("kernel32")] private static partial nint GetStdHandle(int which);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string? program, char[] line, nint process, nint thread, bool inherit, uint flags,
        nint environment, string? folder, ref StartupInfo start, out ProcessInfo made);
    [LibraryImport("kernel32")] private static partial uint WaitForSingleObject(nint handle, uint milliseconds);
    [LibraryImport("kernel32")] private static partial int TerminateProcess(nint process, uint code);
    [LibraryImport("kernel32")] private static partial int GetExitCodeProcess(nint process, out int code);
    [LibraryImport("kernel32")] private static partial int CloseHandle(nint handle);
}
