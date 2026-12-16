using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using HandySteno.Client;
using Microsoft.Win32;

namespace HandySteno.Overlay;

public partial class App : Application
{
    private const string Personalize = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private bool dark;
    internal Preferences Options { get; private set; } = new();
    internal Palette Palette => Palettes.Find(Options.Palette);
    internal bool Dark => dark;

    /// <summary>The colors were replaced. Brushes found in code must be found again.</summary>
    public event Action? ThemeChanged;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = new CultureInfo("ru-RU");
        Preferences.TakeOldFolder();
        Options = Preferences.Load();
        ApplyTheme(first: true);
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(() => ApplyTheme());
        // An invented call must not get into the journal of real ones.
        var data = Path.Combine(Path.GetDirectoryName(Preferences.File)!, e.Args.Contains("--demo") ? "support-demo" : "support");
        var support = new CallSupport(typeof(App).Assembly, data, Path.Combine(AppContext.BaseDirectory, "report-hub.json"));
        AppDomain.CurrentDomain.UnhandledException += (_, crash) =>
        {
            if (crash.ExceptionObject is Exception fault) support.DesignFailed(fault);
        };
        ProcessChannel channel;
        Preparation? preparation = null;
        try
        {
            // Arguments such as --demo belong to the core.
            var root = ProcessChannel.FindRoot();
            channel = ProcessChannel.Start(root, e.Args);
            if (!e.Args.Contains("--demo")) preparation = new Preparation(root);
        }
        catch (Exception error)
        {
            MessageBox.Show($"Не удалось запустить обработку звонка.\n{error.Message}", "Стенограф");
            Shutdown(1);
            return;
        }
        new OverlayWindow(new CallClient(channel), channel, support, preparation).Show();
    }

    internal void SaveOptions(Preferences options)
    {
        Options = options;
        options.Save();
    }

    internal void ChoosePalette(Palette palette)
    {
        if (palette == Palette) return;
        SaveOptions(Options with { Palette = palette.Id });
        ApplyPalette();
    }

    private void ApplyTheme(bool first = false)
    {
        // HANDY_STENO_THEME=light or dark helps to check a design without changing Windows.
        var now = Environment.GetEnvironmentVariable("HANDY_STENO_THEME") is { } theme ? theme == "dark" : Registry.GetValue(Personalize, "AppsUseLightTheme", 1) is 0;
        if (!first && now == dark) return;
        dark = now;
        Resources.MergedDictionaries[0] = new ResourceDictionary
            { Source = new Uri($"Themes/{(dark ? "Dark" : "Light")}.xaml", UriKind.Relative) };
        ApplyPalette();
    }

    private void ApplyPalette()
    {
        var colors = Palette.In(dark);
        Resources["Accent"] = Brush(colors.Accent);
        Resources["OnAccent"] = Brush(colors.OnAccent);
        Resources["Tint"] = Brush(colors.Tint);
        Resources["SoundOthers"] = Brush(colors.Others);
        Resources["AccentText"] = Brush(colors.AccentText);
        ThemeChanged?.Invoke();
    }

    internal static SolidColorBrush Brush(uint argb)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16),
            (byte)(argb >> 8), (byte)argb));
        brush.Freeze();
        return brush;
    }
}
