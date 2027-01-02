using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using BusyGarden.Wpf;
using HandySteno.Client;
using Microsoft.Win32;

namespace HandySteno.Overlay;

/// <summary>The text of the shown recording, beside it: how much is ready, what has not been understood, copy and save.</summary>
public partial class TextWindow : BusyGardenWindow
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
    private string? said; // The words before the unclear places were heard again.

    internal TextWindow(CallClient client, Listening listening, Action<Func<Task>> run, Action<FeedRow> show, string title)
    {
        InitializeComponent();
        (this.client, this.listening, this.run, this.show, this.title, call) = (client, listening, run, show, title, client.Id);
        this.FollowLanguage(() => { drawn = null; Draw(); });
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
        Glyph.Share = waits ? null : progress;
        var again = TextPlan.Ready(client);
        StopButton.ToolTip = again ? Speech.Text("text.stop-listening-the-text") : Speech.Text("text.stop-transcribing-the-text");
        StopButton.Visibility = progress != null ? Visibility.Visible : Visibility.Collapsed;
        ShareText.Text = waits ? Speech.Text("common.waits-in-the-queue") : $"{Math.Round((progress ?? 0) * 100)} %";
        ShareText.Visibility = progress != null ? Visibility.Visible : Visibility.Collapsed;
        var whole = client.FileJobs.LastOrDefault(job => job.Call == call) is { Stage: "again" };
        if (progress != null && again)
        {
            note = null;
            if (whole) words ??= TextPlan.Words(client.Feed); else if (before == null) (before, said) = (gaps.Count, TextPlan.Words(client.Feed));
        }
        AgainButton.Visibility = progress == null && !client.Busy && TextPlan.Retries(client, gaps) ? Visibility.Visible : Visibility.Collapsed;
        var free = again && progress == null && !client.Busy;
        WholeButton.Visibility = WholeHint.Visibility = free ? Visibility.Visible : Visibility.Collapsed;
        RestoreButton.Content = TextPlan.Other(client.PreviousText);
        RestoreButton.Visibility = free && RestoreButton.Content != null ? Visibility.Visible : Visibility.Collapsed;
        var result = progress == null ? client.Works.GetValueOrDefault((call!, "text"))?.State : null;
        StateText.Text = progress != null && again ? whole ? Speech.Text("text.transcribing-again-the-previous-text") : Speech.Text("text.listening-to-the-unclear-places")
            : note != null ? note
            : words is { } old && result == "done" ? TextPlan.HeardAll(old == TextPlan.Words(client.Feed), gaps.Count)
            : before is { } were && result == "done" ? TextPlan.Heard(were, gaps.Count, said != TextPlan.Words(client.Feed))
            : (before != null || words != null) && result == "failed" ? Speech.Text("text.it-did-not-work")
            : progress != null ? waits ? Speech.Text("text.the-result-will-appear-right") : Speech.Text("text.listening-and-writing-down")
            : stopped ? Speech.Text("text.not-transcribed-to-the-end")
            : empty ? Speech.Text("common.there-is-no-speech")
            : gaps.Count > 0 ? Speech.Text("text.not-recognized-named", TextPlan.Places(gaps.Count)) : Speech.Text("text.everything-is-recognized");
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
        if (playable) acts.Children.Add(Act(Speech.Text("common.listen"), Speech.Text("text.listen-to-the-place", time), () => { listening.Go(gap.Start); if (!listening.Playing) listening.Play(); }));
        acts.Children.Add(Act(Speech.Text("text.show"), Speech.Text("text.show-the-place", time), () => show(gap.Row)));
        row.Children.Add(acts);
        row.Children.Add(new TextBlock { Text = time, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var length = new TextBlock { Text = gap.Partly ? Speech.Text("text.part") : gap.Length is { } seconds ? gap.Row.Unheard ? MinutesText.Time(seconds) : TextPlan.Seconds(seconds) : "", Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }.Sized("NoteSize");
        if (gap.Partly) length.ToolTip = Speech.Text("text.part-of-this-phrase");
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

    private void Copy(object sender, RoutedEventArgs e) => MinutesWindow.Copy(MinutesText.Copy(client.Feed), CopyButton, Speech.Text("common.copy"));

    private void Save(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = Speech.Text("text.save-the-text"), FileName = TextPlan.FileName(title), DefaultExt = ".txt", Filter = Speech.Text("text.text-txt") };
        if (dialog.ShowDialog(this) == true) SaveTo(dialog.FileName);
    }

    internal async void SaveTo(string path)
    {
        try
        {
            var kind = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
            var text = kind is "srt" or "vtt" or "md" && call != null ? await client.ExportAsync(call, kind) : MinutesText.Copy(client.Feed) + Environment.NewLine;
            // With a mark, so that old editors and players read Russian too.
            await File.WriteAllTextAsync(path, text, new UTF8Encoding(kind is not ("vtt" or "md")));
            SaveButton.SetCurrentValue(ContentProperty, Speech.Text("text.saved"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CoreException) { SaveButton.SetCurrentValue(ContentProperty, Speech.Text("common.failed")); }
        await Task.Delay(1500);
        SaveButton.SetCurrentValue(ContentProperty, Speech.Text("text.save-to-a-file"));
    }

    private void Again(object sender, RoutedEventArgs e) => Ask(client.FindTextAsync);

    private void AgainWhole(object sender, RoutedEventArgs e) => Ask(client.RecognizeAgainAsync);

    /// <summary>A refusal says why right here, beside the button: there may be no sound, or it is only in the cloud.</summary>
    private void Ask(Func<string, Task<bool>> command)
    {
        (before, words, note) = (null, null, null);
        if (call is not { } id) return;
        run(async () =>
        {
            try { await command(id); }
            catch (CoreException error) { note = error.Message; }
            if (IsLoaded) Draw();
        });
    }

    private void Restore(object sender, RoutedEventArgs e)
    {
        var earlier = client.PreviousText == "earlier";
        if (call is not { } id) return;
        run(async () =>
        {
            await client.RestoreTextAsync(id);
            (before, words, note) = (null, null, earlier ? Speech.Text("text.the-previous-text-is-back") : Speech.Text("text.the-new-text-is-back"));
            Draw();
        });
    }

    private void Stop(object sender, RoutedEventArgs e) { if (call is { } id) run(() => client.PauseFileAsync(id)); }
}
