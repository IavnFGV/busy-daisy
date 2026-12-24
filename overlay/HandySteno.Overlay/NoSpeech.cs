namespace HandySteno.Overlay;

/// <summary>The words of a recording without speech: silence, sound or unknown (#155).</summary>
internal static class NoSpeech
{
    // One place for the texts: the row says them shortly, the window — in full.
    private static readonly Dictionary<string, (string Row, string Window)> Texts = new()
    {
        ["silence"] = (Speech.Text("no-speech.no-speech-silence"), Speech.Text("no-speech.no-speech-found-the-recording")),
        ["sound"] = (Speech.Text("no-speech.there-is-sound-no-speech"), Speech.Text("no-speech.there-is-sound-but-no")),
        ["unknown"] = (Speech.Text("no-speech.no-speech-found"), Speech.Text("no-speech.no-speech-found")),
    };

    /// <summary>The row's words for a reason, or null when the reason is not one.</summary>
    public static string? Row(string reason) => Texts.TryGetValue(reason, out var pair) ? pair.Row : null;

    /// <summary>The words for the opened record, or null when the reason is not one.</summary>
    public static string? Window(string reason) => Texts.TryGetValue(reason, out var pair) ? pair.Window : null;
}
