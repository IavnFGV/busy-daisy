namespace HandySteno.Overlay;

internal static class SoundState
{
    public static double Loudness(double peak) => Math.Clamp((20 * Math.Log10(Math.Max(peak, 1e-6)) + 55) / 50, 0, 1);
    public static bool Audible(double peak) => Loudness(peak) > 0.1;

    public static string Describe(bool? recording, bool muted, bool quietMic, TimeSpan sinceHeard, string? doubt = null) =>
        recording == false ? "не записывается" :
        doubt == "heard" ? "похоже, включён" :
        doubt != null ? "состояние неизвестно" :
        muted ? "микрофон выключен" :
        quietMic ? "проверьте микрофон" :
        sinceHeard >= TimeSpan.FromSeconds(3) ? "тихо" : "слышно";
}
