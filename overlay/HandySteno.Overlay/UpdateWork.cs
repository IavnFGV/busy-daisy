using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Whether an update has to wait for the windows and the core to finish their work.</summary>
internal static class UpdateWork
{
    public static bool Busy(bool closing, bool starting, bool preparing, bool requestsWaiting,
        Phase phase, bool fileActive, string? minutesState) =>
        closing || starting || preparing || requestsWaiting || CallClient.WorkingOn(phase, fileActive, minutesState);
}
