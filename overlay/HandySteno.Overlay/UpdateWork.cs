using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Whether an update has to wait for the windows and the core to finish their work.</summary>
internal static class UpdateWork
{
    /// <summary>The way around while the program downloads by itself. Once it restarts for the installation there is nothing to choose.</summary>
    public static bool OffersBrowser(bool canInstall, bool hasUpdate, bool installing) => canInstall && hasUpdate && !installing;

    public static bool Busy(bool closing, bool starting, bool preparing, bool requestsWaiting,
        Phase phase, bool fileActive, string? minutesState) =>
        closing || starting || preparing || requestsWaiting || CallClient.WorkingOn(phase, fileActive, minutesState);
}
