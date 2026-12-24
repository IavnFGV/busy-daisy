using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using HandySteno.Client;
using Microsoft.Win32;

namespace HandySteno.Overlay;

/// <summary>The text of the shown recording, beside it: how much is ready, what has not been understood, copy and save.</summary>
public partial class TextWindow : Window
{
    private readonly CallClient client;
    private readonly Listening listening;
    private readonly Action<Func<Task>> run;
    private readonly Action<FeedRow> show;
    private readonly string title;
    private readonly string? call;
    private string? drawn, told;
    private int? before;
    private string? words; // Before the whole recording was sent to be recognized again.
    private string? note;

    internal TextWindow(CallClient client, Listening listening, Action<Func<Task>> run, Action<FeedRow> show, string title)
    {
        InitializeComponent();
        (this.client, this.listening, this.run, this.show, this.title, call) = (client, listening, run, show, title, client.Id);
        Header.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Draw();
    }

    internal void Draw()
    {
        if (client.Id != call) { Close(); return; }
        var progress = TextPlan.Progress(client);
        var waits = TextPlan.Waits(client);
        var gaps = TextPlan.Gaps(client.Feed);
        var empty = !client.Feed.Any(row => row.Utterance >= 0);
        var stopped = progress == null && client.File is { State: "paused" or "failed" };
        Sign.Share = waits ? null : progress;
        StopButton.ToolTip = client.File is { State: "done" } ? Speech.Of("Перестать слушать. Текст останется прежним.", "Stop listening. The text will stay as it was.") : Speech.Of("Перестать распознавать. Готовый текст останется, продолжить можно потом.", "Stop transcribing. The text that is ready will stay, you can go on later.");
        StopButton.Visibility = progress != null ? Visibility.Visible : Visibility.Collapsed;
        ShareText.Text = waits ? Speech.Of("Ждёт очереди", "Waits in the queue") : $"{Math.Round((progress ?? 0) * 100)} %";
        ShareText.Visibility = progress != null ? Visibility.Visible : Visibility.Collapsed;
        var again = client.File is { State: "done" };
        var whole = client.FileJobs.LastOrDefault(job => job.Call == call) is { Stage: "again" };
        if (progress != null && again)
        {
            note = null;
            if (whole) words ??= TextPlan.Words(client.Feed); else before ??= gaps.Count;
        }
        AgainButton.Visibility = again && progress == null && !client.Busy && gaps.Any(gap => !gap.Partly) ? Visibility.Visible : Visibility.Collapsed;
        var free = again && progress == null && !client.Busy;
        WholeButton.Visibility = WholeHint.Visibility = free ? Visibility.Visible : Visibility.Collapsed;
        RestoreButton.Content = TextPlan.Other(client.PreviousText);
        RestoreButton.Visibility = free && RestoreButton.Content != null ? Visibility.Visible : Visibility.Collapsed;
        var result = progress == null ? client.Works.GetValueOrDefault((call!, "text"))?.State : null;
        StateText.Text = progress != null && again ? whole ? Speech.Of("Распознаём заново. Пока здесь прежний текст.", "Transcribing again. The previous text is shown meanwhile.") : Speech.Of("Слушаем непонятные места. Остальной текст не меняется.", "Listening to the unclear places. The rest of the text does not change.")
            : note != null ? note
            : words is { } old && result == "done" ? TextPlan.HeardAll(old == TextPlan.Words(client.Feed), gaps.Count)
            : before is { } were && result == "done" ? TextPlan.Heard(were, gaps.Count)
            : (before != null || words != null) && result == "failed" ? Speech.Of("Не получилось. Текст остался прежним.", "It did not work. The text stayed as it was.")
            : progress != null ? waits ? Speech.Of("Готовое появится здесь же.", "The result will appear right here.") : Speech.Of("Слушаем и записываем.", "Listening and writing down.")
            : stopped ? Speech.Of("Распознано не до конца. Продолжить можно внизу окна записи.", "Not transcribed to the end. You can go on at the bottom of the recording window.")
            : empty ? Speech.Of("В этой записи нет речи.", "There is no speech in this recording.")
            : gaps.Count > 0 ? Speech.Of($"Не распознано: {TextPlan.Places(gaps.Count)}", $"Not recognized: {TextPlan.Places(gaps.Count)}") : Speech.Of("Распознано всё", "Everything is recognized");
        Announce.Changed(StateText, StateText.Text, ref told);
        Bottom.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        var playable = listening.Choice.Playable;
        var now = string.Join("\n", gaps.Select(gap => $"{gap.Row.Utterance}|{gap.Row.Part.Offset}|{gap.Start}|{gap.Partly}")) + playable;
        if (now == drawn) return;
        drawn = now;
        Places.Children.Clear();
        foreach (var gap in gaps) Places.Children.Add(Line(gap, playable));
    }

