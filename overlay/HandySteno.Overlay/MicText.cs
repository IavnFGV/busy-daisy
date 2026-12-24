using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Words about a microphone whose icon was wrong.</summary>
internal static class MicText
{
    private static string Heard => Speech.Text("mic.the-microphone-seems");

    /// <summary>The line that stays while there is a doubt.</summary>
    public static string? Doubt(Microphone? mic) => mic switch
    {
        { Heard: true } => Heard,
        { Doubt: not null, Unreliable: true } =>
            Speech.Text("mic.the-microphone-state-is-unknown-the-headset"),
        { Doubt: not null } => Speech.Text("mic.the-microphone-state-is-unknown-to-be-sure"),
        _ => null,
    };

    /// <summary>The bar has room for a few words only.</summary>
    public static string? InBar(Microphone? mic) => mic switch
    {
        { Heard: true } => Speech.Text("mic.you-can-probably-be-heard"),
        { Ask: not null } => Speech.Text("mic.the-icon-and-the-microphone-disagree"),
        { Check.Outcome: null, Check: not null } => Speech.Text("mic.the-button-is-being-checked"),
        { Check.Outcome: { } outcome } => OutcomeTitle(outcome),
        { Doubt: not null } => Speech.Text("mic.the-microphone-state-is-unknown"),
        _ => null,
    };

    public static string Ask(Microphone mic) =>
        mic.Ask == "again" ? Speech.Text("mic.it-happened-again-check")
            : Speech.Text("mic.the-icon-said-off-but");

    public static string Step(MicCheck check) =>
        Pressed(check) || check.Reading ? Speech.Text("mic.is-the-mute-light-on")
            : Speech.Text("mic.press-the-microphone-button");

    public static bool Pressed(MicCheck check) => Signal(check, check.Step - 1) is "field" or "press" or "windows";

    public static string Seen(MicCheck check)
    {
        if (check.Reading) return Speech.Text("mic.got-it-waiting");
        if (Pressed(check)) return Signal(check, check.Step - 1) switch
        {
            "field" => Speech.Text("mic.the-program-sees-the-press"),
            "windows" => Speech.Text("mic.windows-noticed-the-press"),
            _ => Speech.Text("mic.the-program-sees-only"),
        };
        if (check.Step <= 1) return Speech.Text("mic.the-program-is-waiting");
        return Signal(check, check.Step - 2) switch
        {
            "field" => Speech.Text("mic.last-step-the-press"),
            "windows" => Speech.Text("mic.last-step-windows-noticed"),
            "press" => Speech.Text("mic.last-step-only-the-press"),
            _ => Speech.Text("mic.last-step-no-signal"),
        };
    }

    private static string? Signal(MicCheck check, int index) => check.Seen?.ElementAtOrDefault(index);

    public static string OutcomeTitle(string outcome) => outcome switch
    {
        "works" => Speech.Text("mic.the-icon-and-the-light"),
        "field" => Speech.Text("mic.the-headset-reports-its-state"),
        "presses" => Speech.Text("mic.only-presses-are-visible"),
        "nothing" => Speech.Text("mic.the-headset-does-not-report"),
        _ => Speech.Text("mic.the-signals-did-not-match"),
    };

    public static string Outcome(string outcome) => outcome switch
    {
        "works" => "",
        "field" => Speech.Text("mic.until-the-end"),
        "presses" => Speech.Text("mic.until-the-end-of-the-call"),
        _ => Speech.Text("mic.mute-with-the-me-ring"),
    };

    /// <summary>The message the user sees in the feedback form and may change before sending.</summary>
    public static string Report(string outcome) => Speech.Text("mic.the-microphone-icon-disagrees") + outcome switch
    {
        "field" => Speech.Text("mic.the-state-was-found"),
        "presses" => Speech.Text("mic.only-presses-are-visible-small"),
        "nothing" => Speech.Text("mic.no-presses-are-visible"),
        _ => Speech.Text("mic.the-signals-did-not-match-the-light"),
    } + Speech.Text("mic.details-are-in-the-journal");
}
