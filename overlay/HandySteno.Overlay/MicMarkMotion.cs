using HandySteno.Client;

namespace HandySteno.Overlay;

internal enum MicMarkKind { None, Noticed, Synced, Check, Success, NoSignal, Unknown }

internal readonly record struct MicMarkState(MicMarkKind Kind, int Step = 0, bool Pressed = false, bool Reading = false)
{
    public static MicMarkState From(Microphone? mic, bool synced = false) => mic switch
    {
        { Check.Outcome: "works" or "field" or "presses" } => new(MicMarkKind.Success),
        { Check.Outcome: not null } => new(MicMarkKind.NoSignal),
        { Check: { } check } => new(MicMarkKind.Check, Math.Clamp(check.Step - 1, 0, 3), MicText.Pressed(check), check.Reading),
        { Ask: not null } or { Heard: true } => new(MicMarkKind.Noticed),
        { Doubt: not null } => new(MicMarkKind.Unknown),
        { Muted: false } when synced => new(MicMarkKind.Synced),
        _ => default,
    };
}

internal sealed class MicMarkMotion(Func<MicMarkVariant>? chooseVariant = null)
{
    private double entered, duration;
    private double? pressed, answered;
    private MicMarkRay[]? largeFrom, smallFrom;

    public MicMarkVariant? PreferredVariant { get; set; }
    public MicMarkVariant Variant { get; private set; }
    public MicMarkState State { get; private set; }

    private double Until => Math.Max(entered + duration,
        Math.Max(pressed + MicMarkShape.Wave ?? entered, answered + MicMarkShape.Fill ?? entered));

    public bool Moving(double now) => State.Kind != MicMarkKind.None && now < Until;

    public bool Recheck(double now, RayMotion policy)
    {
        if (!policy.Allows(RayRole.Morph))
        {
            Finish(now);
            return false;
        }
        return Moving(now);
    }

    public bool Set(MicMarkState state, double now)
    {
        if (state == State) return false;
        var sameStep = State.Kind == MicMarkKind.Check && state.Kind == MicMarkKind.Check && state.Step == State.Step;
        if (!sameStep)
        {
            var fresh = State.Kind == MicMarkKind.None;
            if (fresh)
                Variant = PreferredVariant ?? chooseVariant?.Invoke() ?? (MicMarkVariant)Random.Shared.Next(2);
            largeFrom = fresh || state.Kind == MicMarkKind.None ? null : Frame(MicMarkShape.Large, now);
            smallFrom = fresh || state.Kind == MicMarkKind.None ? null : Frame(MicMarkShape.Small, now);
            entered = now;
            pressed = answered = null;
            duration = state.Kind switch
            {
                MicMarkKind.Noticed => MicMarkShape.Notice,
                MicMarkKind.Synced => MicMarkShape.Settle,
                MicMarkKind.Check => MicMarkShape.Divide,
                MicMarkKind.Success or MicMarkKind.NoSignal => MicMarkShape.Finish,
                MicMarkKind.Unknown when !fresh => MicMarkShape.Divide,
                _ => 0,
            };
        }
        if (state.Pressed) pressed ??= now;
        if (state.Reading) answered ??= now;
        State = state;
        return true;
    }

    public void Finish(double now)
    {
        var remaining = Until - now;
        if (remaining <= 0) return;
        entered -= remaining;
        pressed -= remaining;
        answered -= remaining;
    }

    public MicMarkRay[] Frame(int count, double now, bool animate = true)
    {
        if (!animate && State.Kind == MicMarkKind.Noticed)
            return MicMarkShape.Noticed(count, 0, Variant);
        var from = count == MicMarkShape.Small ? smallFrom : largeFrom;
        var t = Math.Clamp(now - entered, 0, duration);
        var blend = MicMarkShape.Smooth(t / MicMarkShape.Divide);
        return State.Kind switch
        {
            MicMarkKind.Noticed => Join(MicMarkShape.Noticed(count, t, Variant)),
            MicMarkKind.Synced => MicMarkShape.Settled(count, t, from ?? MicMarkShape.Ring(count)),
            MicMarkKind.Check => MicMarkShape.Blend(from ?? MicMarkShape.Ring(count), MicMarkShape.Checking(count, State.Step,
                MicMarkShape.Smooth((now - answered ?? 0) / MicMarkShape.Fill), now - pressed ?? 0), blend),
            MicMarkKind.Success or MicMarkKind.NoSignal => MicMarkShape.Result(count, t, State.Kind == MicMarkKind.NoSignal,
                from ?? MicMarkShape.Checking(count, 4, 1, 0)),
            MicMarkKind.Unknown => Join(MicMarkShape.Unknown(count)),
            _ => MicMarkShape.Ring(count),
        };

        MicMarkRay[] Join(MicMarkRay[] target) => from == null ? target : MicMarkShape.Blend(from, target, blend);
    }
}
