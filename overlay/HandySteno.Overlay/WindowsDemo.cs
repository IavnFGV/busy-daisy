using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using BusyGarden.Wpf;

namespace HandySteno.Overlay;

/// <summary>
/// --demo --windows-check --shots folder: goes through every window with real keys only, then films how the windows open.
/// It takes the keyboard and the screen, so it is done on GitHub and never on the computer of a person.
/// </summary>
public partial class OverlayWindow
{
    private readonly StringBuilder walked = new();
    private readonly List<string> troubles = [];

    internal async void WindowsCheck(string folder)
    {
        Directory.CreateDirectory(folder);
        try
        {
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") throw new InvalidOperationException("Windows and the keyboard are checked on GitHub only.");
            for (var i = 0; i < 100 && !client.Connected; i++) await Task.Delay(50);
            demoTrayPlace = new System.Drawing.Rectangle(980, 700, 24, 24);
            RayMotion.Current.User = false;
            await WalkAll();
            Minutes().Hide();
            settings.Hide();
            Hide();
            await FilmAll(folder);
        }
        catch (Exception error) { troubles.Add(error.ToString()); }
        File.WriteAllText(Path.Combine(folder, "windows.txt"), walked + string.Join("\n", troubles.Select(one => "FAILED " + one)));
        if (troubles.Count > 0) Environment.ExitCode = 1;
        ExitProgram();
    }

    private async Task WalkAll()
    {
        var library = Minutes();
        (library.Left, library.Top, library.Width, library.Height) = (0, 0, 1000, 700);
        library.Open(calls: true);
        await Around(library, "the list of recordings", library.SettingsButton);

        // A recording made from a file has every button of the player.
        var file = client.Calls!.First(call => call.Id == RecordingsDemo.Unsplit);
        library.CallsPage.OpenRow(file.Id);
        await WaitFor(() => client.Id == file.Id && library.Player.IsVisible, "The recording has not opened.");
        await Settle(600);
        await Around(library, "a recording", library.Player.TextButton);
        await Card(library, library.Player.TextButton, () => library.Player.Words, "the window of the text");

        OpenSettings(library.SettingsButton, SettingsSection.Recording);
        await WaitFor(() => settings.IsVisible, "The settings have not opened.");
        await Active(settings);
        foreach (var section in Enum.GetValues<SettingsSection>())
        {
            settings.Navigation.SelectedIndex = (int)section;
            await Settle();
            await Around(settings, $"the settings, {section}", (UIElement)settings.Navigation.SelectedItem);
        }
        settings.Navigation.SelectedIndex = (int)SettingsSection.Appearance;
        await Settle();
        settings.ResetButton.Focus();
        await Key(System.Windows.Input.Key.Enter);
        if (Keyboard.FocusedElement != settings.ResetNo) troubles.Add("the question about the settings does not begin with Cancel");
        await Key(System.Windows.Input.Key.Enter);
        if (Keyboard.FocusedElement != settings.ResetButton) troubles.Add("Cancel does not return the focus");
        await Key(System.Windows.Input.Key.Escape);
        await Settle(400);
        if (settings.IsVisible) troubles.Add("Esc does not close the settings");
        library.Hide();

        Show();
        (Left, Top, Width, Height) = (0, 0, 452, 632);
        await Settle(400);
        await Around(this, "the call before it begins", StartButton);
        Hide();

        ShowTrayMenu();
        await WaitFor(() => trayMenu?.Ready == true, "The menu has not opened.");
        await Active(trayMenu!);
        await Around(trayMenu!, "the menu near the clock", Item(trayMenu!, 0));
        await Key(System.Windows.Input.Key.Escape);
        await Settle(400);
        if (trayMenu!.IsVisible) troubles.Add("Esc does not close the menu");
    }

    /// <summary>A small window opened by a button with Enter: Esc closes it and the button has the focus again.</summary>
    private async Task Card(Window owner, Button button, Func<Window?> card, string where)
    {
        await Active(owner);
        button.Focus();
        await Key(System.Windows.Input.Key.Enter);
        await WaitFor(() => card() is { IsVisible: true }, $"{where} has not opened.");
        await Settle(300);
        var window = card()!;
        await Around(window, where, null);
        await Key(System.Windows.Input.Key.Escape);
        await Settle(300);
        if (card() is { IsVisible: true }) troubles.Add($"{where}: Esc does not close it");
        else if (Keyboard.FocusedElement != button) troubles.Add($"{where}: the focus goes to {Tell(Keyboard.FocusedElement)} and not to its button");
    }

