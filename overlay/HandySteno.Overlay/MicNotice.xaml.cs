using System.Windows;
using System.Windows.Controls;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Tells that the icon and the microphone differ, and leads through the check. All rules are in the core.</summary>
public partial class MicNotice : UserControl
{
    private CallClient? client;
    private Action<Func<Task>>? run;

    public MicNotice() => InitializeComponent();

    /// <summary>The user wants to write to the developer. Nothing is sent by this.</summary>
    internal event Action<Button, string>? Report;

    internal void Use(CallClient value, Action<Func<Task>> command) => (client, run) = (value, command);

    internal void Draw(bool allowed)
    {
        var mic = allowed && !client!.CoreLost ? client.Microphone : null;
        var (ask, check) = (mic?.Ask, mic?.Check);
        var doubt = MicText.Doubt(mic);
        // The question and the check say it themselves, except that the user can be heard.
        if (mic is { Heard: false } && (ask != null || check != null)) doubt = null;
        Show(this, doubt != null || ask != null || check != null);
        if (Visibility != Visibility.Visible) return;
        var heard = mic is { Heard: true };
        Frame.SetResourceReference(Border.BackgroundProperty, heard ? "WarningTint" : "Tint");
        DoubtText.SetResourceReference(TextBlock.ForegroundProperty, heard ? "Warning" : "Ink");
        DoubtText.Text = doubt ?? "";
        Show(DoubtText, doubt != null);
        Show(Talk, ask != null || check != null);
        Talk.Margin = new Thickness(0, doubt != null ? 8 : 0, 0, 0);
        var running = check is { Outcome: null };
        TitleText.Text = check == null ? "Значок и микрофон разошлись"
            : running ? $"Проверка кнопки, нажатие {check.Step} из {check.Steps}" : "Проверка кнопки закончена";
        BodyText.Text = check == null ? ask != null ? MicText.Ask(mic!) : ""
            : running ? MicText.Step(check) : MicText.Outcome(check.Outcome!);
        SeenText.Text = running ? MicText.Seen(check!) : "";
        Show(SeenText, running);
        Show(CareText, running);
        Show(AskButtons, check == null && ask != null);
        var again = ask == "again";
        OnButton.Style = (Style)FindResource(again ? typeof(Button) : "Primary");
        CheckButton.Style = (Style)FindResource(again ? "Primary" : typeof(Button));
        Show(LampButtons, running); // Never disabled, or the keyboard would lose its place at every step. The core skips an extra answer.
        Show(OutcomeButtons, check is { Outcome: not null });
        Show(ReportButton, check is { Outcome: not null and not "works" });
    }

    private static void Show(UIElement element, bool visible) =>
        element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private void MicIsOn(object sender, RoutedEventArgs e) => run!(client!.SyncMicAsync);
    private void Check(object sender, RoutedEventArgs e) => run!(client!.StartMicCheckAsync);
    private void Skip(object sender, RoutedEventArgs e) => run!(client!.SkipMicCheckAsync);
    private void Lit(object sender, RoutedEventArgs e) => run!(() => client!.AnswerMicCheckAsync(true));
    private void Dark(object sender, RoutedEventArgs e) => run!(() => client!.AnswerMicCheckAsync(false));
    private void Cancel(object sender, RoutedEventArgs e) => run!(client!.CancelMicCheckAsync);

    private void Tell(object sender, RoutedEventArgs e)
    {
        if (client!.Microphone?.Check?.Outcome is { } outcome) Report?.Invoke(ReportButton, MicText.Report(outcome));
    }
}
