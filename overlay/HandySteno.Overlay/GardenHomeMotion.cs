using HandySteno.Motion;

namespace HandySteno.Overlay;

internal enum GardenHomePlace { Home, Leaving, Scene, Returning }

internal readonly record struct GardenHomeFrame(GardenHomePlace Place, double Fold, double Flight)
{
    internal bool Away => Place != GardenHomePlace.Home && (Place != GardenHomePlace.Leaving || Flight > 0)
        && (Place != GardenHomePlace.Returning || Flight < 1);
}

internal static class GardenHomeMotion
{
    internal static GardenHomeFrame At(HeroFrame frame) => frame.State switch
    {
        "дома.ждёт" when frame.TransitionId == "HM-12" && frame.Progress < 1 => new(GardenHomePlace.Returning, 1, frame.Progress),
        "дома.ждёт" => new(GardenHomePlace.Home, frame.TransitionId == "HM-1" ? frame.Progress : 1, 0),
        "складывается" => new(GardenHomePlace.Leaving, frame.Progress, 0),
        "летит" => new(GardenHomePlace.Leaving, 1, frame.Progress),
        "возвращается" => new(GardenHomePlace.Returning, 1, frame.Progress),
        "разворачивается" => new(GardenHomePlace.Returning, 1 - frame.Progress, 1),
        "дома" or "итог" => new(GardenHomePlace.Home, 0, 0),
        _ => new(GardenHomePlace.Scene, 1, 0)
    };

}
