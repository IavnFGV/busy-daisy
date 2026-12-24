namespace HandySteno.Overlay;

internal static class SoundState
{
    public static double Loudness(double peak) => Math.Clamp((20 * Math.Log10(Math.Max(peak, 1e-6)) + 55) / 50, 0, 1);
    public static bool Audible(double peak) => Loudness(peak) > 0.1;

    public static string Describe(bool? recording, bool muted, bool quietMic, TimeSpan sinceHeard, string? doubt = null) =>
        recording == false ? Speech.Of("не записывается", "not recorded") :
        doubt == "heard" ? Speech.Of("похоже, включён", "seems to be on") :
        doubt != null ? Speech.Of("состояние неизвестно", "state unknown") :
        muted ? Speech.Of("микрофон выключен", "microphone off") :
        quietMic ? Speech.Of("проверьте микрофон", "check the microphone") :
        sinceHeard >= TimeSpan.FromSeconds(3) ? Speech.Of("тихо", "quiet") : Speech.Of("слышно", "sound");
}
