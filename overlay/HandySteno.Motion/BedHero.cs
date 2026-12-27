using BusyGarden.Motion;

namespace HandySteno.Motion;

/// <summary>A hero of the garden bed: the engine of Busy Garden with the times of Daisy. The scene itself decides whether anything moves, so the clock always runs.</summary>
internal class BedHero(MotionHeroDefinition definition, string initial)
    : HeroMotion(definition, initial, new RayMotion { User = true, System = true }, MotionTimings.Seconds)
{
    // By the end and not by the share: the scene steps exactly to LastEnd, and a share may round to a little less than one there.
    public bool Over(double now) => now >= LastEnd;
}

// Shared button-home choreography. A scene supplies work and landing events.
internal sealed class ButtonHomeMotion() : BedHero(GardenModel.HM, "дома")
{
    private double returnFrom;

    public void Depart(double now)
    {
        if (State == "дома") Take(2, now);
        else if (State == "дома.ждёт") Take(3, now);
    }

    public void Return(int transition, double now)
    {
        returnFrom = Position;
        Take(transition, now);
    }

    public void Interrupted(double now)
    {
        if (State is "дома" or "итог") { Reconcile("итог", now); return; }
        returnFrom = Position;
        Reconcile("возвращается", now, "flight");
    }

    public bool Advance(double now, double workPosition)
    {
        bool landed = false;
        if (Over(now))
        {
            switch (State)
            {
                case "складывается": Take(4, now); break;
                case "летит": Take(5, now); landed = true; break;
                case "превращается.раздвоение": Take(6, now); break;
                case "возвращается.полив": Take(8, now); break;
                case "превращается.слияние": Take(9, now); break;
                case "работает.трос": returnFrom = 0; Take(10, now); break;
                case "возвращается": Take(13, now); break;
                case "разворачивается": Take(14, now); break;
            }
        }
        if (State == "работает") Position = workPosition;
        if (State is "возвращается.полив" or "возвращается" or "дома.ждёт")
            Position = returnFrom * (1 - Progress(now));
        if (State is "превращается.слияние" or "работает.трос" or "разворачивается" or "итог") Position = 0;
        return landed;
    }
}
