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
    internal bool Waiting => !started && !ready;

    internal void RestoreDemoProgress()
    {
        model.Advance(0, false);
        gardener = Math.Min(model.Position, pieceEnd);
        layoutDirty = true;
    }

    internal void ResetForPlayer()
    {
        ResetZoom();
        Tick(false);
        model = new GardenModel();
        ReadyVoice = null;
        planted.Clear();
        hits.Clear();
        changedSet.Clear();
        oldMarks.Clear();
        RefreshPieces();
        editing = null;
        started = ready = stopped = noSpeech = false;
        opened = gardener = speakerAt = 0;
        sowing = false;
        sowAt = sowDoneAt = sowReturnAt = -10;
        finishAt = -1;
        toggleAt = revisedAt = editAt = extinguishAt = failedAt = -10;
        sweepSpeakers = showSpeakers;
        selectedSign = driverPose = 0;
        status = "";
        Wake();
    }
}
