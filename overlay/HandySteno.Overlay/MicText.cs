using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Words about a microphone whose icon was wrong.</summary>
internal static class MicText
{
    private const string Heard = "Похоже, микрофон включён: вас слышно.";

    /// <summary>The line that stays while there is a doubt.</summary>
    public static string? Doubt(Microphone? mic) => mic switch
    {
        { Heard: true } => Heard,
        { Doubt: not null, Unreliable: true } =>
            "Состояние микрофона неизвестно. Гарнитура не сообщает его надёжно, выключайте микрофон кольцом «Я».",
        { Doubt: not null } => "Состояние микрофона неизвестно. Точно выключить его можно кольцом «Я».",
        _ => null,
    };

    /// <summary>The bar has room for a few words only.</summary>
    public static string? InBar(Microphone? mic) => mic switch
    {
        { Heard: true } => "Похоже, вас слышно",
        { Ask: not null } => "Значок и микрофон разошлись. Разверните окно.",
        { Check.Outcome: null, Check: not null } => "Идёт проверка кнопки. Разверните окно.",
        { Check.Outcome: { } outcome } => OutcomeTitle(outcome),
        { Doubt: not null } => "Состояние микрофона неизвестно",
        _ => null,
    };

    public static string Ask(Microphone mic) =>
        mic.Ask == "again" ? "Это повторилось. Проверьте кнопку гарнитуры за четыре нажатия."
            : "Значок показывал «выключен», а вас было слышно.";

    public static string Step(MicCheck check) =>
        Pressed(check) || check.Reading ? "Горит лампочка выключенного микрофона?"
            : "Нажмите кнопку микрофона на гарнитуре. Горит лампочка выключенного микрофона?";

    public static bool Pressed(MicCheck check) => Signal(check, check.Step - 1) is "field" or "press" or "windows";

    public static string Seen(MicCheck check)
    {
        if (check.Reading) return "Ответ принят. Ждём гарнитуру…";
        if (Pressed(check)) return Signal(check, check.Step - 1) switch
        {
            "field" => "Программа видит нажатие и состояние.",
            "windows" => "Windows заметила нажатие.",
            _ => "Программа видит только нажатие.",
        };
        if (check.Step <= 1) return "Программа ждёт нажатия.";
        return Signal(check, check.Step - 2) switch
        {
            "field" => "Прошлый шаг: нажатие и состояние.",
            "windows" => "Прошлый шаг: Windows заметила нажатие.",
            "press" => "Прошлый шаг: только нажатие.",
            _ => "Прошлый шаг: сигнала нет.",
        };
    }

    private static string? Signal(MicCheck check, int index) => check.Seen?.ElementAtOrDefault(index);

    public static string OutcomeTitle(string outcome) => outcome switch
    {
        "works" => "Значок и лампочка совпадают",
        "field" => "Гарнитура сообщает состояние",
        "presses" => "Видны только нажатия",
        "nothing" => "Гарнитура не сообщает о кнопке",
        _ => "Сигналы не совпали с ответами",
    };

    public static string Outcome(string outcome) => outcome switch
    {
        "works" => "",
        "field" => "До конца звонка значок следует за гарнитурой.",
        "presses" => "До конца звонка значок меняется по нажатиям. Нажимайте с небольшой паузой.",
        _ => "Выключайте микрофон кольцом «Я», чтобы значок показывал его состояние.",
    };

    /// <summary>The message the user sees in the feedback form and may change before sending.</summary>
    public static string Report(string outcome) => "Значок микрофона расходится с гарнитурой. Итог проверки кнопки: " + outcome switch
    {
        "field" => "состояние в гарнитуре найдено.",
        "presses" => "видны только нажатия.",
        "nothing" => "нажатий не видно.",
        _ => "сигналы не совпали с лампочкой.",
    } + " Подробности в журнале.";
}
