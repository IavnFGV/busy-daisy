using System.IO;
using System.Text.Json;

namespace HandySteno.Overlay;

/// <summary>Where the window with the minutes was. Talk: the conversation is shown beside them.</summary>
public sealed record MinutesPlace(double Left, double Top, double Width, double Height, bool Maximized, bool Talk);

/// <summary>What this design remembers between runs. Nothing about calls is stored here.</summary>
public sealed record Preferences
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    internal static string File => Path.Combine(
        Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Path.GetTempPath(), "HandySteno", "overlay.json");

    /// <summary>The program used to be called LiveCall. Its remembered place and journal move to the new name once.</summary>
    internal static void TakeOldFolder()
    {
        var now = Path.GetDirectoryName(File)!;
        var old = Path.Combine(Path.GetDirectoryName(now)!, "LiveCall");
        try { if (Directory.Exists(old) && !Directory.Exists(now)) Directory.Move(old, now); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Only the place is lost.
    }

    public double? Left { get; init; }
    public double? Top { get; init; }

    /// <summary>Size of the panel, also while the window is folded into the bar.</summary>
    public double? Width { get; init; }
    public double? Height { get; init; }
    public bool Bar { get; init; }
    public string Hotkey { get; init; } = "Ctrl+Shift+F9";
    public string? Palette { get; init; }

    /// <summary>Who kept the minutes last time. The consent to send text is asked for every call again.</summary>
    public string? Minutes { get; init; }

    /// <summary>The window with the minutes.</summary>
    public MinutesPlace? MinutesWindow { get; init; }

    public static Preferences Load()
    {
        try { return JsonSerializer.Deserialize<Preferences>(System.IO.File.ReadAllText(File)) ?? new(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllText(File, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Only the place is lost.
    }
}
