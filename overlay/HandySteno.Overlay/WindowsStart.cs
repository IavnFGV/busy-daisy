using System.IO;
using Microsoft.Win32;

namespace HandySteno.Overlay;

/// <summary>Start together with Windows: a line in HKCU\...\Run, there is no copy of it in our settings. The installer removes it.</summary>
internal static class WindowsStart
{
    /// <summary>Started by Windows: the program goes to the clock and opens no window.</summary>
    internal const string Quiet = "--quiet";
    private const string Name = "HandySteno";

    /// <summary>For tests; the demo must not touch the real one.</summary>
    internal static string RunKey { get; set; } = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private static string Command => $"\"{Environment.ProcessPath}\" {Quiet}";

    internal static bool On
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return string.Equals(key?.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception error) when (Refused(error)) { return false; }
        }
    }

    /// <summary>False when Windows did not let the line be changed.</summary>
    internal static bool Set(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (on) key.SetValue(Name, Command);
            else if (On) key.DeleteValue(Name, throwOnMissingValue: false); // The line of another copy stays.
            return On == on;
        }
        catch (Exception error) when (Refused(error)) { return false; }
    }

    private static bool Refused(Exception error) => error is IOException or UnauthorizedAccessException or System.Security.SecurityException;
}
