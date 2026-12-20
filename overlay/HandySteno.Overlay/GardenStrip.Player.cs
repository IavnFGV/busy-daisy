using System.Windows;

namespace HandySteno.Overlay;

public sealed partial class GardenStrip
{
    internal bool Embedded { get; set; }
    internal event Action? PlayerChanged;
    internal Func<double, int?>? ReadyVoice { get; set; }
    internal Point WaitingCenter => new(Left, Ground - 9);
    internal bool Waiting => !started && !ready;

    internal void ResetForPlayer()
    {
        Tick(false);
        model = new GardenModel();
        ReadyVoice = null;
        planted.Clear();
        hits.Clear();
        changed = [];
        editing = null;
        started = ready = busy = stopped = noSpeech = resume = false;
        opened = gardener = speakerAt = 0;
        finishAt = -1;
        toggleAt = revisedAt = editAt = -10;
        status = "";
        Wake();
    }
}
