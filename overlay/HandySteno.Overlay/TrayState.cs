using HandySteno.Client;

namespace HandySteno.Overlay;

internal enum TrayAction { None, Start, Prepare, Stop, Exit, Records, Settings }

/// <summary>What the icon near the clock says and offers. None is shown as a gray line.</summary>
internal sealed record TrayState(bool Recording, string Tip, string Record, TrayAction Action, string Exit)
{
    internal TrayAction MenuRecord { get; init; }

    /// <param name="phase">Idle while the window offers a new recording, whatever was recorded before.</param>
    /// <param name="lost">The core cannot be told anything.</param>
    /// <param name="recording">Sound is being written, also when the core is lost but still alive.</param>
    public static string Idle => Speech.Text("tray.busy-daisy-not-recording");

    public static TrayState Describe(Phase phase, bool lost, bool recording, bool canStart, bool closing)
    {
        var saving = phase == Phase.Saving && !lost || closing && recording;
        var (record, action) = phase switch
        {
            _ when saving => (Speech.Text("tray.saving-the-recording"), TrayAction.None),
            Phase.SaveFailed => (Speech.Text("common.could-not-save"), TrayAction.None),
            _ when recording => (Speech.Text("tray.stop-recording"), lost ? TrayAction.None : TrayAction.Stop),
            Phase.Done when !lost => (Speech.Text("common.new-recording"), closing ? TrayAction.None : TrayAction.Prepare),
            _ => (Speech.Text("common.start-recording"), canStart && !lost && !closing ? TrayAction.Start : TrayAction.None),
        };
        var tip = saving ? Speech.Text("tray.busy-daisy-saving-the-recording") : recording ? Speech.Text("tray.busy-daisy-recording")
            : lost && !closing ? Speech.Text("tray.busy-daisy-processing-has-stopped") : Idle;
        return new(recording, tip, record, action,
            recording && !closing ? Speech.Text("tray.stop-recording-and-exit") : Speech.Text("tray.exit"))
        { MenuRecord = phase == Phase.Idle && !recording && !lost && !closing ? TrayAction.Prepare : action };
    }
}
