namespace HandySteno.Overlay;

internal enum GardenHomePlace { Home, Leaving, Scene, Returning }

internal readonly record struct GardenHomeFrame(GardenHomePlace Place, double Fold, double Flight)
{
    internal bool Away => Place != GardenHomePlace.Home && (Place != GardenHomePlace.Leaving || Flight > 0)
        && (Place != GardenHomePlace.Returning || Flight < 1);
}

internal static class GardenHomeMotion
{
    internal const double FoldSeconds = .3, FlightSeconds = .45, Departure = FoldSeconds + FlightSeconds;
    internal const double Return = FlightSeconds + FoldSeconds;
    internal static GardenHomeFrame At(bool animated, bool waiting, double departureAge, double returnAge)
    {
        if (!animated) return new(GardenHomePlace.Home, 0, 0);
        if (returnAge >= 0)
        {
            if (returnAge >= Return) return new(GardenHomePlace.Home, 0, 0);
            return new(GardenHomePlace.Returning, 1 - Math.Clamp((returnAge - FlightSeconds) / FoldSeconds, 0, 1),
                Math.Clamp(returnAge / FlightSeconds, 0, 1));
        }
        if (departureAge < 0) return new(GardenHomePlace.Home, waiting ? 1 : 0, 0);
        if (departureAge < Departure)
            return new(GardenHomePlace.Leaving, Math.Clamp(departureAge / FoldSeconds, 0, 1),
                Math.Clamp((departureAge - FoldSeconds) / FlightSeconds, 0, 1));
        return new(GardenHomePlace.Scene, 1, 0);
    }
}
