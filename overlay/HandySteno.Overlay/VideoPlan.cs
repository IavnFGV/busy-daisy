namespace HandySteno.Overlay;

internal static class VideoPlan
{
    public static string Cannot => Speech.Text("video.windows-cannot-show-the-video");
    public static string SoundOnly => Speech.Text("video.windows-cannot-show-the-video-you");

    public static bool Button(string? kind, bool recording) => kind == "video" && !recording;

    public static string? Message(string? kind, bool recording, bool failed, bool opened, bool hasVideo) =>
        recording ? Speech.Text("video.the-video-does-not-play")
        : kind != "video" ? Speech.Text("video.there-is-only-sound-here")
        : failed ? Cannot
        : opened && !hasVideo ? SoundOnly
        : !opened ? Speech.Text("video.opening-the-video") : null;
}
