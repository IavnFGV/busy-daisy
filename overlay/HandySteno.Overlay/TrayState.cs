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
    public static string Idle => Speech.Of("Ромашка: запись не идёт", "Busy Daisy: not recording");

    public static TrayState Describe(Phase phase, bool lost, bool recording, bool canStart, bool closing)
    {
        var saving = phase == Phase.Saving && !lost || closing && recording;
        var (record, action) = phase switch
        {
            _ when saving => (Speech.Of("Сохраняем запись…", "Saving the recording…"), TrayAction.None),
            Phase.SaveFailed => (Speech.Of("Ошибка сохранения", "Could not save"), TrayAction.None),
            _ when recording => (Speech.Of("Остановить запись", "Stop recording"), lost ? TrayAction.None : TrayAction.Stop),
            Phase.Done when !lost => (Speech.Of("Новая запись", "New recording"), closing ? TrayAction.None : TrayAction.Prepare),
            _ => (Speech.Of("Начать запись", "Start recording"), canStart && !lost && !closing ? TrayAction.Start : TrayAction.None),
        };
        var tip = saving ? Speech.Of("Ромашка: сохраняем запись", "Busy Daisy: saving the recording") : recording ? Speech.Of("Ромашка: идёт запись", "Busy Daisy: recording")
            : lost && !closing ? Speech.Of("Ромашка: обработка остановилась", "Busy Daisy: processing has stopped") : Idle;
        return new(recording, tip, record, action,
            recording && !closing ? Speech.Of("Остановить запись и выйти", "Stop recording and exit") : Speech.Of("Выйти", "Exit"))
        { MenuRecord = phase == Phase.Idle && !recording && !lost && !closing ? TrayAction.Prepare : action };
    }
}
