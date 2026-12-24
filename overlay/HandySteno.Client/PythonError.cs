using System.Text.RegularExpressions;
using BusyGarden.Support;

namespace HandySteno.Client;

/// <summary>
/// Takes the last Python traceback out of an error output and keeps only the kind of the error and places in the code.
/// The message and the source lines are dropped: they may quote what the program was working on.
/// </summary>
public static partial class PythonError
{
    /// <param name="root">Folder of the application; its name in the result is <paramref name="marker"/>.</param>
    public static EventError? Find(IEnumerable<string> output, string root, string marker)
    {
        List<string>? frames = null;
        EventError? found = null;
        foreach (var line in output)
            if (line.Contains("Traceback (most recent call last):")) frames = [];
            else if (frames == null) continue;
            else if (Frame().Match(line) is { Success: true } frame)
                frames.Add($"  File \"{Place(frame.Groups[1].Value)}\", line {frame.Groups[2].Value}, in {frame.Groups[3].Value}");
            else if (line.Length > 0 && !char.IsWhiteSpace(line[0]) && Kind().Match(line) is { Success: true } kind)
            {
                // Text that only looks like a traceback must not get through as a name.
                var type = Known().IsMatch(kind.Groups[1].Value) ? kind.Groups[1].Value : "UnknownError";
                found = new EventError(type, null,
                    string.Join("\n", frames.Prepend("Traceback (most recent call last):").Append($"{type}: message removed")));
                frames = null;
            }
        return found;

        string Place(string path)
        {
            if (!Path().IsMatch(path)) return "unknown";
            path = path.Replace('\\', '/');
            var home = root.Replace('\\', '/').TrimEnd('/') + "/";
            if (path.StartsWith(home, StringComparison.OrdinalIgnoreCase)) return $"{marker}/{path[home.Length..]}";
            var packages = path.LastIndexOf("site-packages/", StringComparison.Ordinal);
            return packages >= 0 ? path[packages..] : path[(path.LastIndexOf('/') + 1)..];
        }
    }

    [GeneratedRegex("^\\s+File \"(.+?)\", line (\\d+), in ([A-Za-z0-9_.<>]+)\\s*$")]
    private static partial Regex Frame();

    [GeneratedRegex(@"^(?:[^\r\n""]*[\\/])?[A-Za-z0-9_.\- ]+\.py$|^<[A-Za-z0-9_. ]+>$")]
    private static partial Regex Path();

    [GeneratedRegex("(Error|Exception|Exit|Interrupt|Warning|Timeout|Failure)$")]
    private static partial Regex Known();

    [GeneratedRegex(@"^([A-Za-z_][\w.]*)(?::|\s*$)")]
    private static partial Regex Kind();
}
