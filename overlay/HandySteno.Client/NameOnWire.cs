using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace HandySteno.Client;

/// <summary>
/// The files of a call keep the names nobody has given in Russian, whatever the language of the window: «Собеседник 2» is the
/// same person in every copy of the program. Here such a name gets the words of the window, a name given by hand stays.
/// </summary>
public sealed partial class NameOnWire : JsonConverter<string>
{
    public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => Shown(reader.GetString());
    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);

    public static string? Shown(string? name)
    {
        if (Speech.Russian || name is null) return name;
        var words = Plain().Match(name);
        if (!words.Success) return name;
        var who = words.Groups["who"].Value switch
        {
            "Я" => "Me", "Собеседники" => "Others", "Новый собеседник" => "New speaker", _ => "Speaker",
        };
        var call = words.Groups["call"].Value;
        return who + words.Groups["number"].Value + (call == "" ? "" : $", recording {call}");
    }

    [GeneratedRegex(@"^(?<who>Я|Собеседники|Собеседник|Новый собеседник)(?<number> (\d+|\?))?(, запись (?<call>\d+))?$")]
    private static partial Regex Plain();
}
