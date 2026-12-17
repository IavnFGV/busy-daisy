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
        { Doubt: not null } => "Состояние микрофона неизвестно",
        _ => null,
    };

    public static string Ask(Microphone mic) =>
        (mic.Ask == "again" ? "Это повторилось. Проверьте кнопку гарнитуры, это четыре нажатия." : "Значок показывал «выключен», а вас было слышно.")
        + " Запись продолжается.";

    public static string Step(MicCheck check) =>
        check.Reading ? "Смотрим, что сообщила гарнитура…"
        : "Нажмите кнопку микрофона на гарнитуре. Горит ли теперь лампочка выключенного микрофона?";

    public static string Seen(MicCheck check) => string.Join("\n", check.Seen.Select((seen, i) => $"{i + 1}. " + seen switch
    {
        "field" => "Видно нажатие и состояние",
        "press" => "Видно нажатие",
        "windows" => "Windows заметила нажатие",
        _ when i == check.Step - 1 && !check.Reading && check.Outcome == null => "Ждём нажатия",
        _ => "Ничего не видно",
    }));

    public static string Outcome(string outcome) => outcome switch
    {
        "works" => "Сейчас всё совпадает: значок показывает то же, что лампочка.",
        "field" => "Гарнитура сообщает своё состояние. До конца звонка значок следует за ней. " +
                   "Отправьте отчёт, и мы добавим эту модель насовсем.",
        "presses" => "Гарнитура сообщает только о нажатиях. До конца звонка значок меняется по ним. Не нажимайте кнопку слишком часто.",
        "nothing" => "Эта гарнитура не сообщает о кнопке. Выключайте микрофон кольцом «Я», тогда значок будет верным.",
        _ => "Сигналы гарнитуры не совпали с ответами. Выключайте микрофон кольцом «Я», тогда значок будет верным.",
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
