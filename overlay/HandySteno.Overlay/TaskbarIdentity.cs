using System.IO;
using System.Text;

namespace HandySteno.Overlay;

/// <summary>
/// Without an identity of its own the program is known to the taskbar by its path. Windows finds the shortcut in the Start menu by it
/// and shows the picture of the file, which never changes, instead of the icon of the window in the chosen colors.
/// </summary>
internal static class TaskbarIdentity
{
    public const string Id = "IavnFGV.HandySteno", Demo = "HandySteno.Demo";
    private const string Program = "HandySteno.exe";

    /// <summary>A button pinned before knows the program by its path: with an identity its window would get a second button.</summary>
    public static bool PinnedByPath(IEnumerable<byte[]> pins) => pins.Any(pin => Holds(pin, Program) && !Holds(pin, Id));

    private static bool Holds(byte[] link, string text) =>
        Encoding.Latin1.GetString(link).Contains(text, StringComparison.OrdinalIgnoreCase)
        // Shortcuts keep names both ways, and the wide ones may start at an odd byte.
        || Encoding.Latin1.GetString(link).Contains(string.Concat(text.Select(letter => letter + "\0")), StringComparison.OrdinalIgnoreCase);

    public static IEnumerable<byte[]> Pins()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        try { return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.lnk").Select(File.ReadAllBytes).ToArray() : []; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }
}
