using System.Reflection;
using BusyGarden;

namespace HandySteno.Client;

/// <summary>
/// Phrases by their keys, from texts/ru.json and texts/en.json. The window chooses the language of the process before anything
/// else (BusyGarden.Wpf.Speech), here it is only read: this library and the tests know nothing about windows.
/// </summary>
public static class Speech
{
    public static bool Russian => Tongue.Russian;

    /// <summary>Adds the dictionaries of another project. Its own ones the library reads by itself.</summary>
    public static void Load(Assembly project) => Tongue.Load(project);

    /// <summary>A phrase by its key, with {0}, {1}… filled in.</summary>
    public static string Text(string key, params object?[] values) => Tongue.Text(key, values!);

    /// <summary>A phrase about a number: key.one, key.few or key.many. The number is {0}, the other values follow.</summary>
    public static string Many(string key, int count, params object?[] values)
    {
        var form = !Russian ? count == 1 ? "one" : "many"
            : (count % 100) is >= 11 and <= 14 ? "many" : (count % 10) switch { 1 => "one", >= 2 and <= 4 => "few", _ => "many" };
        return Text($"{key}.{form}", [count, .. values]);
    }
}
