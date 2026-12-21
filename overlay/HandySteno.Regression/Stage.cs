using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;

namespace HandySteno.Regression;

internal sealed record Check(string Section, string Name, bool Passed, string? Note, string? Picture);

/// <summary>What the run was asked for. Python: the interpreter for the invented call of the core.</summary>
internal sealed record Setup(string App, string Out, string Theme, int Width, int Height);

/// <summary>One copy of the program with invented data, its windows and buttons found by the names a screen reader says.</summary>
internal sealed class Stage : IDisposable
{
    public readonly Setup Setup;
    public readonly List<Check> Checks = [];
    private readonly Process process;
    private readonly string home;
    private string section = "";

    public Stage(Setup setup, string arguments, object preferences)
    {
        Setup = setup;
        Directory.CreateDirectory(setup.Out);
        home = Path.Combine(setup.Out, "home");
        Directory.CreateDirectory(Path.Combine(home, "HandySteno"));
        Directory.CreateDirectory(Path.Combine(home, "temp"));
        File.WriteAllText(Path.Combine(home, "HandySteno", "overlay.json"), JsonSerializer.Serialize(preferences));
        var start = new ProcessStartInfo(setup.App, arguments) { UseShellExecute = false };
        // Nothing of the person at the computer: other settings, other temporary files.
        start.Environment["LOCALAPPDATA"] = home;
        start.Environment["TEMP"] = start.Environment["TMP"] = Path.Combine(home, "temp");
        start.Environment["HANDY_STENO_THEME"] = setup.Theme;
        start.Environment["HANDY_STENO_RENDER"] = "software";
        process = Process.Start(start)!;
    }

    public bool Dark => Setup.Theme == "dark";
    public int? ExitCode => process.HasExited ? process.ExitCode : null;
    public bool WaitForExit(int seconds) => process.WaitForExit(seconds * 1000);

    /// <summary>The section of docs/regression.md that the next checks belong to.</summary>
    public void Section(string name) => section = name;

    public bool Check(bool passed, string name, string? note = null, nint window = 0)
    {
        string? picture = null;
        if (window != 0)
        {
            picture = $"{Checks.Count + 1:00}.png";
            Shot.Take(window)?.Save(Path.Combine(Setup.Out, picture));
        }
        Checks.Add(new(section, name, passed, note, picture));
        Console.WriteLine($"{(passed ? "да " : "НЕТ")} {name}{(note == null ? "" : ": " + note)}");
        return passed;
    }

    public static bool Until(Func<bool> done, int milliseconds = 8000)
    {
        for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < milliseconds; Thread.Sleep(40))
            try { if (done()) return true; }
            catch (ElementNotAvailableException) { } // Redrawn between two questions.
        return false;
    }

    public List<(nint Handle, string Title, int Width, int Height)> Windows()
    {
        var found = new List<(nint, string, int, int)>();
        EnumDesktopWindows(0, (window, _) =>
        {
            GetWindowThreadProcessId(window, out var owner);
            if (owner != process.Id || !IsWindowVisible(window)) return true;
            var title = new StringBuilder(200);
            GetWindowTextW(window, title, 200);
            GetWindowRect(window, out var rect);
            found.Add((window, title.ToString(), rect.Right - rect.Left, rect.Bottom - rect.Top));
            return true;
        }, 0);
        return found;
    }

    public nint Window(Func<string, bool> title)
    {
        nint found = 0;
        if (!Until(() => (found = Windows().FirstOrDefault(window => title(window.Title)).Handle) != 0, 20000))
            throw new InvalidOperationException("Окно не открылось. Есть: " + string.Join(" | ", Windows().Select(window => window.Title)));
        return found;
    }

    public void Resize(nint window, int width, int height) => SetWindowPos(window, 0, 40, 40, width, height, 0x14);

    public static AutomationElement Tree(nint window) => AutomationElement.FromHandle(window);

    public static IEnumerable<AutomationElement> All(nint window, ControlType type) => Tree(window)
        .FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, type)).Cast<AutomationElement>();

    public static List<string> Names(nint window, ControlType type) => All(window, type).Where(item => !item.Current.IsOffscreen)
        .Select(item => item.Current.Name).ToList();

    public static bool Says(nint window, string words) => Names(window, ControlType.Text).Any(text => text.Contains(words));

    public static AutomationElement? Find(nint window, ControlType type, Func<string, bool> name)
    {
        try { return All(window, type).FirstOrDefault(item => !item.Current.IsOffscreen && name(item.Current.Name)); }
        catch (ElementNotAvailableException) { return null; }
    }

    public static AutomationElement Button(nint window, Func<string, bool> name, string what)
    {
        AutomationElement? found = null;
        return Until(() => (found = Find(window, ControlType.Button, name)) != null) ? found!
            : throw new InvalidOperationException($"Нет кнопки «{what}». Есть: {string.Join(" | ", Names(window, ControlType.Button))}");
    }

    public static void Press(nint window, string name) => Press(Button(window, text => text == name, name));

    public static void Press(AutomationElement button) => ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();

    /// <summary>The menu that is open now, as a window of its own.</summary>
    public nint Menu(nint owner)
    {
        nint found = 0;
        Until(() => (found = Windows().Where(window => window.Handle != owner && window.Title == "")
            .FirstOrDefault(window => Find(window.Handle, ControlType.MenuItem, _ => true) != null).Handle) != 0, 3000);
        return found;
    }

    public static List<(string Name, string Keys, bool Enabled)> Items(nint menu) => menu == 0 ? [] : All(menu, ControlType.MenuItem)
        .Select(item => (item.Current.Name, item.Current.AcceleratorKey, item.Current.IsEnabled)).ToList();

    /// <summary>A key as if pressed in the window. Shift, Ctrl and Alt do not work this way: Windows keeps them apart.</summary>
    public static void Key(nint window, int key)
    {
        PostMessageW(window, 0x100, key, 1 | MapVirtualKeyW((uint)key, 0) << 16);
        PostMessageW(window, 0x101, key, unchecked((nint)0xC0000001) | MapVirtualKeyW((uint)key, 0) << 16);
    }

    public const int Escape = 0x1B, Apps = 0x5D, F2 = 0x71, Delete = 0x2E, Enter = 0x0D;

    /// <summary>Films the window while something happens. The folder goes to the check of frames.</summary>
    public void Film(string name, nint window, Action<Camera> play)
    {
        using var camera = new Camera(window, Path.Combine(Setup.Out, "clips", name));
        Thread.Sleep(150);
        play(camera);
    }

    public void Dispose()
    {
        if (!process.HasExited) process.Kill(entireProcessTree: true);
        process.WaitForExit(5000);
        File.WriteAllText(Path.Combine(Setup.Out, "checks.json"), JsonSerializer.Serialize(Checks, new JsonSerializerOptions { WriteIndented = true }));
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    private delegate bool Seen(nint window, nint data);
    [DllImport("user32")] private static extern bool EnumDesktopWindows(nint desktop, Seen seen, nint data);
    [DllImport("user32")] private static extern int GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint window, StringBuilder text, int length);
    [DllImport("user32")] private static extern bool PostMessageW(nint window, int message, nint key, nint data);
    [DllImport("user32")] private static extern nint MapVirtualKeyW(uint key, uint kind);
}
