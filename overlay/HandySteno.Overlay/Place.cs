using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Where the program runs, for the journal: numbers and versions, no names and no folders.</summary>
internal static class Place
{
    internal static void Tell(RunLog log, bool dark, bool contrast) => log.Add("place", null,
        ("windows", Environment.OSVersion.Version.ToString()), ("culture", CultureInfo.InstalledUICulture.Name),
        ("screens", Screens()), ("dark", dark), ("contrast", contrast),
        ("animation", SystemParameters.ClientAreaAnimation), ("graphics", RenderCapability.Tier >> 16),
        ("processors", Environment.ProcessorCount), ("memory_gb", GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >> 30), ("disk_free_gb", Free()),
        ("codex", Codex()), ("ollama", Ollama()));

    /// <summary>Like «2560x1440@150 1920x1080@100».</summary>
    internal static string Screens() => string.Join(' ', Native.FlightMonitors().Select(one => $"{one.Screen.Width}x{one.Screen.Height}@{one.Scale * 100:0}"));

    private static long? Free()
    {
        try { return new DriveInfo(Path.GetPathRoot(Preferences.File)!).AvailableFreeSpace >> 30; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    // Neither is started: only the files are looked at. Known folders and not variables, which a copy for checks changes.
    private static string Codex()
    {
        var npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
        try
        {
            using var about = JsonDocument.Parse(File.ReadAllText(Path.Combine(npm, "node_modules", "@openai", "codex", "package.json")));
            return Version.TryParse(about.RootElement.GetProperty("version").GetString(), out var version) ? version.ToString() : "found";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { }
        return InPath("codex.exe", "codex.cmd") is null ? "none" : "found";
    }

    private static string Ollama()
    {
        var usual = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama", "ollama.exe");
        if ((File.Exists(usual) ? usual : InPath("ollama.exe")) is not { } program) return "none";
        try { return FileVersionInfo.GetVersionInfo(program) is { FileMajorPart: var major, FileMinorPart: var minor, FileBuildPart: var build } && major + minor + build > 0 ? $"{major}.{minor}.{build}" : "found"; }
        catch (IOException) { return "found"; }
    }

    private static string? InPath(params string[] names) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .SelectMany(folder => names.Select(name => Path.Combine(folder, name))).FirstOrDefault(File.Exists);
}
