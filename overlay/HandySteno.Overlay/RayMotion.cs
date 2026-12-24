namespace HandySteno.Overlay;

/// <summary>What moves in a sign. Each can be stopped on its own.</summary>
public enum RayRole
{
    /// <summary>Rays change shape, fill up, take the colors of speakers.</summary>
    Morph,

    /// <summary>The edge of the work swells, the voice stretches the rays.</summary>
    Wave,

    /// <summary>Small flowers beside replies.</summary>
    Flower,
}

/// <summary>How much a slow computer has given up, in this order: flowers first, then waves.</summary>
public enum RayLoad { Fine, NoFlowers, NoWaves }

/// <summary>
/// One switch for all signs of rays: the setting, Windows animations and the load of the computer.
/// Measuring the load is not here, only what follows from it and how it is told.
/// </summary>
public sealed class RayMotion
{
    private bool user = true, windows = true;
    private RayLoad load;

    public static RayMotion Current { get; } = new();

    public event Action? Changed;

    /// <summary>«Анимация» in the settings.</summary>
    public bool User { get => user; set => Set(ref user, value); }

    /// <summary>Animations of Windows.</summary>
    public bool Windows { get => windows; set => Set(ref windows, value); }

    public RayLoad Load { get => load; set => Set(ref load, value); }

    public bool Allows(RayRole role) => user && windows && role switch
    {
        RayRole.Flower => load == RayLoad.Fine,
        RayRole.Wave => load != RayLoad.NoWaves,
        _ => true,
    };

    /// <summary>Why something stands still, in words for the person. Null when everything moves.</summary>
    public string? Reason => !user ? Speech.Of("Анимация выключена в настройках.", "Animation is off in the settings.")
        : !windows ? Speech.Of("Анимация выключена в Windows.", "Animation is off in Windows.")
        : load switch
        {
            RayLoad.NoFlowers => Speech.Of("Компьютер не успевает рисовать, поэтому цветочки у реплик стоят.", "The computer cannot draw fast enough, so the flowers next to phrases stand still."),
            RayLoad.NoWaves => Speech.Of("Компьютер не успевает рисовать, поэтому цветочки у реплик и волны стоят.", "The computer cannot draw fast enough, so the flowers next to phrases and the waves stand still."),
            _ => null,
        };

    private void Set<T>(ref T field, T value)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Changed?.Invoke();
    }
}

/// <summary>
/// Asks for frames only while something moves. The sign gives the start and stop of its frames,
/// so nothing is drawn and no time is taken while it stands still.
/// </summary>
internal sealed class RayTicker(Action start, Action stop)
{
    public bool Running { get; private set; }

    /// <summary>Frames drawn since the start, for the page that checks the signs and for tests.</summary>
    public long Frames { get; private set; }

    public void Want(bool moving)
    {
        if (moving == Running) return;
        Running = moving;
        if (moving) start();
        else stop();
    }

    public void Count() => Frames++;
}
