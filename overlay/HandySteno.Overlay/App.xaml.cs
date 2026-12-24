using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using BusyGarden.Support;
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
    private SingleInstance? instance;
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
        Preferences.TakeOldFolder();
        (Options, loss) = Preferences.Load(Preferences.File);
        if (loss == SettingsLoss.Broken) Preferences.SetAside(Preferences.File);
        // Before the first text. HANDY_STENO_LANG=ru or en is for checks; ProcessChannel tells the core.
        Garden.Speech.Choose((Environment.GetEnvironmentVariable("HANDY_STENO_LANG") is { Length: > 0 } named ? named : Options.Language) switch
        {
            "ru" => Garden.LanguageChoice.Russian, "en" => Garden.LanguageChoice.English, _ => Garden.LanguageChoice.System,
        });
        CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = CallsText.Local;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((window, _) => ((Window)window).Icon = picture));
        privacy.Set(Options.HideFromCapture);
        RayMotion.Current.User = Options.Animation;
        RayMotion.Current.Windows = SystemParameters.ClientAreaAnimation;
        SystemParameters.StaticPropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(SystemParameters.ClientAreaAnimation))
                Dispatcher.BeginInvoke(() => RayMotion.Current.Windows = SystemParameters.ClientAreaAnimation);
        };
        // Two engines of rays live side by side until the signs move to Busy Garden (#230): one switch for both.
        void Follow() => Garden.Animations.User = RayMotion.Current.User && RayMotion.Current.Windows;
        RayMotion.Current.Changed += Follow;
        Follow();
        AttachTheme();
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
        // An invented call must not get into the journal of real ones.
        var demo = Demo = e.Args.Contains("--demo");
        if (demo) WindowsStart.RunKey = @"Software\HandySteno-demo";
        // Before the first window: later Windows does not take it.
        if (demo) Native.UseTaskbarId(TaskbarIdentity.Demo);
        else if (!TaskbarIdentity.PinnedByPath(TaskbarIdentity.Pins())) Native.UseTaskbarId(TaskbarIdentity.Id);
        var menuShotsAt = Array.IndexOf(e.Args, "--shots");
        var menuShots = demo && menuShotsAt >= 0 && menuShotsAt + 1 < e.Args.Length ? e.Args[menuShotsAt + 1] : null;
        var barCheckAt = Array.IndexOf(e.Args, "--bar-check");
        var barCheck = demo && barCheckAt >= 0 && barCheckAt + 1 < e.Args.Length ? e.Args[barCheckAt + 1] : null;
        var quiet = e.Args.Contains(WindowsStart.Quiet);
        var launch = e.Args.Contains("--taskbar-prepare") ? LaunchAction.Prepare
            : e.Args.Contains("--taskbar-records") ? LaunchAction.Records
            : e.Args.Contains("--taskbar-recent") ? LaunchAction.Recent : LaunchAction.Show;
        var instanceName = menuShots != null ? @"Local\HandySteno-menu-shots" : barCheck != null ? @"Local\HandySteno-bar-check" : demo ? @"Local\HandySteno-demo" : @"Local\HandySteno";
        instance = SingleInstance.Take(instanceName,
            e.Args.Contains("--updated") ? TimeSpan.FromSeconds(30) : TimeSpan.Zero, launch);
        if (instance == null)
        {
            Shutdown(0);
            return;
        }
        // A plain second launch raises what is there; a taskbar task goes where it points.
        instance.OnSecondCopy(action => Dispatcher.BeginInvoke(() => Guard(() =>
        {
            if (action == LaunchAction.Exit) window?.ExitForInstaller();
            else if (action == LaunchAction.Show) window?.RaiseFromSecondCopy();
            else window?.FromTaskbar(action);
        })));
        var data = Path.Combine(Path.GetDirectoryName(Preferences.File)!, demo ? "support-demo" : "support");
        support = new CallSupport(typeof(App).Assembly, data, Path.Combine(AppContext.BaseDirectory, "report-hub.json"));
        if (demo) support.Updates.UseDemoRelease();
        if (menuShots == null) Guard(() => SetTaskbarMenu(demo));
        AppDomain.CurrentDomain.UnhandledException += (_, crash) =>
        {
            if (crash.ExceptionObject is Exception fault) support.DesignFailed(fault);
            window?.RemoveTrayIcon();
        };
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
            var folder = new DirectoryInfo(AppContext.BaseDirectory);
            var root = folder is { Name: "app", Parent: { } parent } ? parent.FullName : ProcessChannel.FindRoot();
            update = new UpdateInstall(support.App with { InstallRoot = root }, support.Journal, demo);
            if (update.TakeResult(e.Args.Contains("--updated")) is { } result)
                // After the window: the first visible window must be the program's, not this message.
                afterShow = () =>
            {
                if (result.Error is { } message)
                    Native.Notice(Options.HideFromCapture, message + Speech.Of("\n\nСкачать установщик в браузере?", "\n\nDownload the installer in the browser?"), Speech.Of("Ромашка", "Busy Daisy"),
                        warning: true, yes: () => Dispatcher.BeginInvoke(() => Guard(() =>
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(UpdateChecker.DownloadAddress(support.App, result.Version).ToString()) { UseShellExecute = true })?.Dispose())));
                else
                    Native.Notice(Options.HideFromCapture, Speech.Of($"Обновились до версии {Garden.Pages.UpdatePage.Title(result.Version)}.", $"Updated to version {Garden.Pages.UpdatePage.Title(result.Version)}."), Speech.Of("Ромашка", "Busy Daisy"));
            };
            if (menuShots != null) (demoClient, channel) = new RecordingsDemo(null).PrepareCore();
            else channel = ProcessChannel.Start(ProcessChannel.FindRoot(), e.Args.Where(arg => arg is not ("--updated" or "--bar-check" or WindowsStart.Quiet) && arg != barCheck &&
                !arg.StartsWith("--taskbar-", StringComparison.Ordinal)).ToArray());
            if (!demo) preparation = new Preparation(root);
        }
        catch (Exception error)
        {
            MessageBox.Show(Speech.Of($"Не удалось запустить обработку звонка.\n{error.Message}", $"Could not start processing the call.\n{error.Message}"), Speech.Of("Ромашка", "Busy Daisy"));
            Shutdown(1);
            return;
        }
        var first = new OverlayWindow(demoClient ?? new CallClient(channel), channel, support, preparation, update, launch == LaunchAction.Show && !quiet);
        if (demo && menuShots == null) GardenDemoPlayback.Start(GardenDemoStream.Dense);
        first.Show();
        window = first;
        // The call window closes last, after the call is saved: then the program ends, whatever hidden windows remain.
        first.Closed += (_, _) => Shutdown();
        if (launch != LaunchAction.Show) Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => first.FromTaskbar(launch));
        if (menuShots != null) Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => first.MenuShots(menuShots));
        if (barCheck != null) Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => first.BarCheck(barCheck));
        if (afterShow != null) Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, afterShow);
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
            (Speech.Of("Начать стенограмму", "Start a transcript"), "prepare", record),
            (Speech.Of("Все записи", "All recordings"), "records", records),
            (Speech.Of("Последняя запись", "Last recording"), "recent", records),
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
        window?.RemoveTrayIcon();
        instance?.Dispose();
        privacy.Dispose();
        base.OnExit(e);
    }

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
            Native.Warn(Options.HideFromCapture, Speech.Of("Окно программы работает с ошибками. Если шла запись, она продолжается.\n\n", "The program window has errors. If a call was being recorded, the recording goes on.\n\n") +
                            Speech.Of("Закройте «Ромашку», чтобы сохранить звонок, и откройте снова. Если окно не слушается, ", "Close Busy Daisy to save the call, then open it again. If the window does not respond, ") +
                            Speech.Of("нажмите правой кнопкой на значок у часов и выберите выход.", "right-click the icon near the clock and choose Exit."), Speech.Of("Ромашка", "Busy Daisy"));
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

    /// <summary>For the next start: this one has made its texts already.</summary>
    internal void KeepLanguage(string? language) => SaveOptions(Options with { Language = language });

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
        WindowsStart.Set(false);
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
