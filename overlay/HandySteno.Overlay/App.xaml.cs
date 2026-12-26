using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using BusyGarden.Support;
using Microsoft.Win32;
using HandySteno.Client;
using Garden = BusyGarden.Wpf;

namespace HandySteno.Overlay;

public partial class App : Application
{
    private readonly FaultGuard faults = new();
    private readonly ScreenPrivacy privacy = new();
    private readonly DispatcherTimer settled = new() { Interval = TimeSpan.FromSeconds(0.6) };
    private Garden.Theme? theme;
    private ResourceDictionary? own;
    private SettingsLoss loss;
    private static readonly TimeSpan AnswerTime = TimeSpan.FromSeconds(15);
    private SingleInstance? instance;
    private RunLog? log;
    private CallSupport? support;
    private OverlayWindow? window;
    internal Preferences Options { get; private set; } = new();
    internal BusyGarden.Motion.Data.ColorPair Palette => Palettes.Find(Options.Palette);
    internal bool Dark => NamedTheme == "contrast" ? SystemColors.WindowColor.R < 128 : theme!.Dark;
    internal bool Demo { get; private set; }
    internal bool Contrast => theme!.Contrast || NamedTheme == "contrast";
    internal ScreenPrivacy Privacy => privacy;

    /// <summary>The colors were replaced. Brushes found in code must be found again.</summary>
    public event Action? ThemeChanged;

