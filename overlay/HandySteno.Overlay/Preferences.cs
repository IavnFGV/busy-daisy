using System.IO;
using System.Text.Json;

namespace HandySteno.Overlay;

/// <summary>Where the window with the minutes was. Talk: the conversation is shown beside them.</summary>
public sealed record MinutesPlace(double Left, double Top, double Width, double Height, bool Maximized, bool Talk);

/// <summary>Where the separate video window was.</summary>
public sealed record VideoPlace(double Left, double Top, double Width, double Height, bool Maximized);

/// <summary>Locked: the file is there and may be whole. Broken: there is nothing to keep in it.</summary>
public enum SettingsLoss { None, Locked, Broken }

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

    /// <summary>light or dark; null follows Windows.</summary>
    public string? Theme { get; init; }

    /// <summary>ru or en; null follows Windows. Works from the next start: texts are made once.</summary>
    public string? Language { get; init; }

    /// <summary>Look for a new version once a day. It is never downloaded without a click.</summary>
    public bool CheckUpdates { get; init; } = true;
    public string ScaleZoomMode { get; init; } = "loupe";

    /// <summary>The windows are not seen in screen sharing and screenshots.</summary>
    public bool HideFromCapture { get; init; }

    /// <summary>Signs of rays move. Off: they show the end of every change at once.</summary>
    public bool Animation { get; init; } = true;

    /// <summary>Who kept the minutes last time. The consent to send text is asked for every call again.</summary>
    public string? Minutes { get; init; }

    /// <summary>Ready minutes are shown by kinds, not in the order of the conversation.</summary>
    public bool MinutesByKind { get; init; }

    /// <summary>The window with the minutes.</summary>
    public MinutesPlace? MinutesWindow { get; init; }
    public VideoPlace? VideoWindow { get; init; }
    public ProtocolPlace? RecordProtocolWindow { get; init; }

    public static (Preferences Options, SettingsLoss Loss) Load(string path)
    {
        for (var attempt = 0; ; attempt++)
            try
            {
                return JsonSerializer.Deserialize<Preferences>(System.IO.File.ReadAllText(path)) is { } stored
                    ? (stored, SettingsLoss.None) : (new(), SettingsLoss.Broken);
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return (new(), SettingsLoss.None); }
            catch (JsonException) { return (new(), SettingsLoss.Broken); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (attempt == 4) return (new(), SettingsLoss.Locked);
                Thread.Sleep(50); // Another copy may be writing it right now.
            }
    }

    /// <summary>Everything as at the first start. Only the places of the windows stay: they are not a choice.</summary>
    public Preferences Fresh() => new()
    {
        Left = Left, Top = Top, Width = Width, Height = Height, Bar = Bar,
        MinutesWindow = MinutesWindow, VideoWindow = VideoWindow, RecordProtocolWindow = RecordProtocolWindow,
    };

    /// <summary>A file that cannot be understood stays beside the new one.</summary>
    internal static void SetAside(string path)
    {
        try { System.IO.File.Copy(path, path + ".broken", overwrite: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>These choices over the ones that could not be read before. What was not touched is taken from there.</summary>
    public Preferences Over(Preferences stored)
    {
        var (usual, result) = (new Preferences(), stored with { });
        foreach (var property in typeof(Preferences).GetProperties())
            if (property.GetValue(this) is var value && !Equals(value, property.GetValue(usual))) property.SetValue(result, value);
        return result;
    }

    /// <summary>The old file stays whole until the new one is ready. False when nothing has been saved.</summary>
    public bool Save(string path)
    {
        var fresh = $"{path}.{Environment.ProcessId}.new";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var stream = System.IO.File.Create(fresh))
            {
                JsonSerializer.Serialize(stream, this, Json);
                stream.Flush(flushToDisk: true);
            }
            System.IO.File.Move(fresh, path, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { System.IO.File.Delete(fresh); }
            catch (Exception second) when (second is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }
}
