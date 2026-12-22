using System.Windows;

namespace HandySteno.Overlay;

public sealed partial class GardenStrip
{
    internal bool Embedded { get; set; }

    /// <summary>The words of the sign under a point of the strip, for the player that covers it.</summary>
    internal string? LabelAt(Point point) => Hit(point) is { } mark ? Label(mark) : null;
    internal event Action? PlayerChanged;
    private Func<double, int?>? readyVoice;
    internal Func<double, int?>? ReadyVoice
    {
        get => readyVoice;
        set
        {
            readyVoice = value;
            layoutDirty = true;
            InvalidateVisual();
        }
    }
    internal Point WaitingCenter => Home?.Invoke() ?? new(Left, Ground - 9);
    internal string Status => status;
    internal bool HeroesOut => scene.Home.State is not ("дома" or "дома.ждёт" or "итог") || GardenHomeMotion.Gardener(GardenerFrame).Place != GardenHomePlace.Home;
    internal bool Waiting => !started && !ready;

    internal void RestoreDemoProgress()
    {
        scene.Advance(Now);
        layoutDirty = true;
    }

    internal void ResetForPlayer()
    {
        ResetZoom();
        HideAllFrames();
        Tick(false);
        model = new GardenData();
        ResetScene();
        ReadyVoice = null;
        hits.Clear();
        RefreshPieces();
        started = ready = stopped = noSpeech = false;
        selectedSign = 0;
        status = "";
        Wake();
    }
}