    /// <summary>The sign for the taskbar and the tray was repainted.</summary>
    internal event Action? IconChanged;
    internal (Color First, Color Second) IconColors { get; private set; }
    private ImageSource? picture;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Bench.Use();
        Preferences.TakeOldFolder(); // First: the journal would make the new folder itself.
        var demo = Demo = e.Args.Contains("--demo");
        var sample = demo || new[] { "--garden", "--rays", "--player", "--recordings" }.Any(e.Args.Contains);
        var rescue = e.Args.Contains(Crash.Argument);
        if (demo) WindowsStart.RunKey = @"Software\HandySteno-demo";
        else if (Bench.Folder != null) WindowsStart.RunKey = @"Software\HandySteno-bench";
        var home = Path.GetDirectoryName(Preferences.File)!;
        var data = Path.Combine(home, sample ? "support-demo" : "support");
        // A report written from the demo has to tell about the ordinary runs too. Pictures and checks are looked at by nobody.
        var real = !sample || demo && !new[] { "--shots", "--bar-check", "--header-check" }.Any(e.Args.Contains);
        log = new RunLog(CallSupport.OpenJournal(typeof(App).Assembly, real ? Path.Combine(home, "support") : data), sample);
        Crash.Watch(log.Journal, sample || rescue ? null : Crash.Restart);
        AppDomain.CurrentDomain.UnhandledException += (_, _) => { log.Leaving("crash"); log.Exit(); };
        var (quiet, updated) = (e.Args.Contains(WindowsStart.Quiet), e.Args.Contains("--updated"));
        log.Start(rescue ? "rescue" : sample ? "demo" : updated ? "updated" : "usual",
            rescue ? "crash" : updated ? "update" : quiet ? "windows" : e.Args.Any(arg => arg.StartsWith("--taskbar-", StringComparison.Ordinal)) ? "taskbar" : "person");
        // The windows read the phrases through Busy Garden, the code through the client.
        Garden.Speech.Load(typeof(App).Assembly);
        foreach (var project in new[] { typeof(App), typeof(Motion.GardenScene) }) Speech.Load(project.Assembly);
        if (rescue)
        {
            theme = Garden.Theme.Attach(this, "daisy");
            Rescue(data, hung: false);
            return;
        }
        (Options, loss) = Preferences.Load(Preferences.File);
        if (loss == SettingsLoss.Broken) Preferences.SetAside(Preferences.File);
        TellState();
        // The first to hear of a new language: windows write numbers and dates by the culture.
        Garden.Speech.Changed += () => CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = CallsText.Local;
        // Before the first text. HANDY_STENO_LANG=ru or en is for checks; ProcessChannel tells the core.
        SpeakLanguage(Environment.GetEnvironmentVariable("HANDY_STENO_LANG") is { Length: > 0 } named ? named : Options.Language);
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((window, _) => ((Window)window).Icon = picture));
        privacy.Set(Options.HideFromCapture);
        RayMotion.Current.User = Options.Animation;
        AttachTheme();
        if (demo && e.Args.Contains("--install-picture") && Array.IndexOf(e.Args, "--shots") is var place and >= 0 && place + 1 < e.Args.Length)
        {
            InstallPicture.Shots(e.Args[place + 1], $"install-{(Contrast ? "contrast" : Dark ? "dark" : "light")}.png");
            Shutdown();
            return;
        }
        // The page that checks the signs of rays needs neither the core nor a call.
        if (e.Args.Contains("--garden"))
        {
            var shots = Array.IndexOf(e.Args, "--shots") is var gardenAt and >= 0 && gardenAt + 1 < e.Args.Length ? e.Args[gardenAt + 1] : null;
            new GardenDemo(shots).Show();
            return;
        }
        if (e.Args.Contains("--rays"))
        {
            var shots = Array.IndexOf(e.Args, "--shots") is var at and >= 0 && at + 1 < e.Args.Length ? e.Args[at + 1] : null;
            new RaysGallery(shots).Show();
            return;
        }
        // The player with an invented call and invented sound, also without the core.
        if (e.Args.Contains("--player"))
        {
            var shots = Array.IndexOf(e.Args, "--shots") is var at and >= 0 && at + 1 < e.Args.Length ? e.Args[at + 1] : null;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            new PlayerDemo(shots).Start();
            return;
        }
        // The list of recordings and opening files, with invented recordings and without the core.
        if (e.Args.Contains("--recordings"))
        {
            var shots = Array.IndexOf(e.Args, "--shots") is var at and >= 0 && at + 1 < e.Args.Length ? e.Args[at + 1] : null;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            new RecordingsDemo(shots).Start();
            return;
        }
        // Before the first window: later Windows does not take it.
        if (demo || Bench.Folder != null) Native.UseTaskbarId(TaskbarIdentity.Demo);
        else if (!TaskbarIdentity.PinnedByPath(TaskbarIdentity.Pins())) Native.UseTaskbarId(TaskbarIdentity.Id);
        var menuShotsAt = Array.IndexOf(e.Args, "--shots");
        var menuShots = demo && menuShotsAt >= 0 && menuShotsAt + 1 < e.Args.Length ? e.Args[menuShotsAt + 1] : null;
        string? ReportOf(string check) => demo && Array.IndexOf(e.Args, check) is var at and >= 0 && at + 1 < e.Args.Length ? e.Args[at + 1] : null;
        var (barCheck, headerCheck) = (ReportOf("--bar-check"), ReportOf("--header-check"));
        var launch = e.Args.Contains("--taskbar-prepare") ? LaunchAction.Prepare
            : e.Args.Contains("--taskbar-records") ? LaunchAction.Records
            : e.Args.Contains("--taskbar-recent") ? LaunchAction.Recent : LaunchAction.Show;
        var instanceName = menuShots != null ? @"Local\HandySteno-menu-shots" : (barCheck ?? headerCheck) != null ? @"Local\HandySteno-bar-check" : demo ? @"Local\HandySteno-demo" : @"Local\HandySteno";
        instance = SingleInstance.Take(instanceName + Bench.Suffix,
            updated ? TimeSpan.FromSeconds(30) : TimeSpan.Zero, launch, AnswerTime, out var hung);
        if (instance == null)
        {
            if (hung) CallSupport.Hung(log);
            else log.Leaving("second_copy");
            // Nobody asked for the program when Windows starts it, and nobody looks at a check.
            if (hung && !quiet && menuShots == null && (barCheck ?? headerCheck) == null) Rescue(data, hung: true);
            else Shutdown(0);
            return;
        }
        var held = instance;
        // A plain second launch raises what is there; a taskbar task goes where it points.
        instance.OnSecondCopy(action => Dispatcher.BeginInvoke(() =>
        {
            Guard(() =>
            {
                if (action == LaunchAction.Exit) window?.ExitForInstaller();
                else if (action == LaunchAction.Show) window?.RaiseFromSecondCopy();
                else window?.FromTaskbar(action);
            });
            held.Answer();
        }));
        support = new CallSupport(typeof(App).Assembly, data, ReportKey, log);
        Place.Tell(log, Dark, Contrast);
        SystemEvents.PowerModeChanged += PowerChanged;
        SystemEvents.DisplaySettingsChanged += ScreensChanged;
        if (demo) support.Updates.UseDemoRelease();
        if (menuShots == null) Guard(() => SetTaskbarMenu(demo));
        // Crash.Watch has already written it down.
        AppDomain.CurrentDomain.UnhandledException += (_, _) => window?.RemoveTrayIcon();
        DispatcherUnhandledException += (_, crash) =>
        {
            // Without a window there is nothing to save yet. A fatal error ends the program and is written down above.
            if (window == null || FaultGuard.Fatal(crash.Exception)) return;
            crash.Handled = true;
            Report(crash.Exception);
        };
        ICoreChannel channel;
        CallClient? demoClient = null;
        Preparation? preparation = null;
        UpdateInstall update;
        Action? afterShow = null;
        try
        {
            // Arguments such as --demo belong to the core.
            var root = Root();
            update = new UpdateInstall(support.App with { InstallRoot = root }, support.Journal, demo);
            if (update.TakeResult(e.Args.Contains("--updated")) is { } result)
                // After the window: the first visible window must be the program's, not this message.
                afterShow = () =>
            {
                if (result.Error is { } message) Guard(() => window?.ShowUpdateFailed(message)); // There it can be downloaded again and reported.
                else
                    Native.Notice(Options.HideFromCapture, Speech.Text("app.updated-to-version", Garden.Pages.UpdatePage.Title(result.Version)), Speech.Text("common.busy-daisy"));
            };
            if (menuShots != null) (demoClient, channel) = new RecordingsDemo(null).PrepareCore();
            else channel = ProcessChannel.Start(ProcessChannel.FindRoot(), e.Args.Where(arg => arg is not ("--updated" or "--bar-check" or "--header-check" or WindowsStart.Quiet) && arg != barCheck && arg != headerCheck &&
                !arg.StartsWith("--taskbar-", StringComparison.Ordinal)).ToArray());
            if (!demo) support.Watch(preparation = new Preparation(root));
        }
        catch (Exception error)
        {
            support.StartFailed(error);
            log.Leaving("not_started");
            MessageBox.Show(Speech.Text("app.could-not-start-processing", error.Message), Speech.Text("common.busy-daisy"));
            if (!demo) Crash.Restart(); // An update or a message to the developer may help.
            Shutdown(1);
            return;
        }
        var first = new OverlayWindow(demoClient ?? new CallClient(channel), channel, support, preparation, update, launch == LaunchAction.Show && !quiet);
        if (demo && menuShots == null) GardenDemoPlayback.Start(GardenDemoStream.Dense);
        first.Show();
        window = first;
        log.Ready();
        // The call window closes last, after the call is saved: then the program ends, whatever hidden windows remain.
        first.Closed += (_, _) => Shutdown();
        if (launch != LaunchAction.Show) Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => first.FromTaskbar(launch));
        if (menuShots != null) Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => { if (e.Args.Contains("--windows-check")) first.WindowsCheck(menuShots); else first.MenuShots(menuShots); });
        if (barCheck != null) Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => first.BarCheck(barCheck));
        if (headerCheck != null) Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => first.HeaderCheck(headerCheck));
        if (afterShow != null) Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, afterShow);
    }

    private static string ReportKey => Path.Combine(AppContext.BaseDirectory, "report-hub.json");

    private static string Root() =>
        new DirectoryInfo(AppContext.BaseDirectory) is { Name: "app", Parent: { } parent } ? parent.FullName : ProcessChannel.FindRoot();

    /// <summary>The program has failed or the copy that runs does not answer: a new version and a message to the developer, nothing of our own.</summary>
    private void Rescue(string data, bool hung)
    {
        var help = new CallSupport(typeof(App).Assembly, data, ReportKey, log);
        Place.Tell(log!, Dark, Contrast);
        if (Demo) help.Updates.UseDemoRelease();
        var source = new Garden.Pages.UpdateSource(help.App, help.Updates)
        {
            Download = help.Download, Install = new UpdateInstall(help.App with { InstallRoot = Root() }, help.Journal, Demo), Installing = InstallPicture.Movie(),
        };
        var ways = new Garden.RescueWindow(Speech.Text("common.busy-daisy"), source, help.Feedback, Speech.Text("settings.the-journal-may-contain"), hung);
        ways.Closed += (_, _) => Shutdown();
        ways.Show();
    }

    private void SetTaskbarMenu(bool demo)
    {
        var exe = Environment.ProcessPath!;
        var list = new JumpList();
        var icons = Path.Combine(Path.GetDirectoryName(Preferences.File)!, demo ? "taskbar-demo-icons" : "taskbar-icons");
        Directory.CreateDirectory(icons);
        var record = TaskbarIcon(icons, "record");
        var records = TaskbarIcon(icons, "records");
        foreach (var (title, command, icon) in new[]
        {
            (Speech.Text("common.start-a-transcript"), "prepare", record),
            (Speech.Text("common.all-recordings"), "records", records),
            (Speech.Text("app.last-recording"), "recent", records),
        })
            list.JumpItems.Add(new JumpTask
            {
                Title = title, ApplicationPath = exe, Arguments = (demo ? "--demo " : "") + "--taskbar-" + command,
                IconResourcePath = icon, IconResourceIndex = 0,
            });
        JumpList.SetJumpList(this, list);
    }

    private static string TaskbarIcon(string directory, string icon)
    {
        const int size = 32;
        var view = new MenuIconView { Icon = icon, Width = size, Height = size };
        view.Measure(new Size(size, size));
        view.Arrange(new Rect(0, 0, size, size));
        view.UpdateLayout();
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var buffer = new MemoryStream();
        png.Save(buffer);
        var path = Path.Combine(directory, icon + ".ico");
        // ICO directory entry for a PNG image.
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        writer.Write((byte)size);
        writer.Write((byte)size);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write((uint)buffer.Length);
        writer.Write(22u);
        writer.Write(buffer.ToArray());
        return path;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.PowerModeChanged -= PowerChanged;
        SystemEvents.DisplaySettingsChanged -= ScreensChanged;
        window?.RemoveTrayIcon();
        log?.Exit();
        instance?.Dispose();
        privacy.Dispose();
        base.OnExit(e);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (!e.Cancel) log?.Leaving("windows");
    }

    /// <summary>For the journal: why the program is about to close, when it is not the user.</summary>
    internal void Leaving(string why) => log?.Leaving(why);

    private void PowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.StatusChange) log?.Add("power", null, ("what", e.Mode == PowerModes.Suspend ? "sleep" : "wake"));
    }

    private void ScreensChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() => log?.State("screens", ("screens", Place.Screens())));

    /// <summary>Every choice by its name. What the user has made up is only told apart from the usual.</summary>
    internal void TellState() => log?.State("window",
        ("settings", loss switch { SettingsLoss.Locked => "locked", SettingsLoss.Broken => "broken", _ => File.Exists(Preferences.File) ? "read" : "none" }),
        ("theme", Options.Theme is "light" or "dark" ? Options.Theme : "windows"), ("palette", Palette.Id), ("language", Options.Language is "ru" or "en" ? Options.Language : "windows"),
        ("animation", Options.Animation), ("check_updates", Options.CheckUpdates), ("hide_from_capture", Options.HideFromCapture),
        ("scale_zoom", Options.ScaleZoomMode == "fisheye" ? "fisheye" : "loupe"), ("hotkey", Options.Hotkey == new Preferences().Hotkey ? "usual" : "own"),
        ("bar", Options.Bar), ("minutes", Options.Minutes is { Length: < 20 } who && who.All(char.IsAsciiLetterLower) ? who : null), ("minutes_by_kind", Options.MinutesByKind),
        ("size", Options.Width == null ? "usual" : $"{Options.Width:0}x{Options.Height:0}"), ("autostart", WindowsStart.On));

    /// <summary>Writes down an error of the window and tells about it. The recording goes on in the core.</summary>
    internal void Report(Exception error)
    {
        var (fresh, news) = faults.Add(error, DateTime.UtcNow);
        if (fresh) support?.DesignFailed(error);
        if (news == FaultNews.Nothing) return;
        // Not from inside the failed drawing.
        Dispatcher.BeginInvoke(() =>
        {
            if (news == FaultNews.Note)
                try
                {
                    window?.ShowFault();
                    return;
                }
                catch (Exception second) when (!FaultGuard.Fatal(second)) { } // The window cannot say it itself.
            Native.Warn(Options.HideFromCapture, Speech.Text("app.the-program-window-has-errors") +
                            Speech.Text("app.close-busy-daisy-to-save") +
                            Speech.Text("app.right-click-the-icon-near"), Speech.Text("common.busy-daisy"));
        });
    }

    /// <summary>
    /// The client calls the window while it reads the core. An error that got back there would end the reading,
    /// and a core that nobody reads stops recording.
    /// </summary>
    internal void Guard(Action draw)
    {
        try { draw(); }
        catch (Exception error) when (!FaultGuard.Fatal(error)) { Report(error); }
    }

    internal void HideFromCapture(bool hide)
    {
        privacy.Set(hide); // At once, whatever happens to the file.
        if (loss == SettingsLoss.Locked) SaveOptions(Options); // Takes the old choices first, or they would win over this one.
        SaveOptions(Options with { HideFromCapture = hide });
        privacy.Set(hide);
    }

    /// <summary>The file with the settings could not be read at the start.</summary>
    internal bool OptionsLost => loss != SettingsLoss.None;

    /// <summary>The last change lives only until the program is closed.</summary>
    internal bool OptionsUnsaved { get; private set; }

    internal void SaveOptions(Preferences options)
    {
        Options = options;
        TellState();
        if (loss == SettingsLoss.Locked)
        {
            var (stored, still) = Preferences.Load(Preferences.File);
            OptionsUnsaved = still == SettingsLoss.Locked;
            if (OptionsUnsaved) return; // Writing now would wipe out everything chosen before.
            loss = still;
            Options = options.Over(stored);
            privacy.Set(Options.HideFromCapture);
        }
        OptionsUnsaved = !Options.Save(Preferences.File);
        if (!OptionsUnsaved) loss = SettingsLoss.None;
    }

    internal void ChooseAnimation(bool on)
    {
        RayMotion.Current.User = on;
        if (on != Options.Animation) SaveOptions(Options with { Animation = on });
    }

    internal void ChooseLanguage(string? language)
    {
        SaveOptions(Options with { Language = language });
        ShowLanguage();
    }

    private void ShowLanguage()
    {
        var before = Speech.Russian;
        SpeakLanguage(Options.Language);
        if (before == Speech.Russian) return;
        if (!Demo) Guard(() => SetTaskbarMenu(false));
        window?.ChangeLanguage();
    }

    private static void SpeakLanguage(string? language) => Garden.Speech.Choose(language switch
    {
        "ru" => Garden.LanguageChoice.Russian, "en" => Garden.LanguageChoice.English, _ => Garden.LanguageChoice.System,
    });

    internal void KeepUpdates(bool on) => SaveOptions(Options with { CheckUpdates = on });

    /// <summary>All choices as at the first start. Recordings, their folder and keys are not touched.</summary>
    internal void ResetOptions()
    {
        SaveOptions(Options.Fresh());
        privacy.Set(Options.HideFromCapture);
        RayMotion.Current.User = Options.Animation;
        theme!.ChoosePair(Palette.Id);
        theme.Choose(WantedTheme);
        ScaleZoomChanged?.Invoke();
        ShowLanguage();
        WindowsStart.Set(false);
        TellState();
    }

    /// <summary>The picker has already changed the theme, here the choice is only kept.</summary>
    internal void KeepPalette(string id)
    {
        if (id != Palette.Id) SaveOptions(Options with { Palette = id });
    }

    internal event Action? ScaleZoomChanged;

    internal void ChooseScaleZoom(string mode)
    {
        if (Options.ScaleZoomMode == mode) return;
        SaveOptions(Options with { ScaleZoomMode = mode });
        ScaleZoomChanged?.Invoke();
    }

    /// <summary>light, dark or null for the Windows theme. High contrast of Windows still wins.</summary>
    internal void ChooseTheme(string? theme)
    {
        if (theme == Options.Theme) return;
        SaveOptions(Options with { Theme = theme });
        this.theme!.Choose(WantedTheme);
    }

    // HANDY_STENO_THEME=light, dark or contrast helps to check a design without changing Windows.
    private static string? NamedTheme => Environment.GetEnvironmentVariable("HANDY_STENO_THEME") is { Length: > 0 } named ? named : null;

    private Garden.ThemeChoice WantedTheme => (NamedTheme ?? Options.Theme) switch
    {
        "light" => Garden.ThemeChoice.Light, "dark" => Garden.ThemeChoice.Dark, _ => Garden.ThemeChoice.System,
    };

    private void AttachTheme()
    {
        using (var icons = new StreamReader(typeof(App).Assembly.GetManifestResourceStream("icons.json")!)) BusyGarden.Motion.Data.Icons.Register(icons.ReadToEnd());
        theme = Garden.Theme.Attach(this, "daisy", Palette.Id, WantedTheme);
        ShowColors();
        PaintIcon();
        theme.Changed += ShowColors;
        theme.IconChanged += PaintIcon;
        settled.Tick += (_, _) => { settled.Stop(); ThemeChanged?.Invoke(); };
    }

    /// <summary>Puts our own few colors over those of Busy Garden.</summary>
    private void ShowColors()
    {
        var wanted = Contrast ? ContrastColors(NamedTheme == "contrast") : new ResourceDictionary
            { Source = new Uri($"Themes/{(Dark ? "Dark" : "Light")}.xaml", UriKind.Relative) };
        Resources.MergedDictionaries[Resources.MergedDictionaries.IndexOf(own ?? Resources.MergedDictionaries[^1])] = wanted;
        var first = own == null;
        own = wanted;
        ThemeChanged?.Invoke();
        // The colors flow to the new ones. Whoever has copied a color and not a brush has to take the last one.
        settled.Stop();
        if (!first && !Contrast && Garden.Animations.Allowed) settled.Start();
    }

    /// <summary>Colors the user has chosen in Windows. They are few, so people differ by their names only.</summary>
    /// <param name="all">Only for a check: Windows itself has no high contrast now, so Busy Garden gives the usual colors.</param>
    private static ResourceDictionary ContrastColors(bool all)
    {
        var (back, text, link) = (SystemColors.WindowColor, SystemColors.WindowTextColor, SystemColors.HotTrackColor);
        var colors = new ResourceDictionary();
        foreach (var name in Enumerable.Range(1, 6).Select(i => $"Speaker{i}")) colors[name] = Solid(text);
        colors["MicCut"] = Solid(link);
        if (!all) return colors;
        foreach (var name in new[] { "Surface", "Raised", "Tint", "WarningTint" }) colors[name] = Solid(back);
        foreach (var name in new[] { "Ink", "Muted", "Warning", "Hero", "SignFirst", "SignSecond" }) colors[name] = Solid(text);
        foreach (var name in new[] { "Record", "Others", "AccentText" }) colors[name] = Solid(link);
        colors["Accent"] = Solid(SystemColors.HighlightColor);
        colors["OnAccent"] = Solid(SystemColors.HighlightTextColor);
        colors["Line"] = Solid(Color.FromArgb(0x70, text.R, text.G, text.B)); // Also lies under the text of a chosen line.
        return colors;
    }

    private static SolidColorBrush Solid(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>The chosen colors, light or dark by the taskbar itself: the theme of the windows may differ from it.</summary>
    private void PaintIcon()
    {
        var colors = theme!.IconColors;
        IconColors = NamedTheme == "contrast" ? (SystemColors.WindowTextColor, SystemColors.WindowTextColor) : (colors.First, colors.Second);
        picture = AppIcon.Make(IconColors.First, IconColors.Second);
        foreach (Window window in Windows) if (window.IsLoaded) window.Icon = picture;
        IconChanged?.Invoke();
    }

    internal static SolidColorBrush Brush(uint argb)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16),
            (byte)(argb >> 8), (byte)argb));
        brush.Freeze();
        return brush;
    }
}