    /// <summary>Tab until it comes back to where it started.</summary>
    private async Task Around(Window window, string where, UIElement? from)
    {
        await Active(window);
        if (from != null) from.Focus();
        else window.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        await Key(System.Windows.Input.Key.Tab); // The frame comes only to what was reached with a key.
        List<FrameworkElement> seen = [];
        while (seen.Count < 90)
        {
            if (Keyboard.FocusedElement is not FrameworkElement now) { troubles.Add($"{where}: nothing has the focus after {(seen.Count > 0 ? Tell(seen[^1]) : "the start")}"); break; }
            if (seen.Contains(now))
            {
                if (seen[0] != now) troubles.Add($"{where}: Tab comes back to {Tell(now)} and not to the beginning");
                break;
            }
            seen.Add(now);
            if (now != window)
            {
                if (string.IsNullOrWhiteSpace(UIElementAutomationPeer.CreatePeerForElement(now)?.GetName())) troubles.Add($"{where}: no name, {Tell(now)}");
                if (!Framed(now)) troubles.Add($"{where}: no frame, {Tell(now)}");
            }
            await Key(System.Windows.Input.Key.Tab);
        }
        walked.AppendLine($"{where}: {seen.Count} stops");
        foreach (var button in Parts<ButtonBase>(window).Where(one => one is { IsVisible: true, IsEnabled: true } && one.TemplatedParent is null or Window && !seen.Contains(one)))
            troubles.Add($"{where}: Tab does not reach {Tell(button)}{(button.IsTabStop ? "" : ", no tab stop")}");
    }

    // The frame is an adorner; a field changes its own edge.
    private static bool Framed(FrameworkElement element) => element is TextBoxBase or PasswordBox
        ? Parts<Border>(element).Any(border => border.BorderBrush == element.FindResource("Accent"))
        : AdornerLayer.GetAdornerLayer(element)?.GetAdorners(element)?.Any(adorner => adorner.GetType().Name == "FocusVisualAdorner") == true;

