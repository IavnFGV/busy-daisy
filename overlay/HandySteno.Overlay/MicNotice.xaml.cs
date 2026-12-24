using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Tells that the icon and the microphone differ, and leads through the check. All rules are in the core.</summary>
public partial class MicNotice : UserControl
{
    private readonly MicMarkMotion motion = new();
    private readonly DispatcherTimer syncTimer = new() { Interval = TimeSpan.FromSeconds(1.6) };
    private CallClient? client;
    private Action<Func<Task>>? run;
    private MicMark? compactMark;
    private Microphone? answering;

    public MicNotice()
    {
        InitializeComponent();
        Mark.Use(motion);
        motion.PreferredVariant = Environment.GetEnvironmentVariable("HANDY_STENO_MIC_MARK") switch
        {
            "falling" => MicMarkVariant.Falling,
            "split" => MicMarkVariant.Split,
            _ => null,
        };
        syncTimer.Tick += (_, _) =>
        {
            syncTimer.Stop();
            Changed?.Invoke();
        };
        Unloaded += (_, _) => syncTimer.Stop();
    }

    /// <summary>The user wants to write to the developer. Nothing is sent by this.</summary>
    internal event Action<Button, string>? Report;
    internal event Action? Changed;

    internal void Use(CallClient value, Action<Func<Task>> command, MicMark compact)
    {
        (client, run, compactMark) = (value, command, compact);
        compact.Use(motion);
    }

    internal string? Draw(bool allowed, bool panel, bool bar, bool hasProblems)
    {
        var mic = allowed && !client!.CoreLost ? client.Microphone : null;
        // The state can arrive before the reply to SyncMicAsync.
        if (answering != null && CanShowSynced(mic)) mic = answering;
        var state = MicMarkState.From(mic, syncTimer.IsEnabled);
        if (state.Kind != MicMarkKind.Synced) syncTimer.Stop();
        var changed = motion.Set(state, MicMark.Now);

        var barText = bar && (!hasProblems || mic is { Heard: true })
            ? state.Kind == MicMarkKind.Synced ? Speech.Of("Микрофон включён", "The microphone is on") : MicText.InBar(mic)
            : null;
        Show(compactMark!, barText != null);
        Show(this, panel && state.Kind != MicMarkKind.None);
        if (changed)
        {
            Mark.Refresh();
            compactMark!.Refresh();
        }
        if (Visibility == Visibility.Visible) DrawCopy(mic!, state.Kind);
        return barText;
    }

    private void DrawCopy(Microphone mic, MicMarkKind kind)
    {
        var check = mic.Check;
        var running = kind == MicMarkKind.Check;
        var asking = check == null && mic.Ask != null;
        var outcome = check?.Outcome;
        var plain = kind is MicMarkKind.Unknown or MicMarkKind.Synced;
        Frame.SetResourceReference(Border.BackgroundProperty, plain ? "Surface" : "Tint");
        Copy.VerticalAlignment = plain ? VerticalAlignment.Center : VerticalAlignment.Top;
        TitleText.FontWeight = plain ? FontWeights.Medium : FontWeights.SemiBold;
        TitleText.Text = kind switch
        {
            MicMarkKind.Check => Speech.Of($"Проверка кнопки · {check!.Step} из {check.Steps}", $"Button check · {check!.Step} of {check.Steps}"),
            MicMarkKind.Unknown => Speech.Of("Состояние микрофона неизвестно", "The microphone state is unknown"),
            MicMarkKind.Synced => Speech.Of("Микрофон включён", "The microphone is on"),
            MicMarkKind.Success or MicMarkKind.NoSignal => MicText.OutcomeTitle(outcome!),
            _ when asking => Speech.Of("Значок и микрофон разошлись", "The icon and the microphone disagree"),
            _ => MicText.Doubt(mic) ?? "",
        };
        BodyText.Text = running ? MicText.Step(check!) : asking ? MicText.Ask(mic) : outcome != null ? MicText.Outcome(outcome) : "";
        BodyText.MinHeight = running ? 36 : 0;
        Show(BodyText, BodyText.Text.Length > 0);
        if (running) SeenText.Text = MicText.Seen(check!);
        Show(SeenText, running);
        Show(CareText, running);
        Show(AskButtons, asking);
        if (asking)
        {
            var again = mic.Ask == "again";
            Grid.SetColumn(OnButton, OnButton.TabIndex = again ? 1 : 0);
            Grid.SetColumn(CheckButton, CheckButton.TabIndex = again ? 0 : 1);
            OnButton.Style = (Style)FindResource(again ? typeof(Button) : "Primary");
            CheckButton.Style = (Style)FindResource(again ? "Primary" : typeof(Button));
        }
        Show(LampButtons, running); // Keep the keyboard in place; the core skips an extra answer.
        Show(OutcomeButtons, outcome != null);
        Show(ReportButton, outcome is not (null or "works")); // A headset without signals is worth a report most of all.
    }

    private static void Show(UIElement element, bool visible) =>
        element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private static bool CanShowSynced(Microphone? mic) => mic is { Muted: false, Doubt: null, Ask: null, Check: null };

    private void MicIsOn(object sender, RoutedEventArgs e)
    {
        if (answering != null || client?.Microphone is not { Ask: not null } question) return;
        answering = question;
        run!(async () =>
        {
            try
            {
                if (await client.SyncMicAsync() && CanShowSynced(client.Microphone)) syncTimer.Start();
            }
            finally
            {
                answering = null;
                Changed?.Invoke();
            }
        });
    }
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