    private Border Line(TextGap gap, bool playable)
    {
        var time = CallTime.Format(gap.Start);
        var row = new DockPanel { Margin = new(0, 4, 0, 4) };
        var acts = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(acts, Dock.Right);
        if (playable) acts.Children.Add(Act(Speech.Of("Послушать", "Listen"), Speech.Of($"Послушать место {time}", $"Listen to the place {time}"), () => { listening.Go(gap.Start); if (!listening.Playing) listening.Play(); }));
        acts.Children.Add(Act(Speech.Of("Показать", "Show"), Speech.Of($"Показать место {time} в разговоре", $"Show the place {time} in the conversation"), () => show(gap.Row)));
        row.Children.Add(acts);
        row.Children.Add(new TextBlock { Text = time, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var length = new TextBlock { Text = gap.Partly ? Speech.Of("часть", "part") : gap.Length is { } seconds ? TextPlan.Seconds(seconds) : "", Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }.Sized("NoteSize");
        if (gap.Partly) length.ToolTip = Speech.Of("Часть этой фразы не распознана", "Part of this phrase was not recognized");
        length.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        row.Children.Add(length);
        var frame = new Border { BorderThickness = new(0, 1, 0, 0), Child = row };
        frame.SetResourceReference(Border.BorderBrushProperty, "Line");
        return frame;
    }

    private Button Act(string text, string name, Action click)
    {
        var button = new Button { Content = text, Padding = new(8, 0, 8, 0), MinHeight = 32, MinWidth = 0, Style = (Style)FindResource("Quiet") }.Sized("NoteSize");
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    private void Copy(object sender, RoutedEventArgs e) => MinutesWindow.Copy(MinutesText.Copy(client.Feed), CopyButton, Speech.Of("Скопировать", "Copy"));

    private void Save(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = Speech.Of("Сохранить текст", "Save the text"), FileName = TextPlan.FileName(title), DefaultExt = ".txt", Filter = Speech.Of("Текст|*.txt", "Text|*.txt") };
        if (dialog.ShowDialog(this) == true) SaveTo(dialog.FileName);
    }

    internal async void SaveTo(string path)
    {
        try
        {
            // With a mark, so that old editors read Russian too.
            await File.WriteAllTextAsync(path, MinutesText.Copy(client.Feed) + Environment.NewLine, new UTF8Encoding(true));
            SaveButton.Content = Speech.Of("Сохранено", "Saved");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { SaveButton.Content = Speech.Of("Не удалось", "Failed"); }
        await Task.Delay(1500);
        SaveButton.Content = Speech.Of("Сохранить в файл", "Save to a file");
    }

    private void Again(object sender, RoutedEventArgs e)
    {
        (before, words, note) = (null, null, null);
        if (call is { } id) run(() => client.FindTextAsync(id));
    }

    private void AgainWhole(object sender, RoutedEventArgs e)
    {
        (before, words, note) = (null, null, null);
        if (call is { } id) run(() => client.RecognizeAgainAsync(id));
    }

    private void Restore(object sender, RoutedEventArgs e)
    {
        var earlier = client.PreviousText == "earlier";
        if (call is not { } id) return;
        run(async () =>
        {
            await client.RestoreTextAsync(id);
            (before, words, note) = (null, null, earlier ? Speech.Of("Вернули прежний текст.", "The previous text is back.") : Speech.Of("Вернули новый текст.", "The new text is back."));
            Draw();
        });
    }

    private void Stop(object sender, RoutedEventArgs e) { if (call is { } id) run(() => client.PauseFileAsync(id)); }
    private void Dismiss(object sender, RoutedEventArgs e) => Close();
}
