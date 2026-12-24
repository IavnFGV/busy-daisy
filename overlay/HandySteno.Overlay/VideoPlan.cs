namespace HandySteno.Overlay;

internal static class VideoPlan
{
    public static string Cannot => Speech.Of("Windows не может показать видео. Текст и время остаются.", "Windows cannot show the video. The text and the times stay.");
    public static string SoundOnly => Speech.Of("Windows не может показать видео. Звук можно слушать.", "Windows cannot show the video. You can listen to the sound.");

    public static bool Button(string? kind, bool recording) => kind == "video" && !recording;

    public static string? Message(string? kind, bool recording, bool failed, bool opened, bool hasVideo) =>
        recording ? Speech.Of("Во время записи видео не играет.", "The video does not play while recording.")
        : kind != "video" ? Speech.Of("Здесь только звук", "There is only sound here")
        : failed ? Cannot
        : opened && !hasVideo ? SoundOnly
        : !opened ? Speech.Of("Открываем видео…", "Opening the video…") : null;
}
