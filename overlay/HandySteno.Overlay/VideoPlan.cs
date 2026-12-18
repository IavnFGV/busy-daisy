namespace HandySteno.Overlay;

internal static class VideoPlan
{
    public const string Cannot = "Windows не может показать видео. Текст и время остаются.";
    public const string SoundOnly = "Windows не может показать видео. Звук можно слушать.";

    public static bool Button(string? kind, bool recording) => kind == "video" && !recording;

    public static string? Message(string? kind, bool recording, bool failed, bool opened, bool hasVideo) =>
        recording ? "Во время записи видео не играет."
        : kind != "video" ? "Здесь только звук"
        : failed ? Cannot
        : opened && !hasVideo ? SoundOnly
        : !opened ? "Открываем видео…" : null;
}
