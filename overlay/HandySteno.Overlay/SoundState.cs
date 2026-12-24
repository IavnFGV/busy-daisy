namespace HandySteno.Overlay;

internal static class SoundState
{
    public static double Loudness(double peak) => Math.Clamp((20 * Math.Log10(Math.Max(peak, 1e-6)) + 55) / 50, 0, 1);
    public static bool Audible(double peak) => Loudness(peak) > 0.1;

    public static string Describe(bool? recording, bool muted, bool quietMic, TimeSpan sinceHeard, string? doubt = null) =>
        recording == false ? Speech.Text("sound.not-recorded") :
        doubt == "heard" ? Speech.Text("sound.seems-to-be-on") :
        doubt != null ? Speech.Text("sound.state-unknown") :
        muted ? Speech.Text("sound.microphone-off") :
        quietMic ? Speech.Text("sound.check-the-microphone") :
        sinceHeard >= TimeSpan.FromSeconds(3) ? Speech.Text("sound.quiet") : Speech.Text("sound.sound");
}
