using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Words about a microphone whose icon was wrong.</summary>
internal static class MicText
{
    private static string Heard => Speech.Of("Похоже, микрофон включён: вас слышно.", "The microphone seems to be on: you can be heard.");

    /// <summary>The line that stays while there is a doubt.</summary>
    public static string? Doubt(Microphone? mic) => mic switch
    {
        { Heard: true } => Heard,
        { Doubt: not null, Unreliable: true } =>
            Speech.Of("Состояние микрофона неизвестно. Гарнитура не сообщает его надёжно, выключайте микрофон кольцом «Я».", "The microphone state is unknown. The headset does not report it reliably; mute with the “Me” ring."),
        { Doubt: not null } => Speech.Of("Состояние микрофона неизвестно. Точно выключить его можно кольцом «Я».", "The microphone state is unknown. To be sure it is off, use the “Me” ring."),
        _ => null,
    };

    /// <summary>The bar has room for a few words only.</summary>
    public static string? InBar(Microphone? mic) => mic switch
    {
        { Heard: true } => Speech.Of("Похоже, вас слышно", "You can probably be heard"),
        { Ask: not null } => Speech.Of("Значок и микрофон разошлись. Разверните окно.", "The icon and the microphone disagree. Expand the window."),
        { Check.Outcome: null, Check: not null } => Speech.Of("Идёт проверка кнопки. Разверните окно.", "The button is being checked. Expand the window."),
        { Check.Outcome: { } outcome } => OutcomeTitle(outcome),
        { Doubt: not null } => Speech.Of("Состояние микрофона неизвестно", "The microphone state is unknown"),
        _ => null,
    };

    public static string Ask(Microphone mic) =>
        mic.Ask == "again" ? Speech.Of("Это повторилось. Проверьте кнопку гарнитуры за четыре нажатия.", "It happened again. Check the headset button in four presses.")
            : Speech.Of("Значок показывал «выключен», а вас было слышно.", "The icon said “off”, but you could be heard.");

    public static string Step(MicCheck check) =>
        Pressed(check) || check.Reading ? Speech.Of("Горит лампочка выключенного микрофона?", "Is the mute light on?")
            : Speech.Of("Нажмите кнопку микрофона на гарнитуре. Горит лампочка выключенного микрофона?", "Press the microphone button on the headset. Is the mute light on?");

    public static bool Pressed(MicCheck check) => Signal(check, check.Step - 1) is "field" or "press" or "windows";

    public static string Seen(MicCheck check)
    {
        if (check.Reading) return Speech.Of("Ответ принят. Ждём гарнитуру…", "Got it. Waiting for the headset…");
        if (Pressed(check)) return Signal(check, check.Step - 1) switch
        {
            "field" => Speech.Of("Программа видит нажатие и состояние.", "The program sees the press and the state."),
            "windows" => Speech.Of("Windows заметила нажатие.", "Windows noticed the press."),
            _ => Speech.Of("Программа видит только нажатие.", "The program sees only the press."),
        };
        if (check.Step <= 1) return Speech.Of("Программа ждёт нажатия.", "The program is waiting for a press.");
        return Signal(check, check.Step - 2) switch
        {
            "field" => Speech.Of("Прошлый шаг: нажатие и состояние.", "Last step: the press and the state."),
            "windows" => Speech.Of("Прошлый шаг: Windows заметила нажатие.", "Last step: Windows noticed the press."),
            "press" => Speech.Of("Прошлый шаг: только нажатие.", "Last step: only the press."),
            _ => Speech.Of("Прошлый шаг: сигнала нет.", "Last step: no signal."),
        };
    }

    private static string? Signal(MicCheck check, int index) => check.Seen?.ElementAtOrDefault(index);

    public static string OutcomeTitle(string outcome) => outcome switch
    {
        "works" => Speech.Of("Значок и лампочка совпадают", "The icon and the light agree"),
        "field" => Speech.Of("Гарнитура сообщает состояние", "The headset reports its state"),
        "presses" => Speech.Of("Видны только нажатия", "Only presses are visible"),
        "nothing" => Speech.Of("Гарнитура не сообщает о кнопке", "The headset does not report the button"),
        _ => Speech.Of("Сигналы не совпали с ответами", "The signals did not match the answers"),
    };

    public static string Outcome(string outcome) => outcome switch
    {
        "works" => "",
        "field" => Speech.Of("До конца звонка значок следует за гарнитурой.", "Until the end of the call the icon follows the headset."),
        "presses" => Speech.Of("До конца звонка значок меняется по нажатиям. Нажимайте с небольшой паузой.", "Until the end of the call the icon changes with each press. Pause a little between presses."),
        _ => Speech.Of("Выключайте микрофон кольцом «Я», чтобы значок показывал его состояние.", "Mute with the “Me” ring so that the icon shows the real state."),
    };

    /// <summary>The message the user sees in the feedback form and may change before sending.</summary>
    public static string Report(string outcome) => Speech.Of("Значок микрофона расходится с гарнитурой. Итог проверки кнопки: ", "The microphone icon disagrees with the headset. Result of the button check: ") + outcome switch
    {
        "field" => Speech.Of("состояние в гарнитуре найдено.", "the state was found in the headset."),
        "presses" => Speech.Of("видны только нажатия.", "only presses are visible."),
        "nothing" => Speech.Of("нажатий не видно.", "no presses are visible."),
        _ => Speech.Of("сигналы не совпали с лампочкой.", "the signals did not match the light."),
    } + Speech.Of(" Подробности в журнале.", " Details are in the journal.");
}
