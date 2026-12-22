namespace HandySteno.Motion;

public sealed record HeroFrame(string Code, string State, double Progress, double PositionSeconds)
{
    public string? TransitionId { get; init; }
    public IReadOnlyList<SignFrame> Signs { get; init; } = [];
}

// A reusable clock for a hero's named transitions, including button departures and returns.
internal class HeroMotion(MotionHeroDefinition definition, string initial)
{
    public string State { get; private set; } = initial;
    public string? TransitionId { get; private set; }
    public double Entered { get; private set; }
    public double Duration { get; private set; }
    public double Position { get; set; }
    public double LastEnd => Entered + Duration;
    public bool Complete(double now) => now >= LastEnd;
    public double Progress(double now) => Duration == 0 ? 1 : Math.Clamp((now - Entered) / Duration, 0, 1);
    public HeroFrame Frame(double now) => new(definition.Code, State, Progress(now), Position) { TransitionId = TransitionId };

    public void Take(int number, double now)
    {
        var transition = definition.Transitions.Single(t => t.Id == $"{definition.Code}-{number}");
        if (transition.From != State && !(transition.From.EndsWith(".*", StringComparison.Ordinal) &&
            State.StartsWith(transition.From[..^1], StringComparison.Ordinal)))
            throw new InvalidOperationException($"{transition.Id}: cannot leave {State}");
        State = transition.To;
        TransitionId = transition.Id;
        Entered = now;
        Duration = transition.Timing is null ? 0 : MotionTimings.Seconds(transition.Timing);
    }

    // Reconcile snapshots and interruptions for which the model lacks an edge.
    public void Reconcile(string state, double now, string? timing = null)
    {
        State = state;
        TransitionId = null;
        Entered = now;
        Duration = timing is null ? 0 : MotionTimings.Seconds(timing);
    }
}

// Shared button-home choreography. A scene supplies work and landing events.
internal sealed class ButtonHomeMotion() : HeroMotion(GardenModel.HM, "дома")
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
        if (Complete(now))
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