    private static IEnumerable<T> Parts<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T part) yield return part;
            foreach (var inner in Parts<T>(child)) yield return inner;
        }
    }

    private static string Tell(object? element) => element is not FrameworkElement one ? "nothing"
        : string.Join(" ", new[] { one.GetType().Name, one.Name, UIElementAutomationPeer.CreatePeerForElement(one)?.GetName() }.Where(part => !string.IsNullOrEmpty(part)));

    private static async Task Settle(int ms = 60)
    {
        await Task.Delay(ms);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private static async Task Active(Window window)
    {
        window.Activate();
        SetForegroundWindow(new WindowInteropHelper(window).Handle);
        await Settle(200);
        if (!window.IsActive) throw new InvalidOperationException($"{window.Title} is not active.");
    }

    private static async Task Key(Key key)
    {
        if (GetWindowThreadProcessId(GetForegroundWindow(), out var owner) == 0 || owner != Environment.ProcessId)
            throw new InvalidOperationException($"Another program has the keyboard before {key}.");
        var code = (byte)KeyInterop.VirtualKeyFromKey(key);
        keybd_event(code, 0, 0, 0);
        keybd_event(code, 0, 2, 0);
        await Settle();
    }

    private const int FilmWide = 1000, FilmHigh = 700;

    /// <summary>Not one frame of an opening may be white in the dark theme or empty in any. An eye misses such a flash.</summary>
    private async Task FilmAll(string folder)
    {
        // Something calm behind, so that every bright point is ours.
        var back = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Background = Brushes.SteelBlue, Topmost = true, ShowActivated = false, ShowInTaskbar = false,
            Left = 0, Top = 0, Width = FilmWide, Height = FilmHigh,
        };
        back.Show();
        await Settle(600);
        if (White(Picture()) > .02) throw new InvalidOperationException("Something else is on the screen.");
        var library = Minutes();
        foreach (var one in new Window[] { library, settings, this }) one.Topmost = true;
        foreach (var moving in new[] { false, true })
            for (var time = 1; time <= 2; time++)
            {
                RayMotion.Current.User = moving;
                var name = $"{(moving ? "with" : "without")} animation, {time}";
                await Film($"the menu, {name}", ShowTrayMenu, () => trayMenu!.Dismiss());
                await Film($"the recordings, {name}", () => OpenMinutes(calls: true), library.Hide);
                await Film($"the call, {name}", () => library.PrepareCall!(), HideCall);
                await Film($"the settings, {name}", () => OpenSettingsFromTray(null, SettingsSection.Recording), settings.Close);
            }
        back.Close();

        async Task Film(string what, Action open, Action close)
        {
            using var stop = new CancellationTokenSource();
            var film = Task.Run(() =>
            {
                var frames = new List<(double White, double Back, double Plain)>();
                while (!stop.IsCancellationRequested)
                {
                    var points = Picture();
                    frames.Add((White(points), Share(points, 0x4682B4), Plain(points)));
                }
                return frames;
            });
            await Task.Delay(150);
            open();
            await Task.Delay(1600);
            stop.Cancel();
            var frames = await film;
            var last = frames[^1];
            var white = frames.Max(frame => frame.White);
            // The flight draws a plain card on purpose, so emptiness is looked for without it.
            var empty = RayMotion.Current.User ? 0 : frames.Count(frame => frame.Back < last.Back + .1 && frame.Plain > .97);
            walked.AppendLine($"{what}: {frames.Count} frames, white at most {white:P1}, at the end {last.White:P1}, empty {empty}, ours {1 - last.Back:P0}");
            if (frames.Count < 10) troubles.Add($"{what}: only {frames.Count} frames");
            if (last.Back > .98) troubles.Add($"{what}: the window has not come");
            if (app.Dark && white > last.White + .03) troubles.Add($"{what}: a white flash, {white:P1} of the screen");
            if (empty > 0) troubles.Add($"{what}: {empty} empty frames");
            close();
            await WaitFor(() => !DesktopFlight.Flying, "The flight has not ended.");
            await Settle(900);
        }
    }

    private static double White(uint[] points) => points.Count(point => (point & 0xFF) > 235 && (point >> 8 & 0xFF) > 235 && (point >> 16 & 0xFF) > 235) / (double)points.Length;
    private static double Share(uint[] points, uint color) => points.Count(point => (point & 0xFFFFFF) == color) / (double)points.Length;

    /// <summary>The largest share of one color among what is not the calm background.</summary>
    private static double Plain(uint[] points)
    {
        var ours = points.Where(point => (point & 0xFFFFFF) != 0x4682B4).ToArray();
        return ours.Length < points.Length / 50 ? 0 : ours.CountBy(point => point & 0xFFFFFF).Max(one => one.Value) / (double)ours.Length;
    }

    private static uint[] Picture()
    {
        var screen = GetDC(0);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, FilmWide, FilmHigh);
        var old = SelectObject(memory, bitmap);
        BitBlt(memory, 0, 0, FilmWide, FilmHigh, screen, 0, 0, 0x40CC0020); // SRCCOPY with the transparent windows.
        SelectObject(memory, old);
        var header = new BitmapHeader { Size = 40, Width = FilmWide, Height = -FilmHigh, Planes = 1, Bits = 32 };
        var points = new uint[FilmWide * FilmHigh];
        GetDIBits(memory, bitmap, 0, FilmHigh, points, ref header, 0);
        DeleteObject(bitmap);
        DeleteDC(memory);
        ReleaseDC(0, screen);
        return points;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader { public int Size, Width, Height; public short Planes, Bits; public int Compression, Image, X, Y, Used, Important; }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, nint extra);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint canvas);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint canvas);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint canvas, int width, int height);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint canvas, nint thing);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint to, int x, int y, int width, int height, nint from, int left, int top, uint how);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(nint canvas, nint bitmap, uint first, uint count, [Out] uint[] points, ref BitmapHeader header, uint usage);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint thing);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint canvas);
}
