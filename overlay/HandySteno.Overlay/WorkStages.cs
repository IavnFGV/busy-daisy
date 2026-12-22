using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using HandySteno.Client;

namespace HandySteno.Overlay;

public sealed class WorkStages : UserControl
{
    private static readonly string[] Jobs = ["loudness", "text", "speakers"];
    private readonly WorkEta eta = new();
    private readonly Dictionary<string, WorkJob> seen = new();
    private readonly TextBlock heading = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 8) };
    private readonly Row[] rows;
    private string? call, told;
    private bool fading;

    public WorkStages()
    {
        var panel = new StackPanel { Margin = new(18, 8, 18, 8) };
        panel.Children.Add(heading);
        rows = [new("Громкость"), new("Текст"), new("Кто говорит")];
        foreach (var row in rows) panel.Children.Add(row.View);
        Content = panel;
        Focusable = false;
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
        Loaded += (_, _) => RayMotion.Current.Changed += MotionChanged;
        Unloaded += (_, _) => RayMotion.Current.Changed -= MotionChanged;
    }

    internal void Draw(CallClient client, bool shown)
    {
        if (call != client.Id)
        {
            call = client.Id;
            eta.Reset();
            seen.Clear();
            Hide();
        }
        if (call == null || !shown) { Hide(); return; }
        var work = Jobs.Select(job => client.Works.GetValueOrDefault((call, job))).ToArray();
        for (var i = 0; i < Jobs.Length; i++)
        {
            if (work[i] is not { } item || ReferenceEquals(seen.GetValueOrDefault(item.Job), item)) continue;
            seen[item.Job] = item;
            eta.Add(item.Job, item.State, item.AtS, item.DurationS, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
        }
        for (var i = 0; i < rows.Length; i++)
            rows[i].Draw(Jobs[i], work[i], work[1]?.State is "done" or "skipped", eta.Left(Jobs[i]));
        var active = Active(client);
        if (!active) { Finish(); return; }
        if (fading) { BeginAnimation(OpacityProperty, null); fading = false; }
        Opacity = 1;
        Visibility = Visibility.Visible;
        var left = eta.Total();
        heading.Text = left == null ? "Считаем, сколько осталось…" : "Осталось " + FileText.Left(left);
        AutomationProperties.SetName(this, heading.Text);
        Announce.Changed(this, heading.Text, ref told);
    }

    internal static bool Active(CallClient client)
    {
        if (client.Id is not { } id) return false;
        var work = Jobs.Select(job => client.Works.GetValueOrDefault((id, job))).ToArray();
        return work.Any(item => WorkStageText.Stage(item, client.File)) || client.File is { Active: true } && work.Any(item => item == null);
    }

    private void MotionChanged()
    {
        if (fading && !RayMotion.Current.Allows(RayRole.Morph)) Hide();
    }

    private void Hide()
    {
        fading = false;
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
        Visibility = Visibility.Collapsed;
        told = null;
    }

    private void Finish()
    {
        if (Visibility != Visibility.Visible || fading) return;
        if (!RayMotion.Current.Allows(RayRole.Morph)) { Hide(); return; }
        fading = true;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromSeconds(HandySteno.Motion.MotionTimings.Seconds("stages-fade")));
        fade.Completed += (_, _) => { if (fading) Hide(); };
        BeginAnimation(OpacityProperty, fade);
    }

    private sealed class Row
    {
        public Grid View { get; } = new() { Margin = new(0, 0, 0, 8) };
        private readonly RaySign sign = new() { Width = 22, Height = 22 };
        private readonly TextBlock state = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
        private readonly Border fill = new() { CornerRadius = new(2), HorizontalAlignment = HorizontalAlignment.Stretch };
        private readonly ColumnDefinition done = new(), rest = new();

        public Row(string name)
        {
            View.ColumnDefinitions.Add(new() { Width = new(30) });
            View.ColumnDefinitions.Add(new());
            View.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            View.RowDefinitions.Add(new() { Height = GridLength.Auto });
            View.RowDefinitions.Add(new() { Height = new(6) });
            View.Children.Add(sign);
            var title = new TextBlock { Text = name, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(title, 1);
            View.Children.Add(title);
            state.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            Grid.SetColumn(state, 2);
            View.Children.Add(state);
            var bar = new Grid { Height = 4, VerticalAlignment = VerticalAlignment.Bottom };
            bar.ColumnDefinitions.Add(done);
            bar.ColumnDefinitions.Add(rest);
            var track = new Border { CornerRadius = new(2) };
            track.SetResourceReference(Border.BackgroundProperty, "Line");
            Grid.SetColumnSpan(track, 2);
            bar.Children.Add(track);
            bar.Children.Add(fill);
            Grid.SetRow(bar, 1);
            Grid.SetColumn(bar, 1);
            Grid.SetColumnSpan(bar, 2);
            View.Children.Add(bar);
        }

        public void Draw(string job, WorkJob? work, bool textDone, double? left)
        {
            state.Text = WorkStageText.Status(job, work, textDone, left);
            var share = WorkStageText.Share(work);
            var ready = work is { State: "done" } or { State: "skipped", Reason: "silence" };
            sign.State = new() { WorkStage = ready ? "done" : work?.State ?? "queued" };
            fill.SetResourceReference(Border.BackgroundProperty, ready ? "SoundOthers" : "Accent");
            done.Width = new(share, GridUnitType.Star);
            rest.Width = new(1 - share, GridUnitType.Star);
        }
    }
}
