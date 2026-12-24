using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>
/// The loading of the models as it is shown at the start of a call and for a file: the ring with the percent inside,
/// a row for each model and a hint. The ring itself waves, gathers into the logo and stands still by <see cref="RayMotion"/>.
/// </summary>
internal sealed class LoadingPanel : StackPanel
{
    private const double WordsWidth = 92; // Two lines of words keep away from the rays.
    private readonly TextBlock label = new TextBlock
    {
        FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
    }.Sized("PageSize");
    private readonly StackPanel rows = new();
    private readonly TextBlock hint = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private (IReadOnlyList<Stage> Stages, bool Russian)? drawn;

    public LoadingPanel()
    {
        Ring = new VoiceRing();
        Ring.SetResourceReference(VoiceRing.FromProperty, "Accent");
        Ring.SetResourceReference(VoiceRing.ToProperty, "Others");
        Ring.SetResourceReference(VoiceRing.RestProperty, "Muted");
        label.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        System.Windows.Documents.Typography.SetNumeralAlignment(label, FontNumeralAlignment.Tabular);
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var middle = new Grid { Height = 220, Margin = new Thickness(0, 0, 0, 14) };
        middle.Children.Add(Ring);
        middle.Children.Add(label);
        Children.Add(middle);
        Children.Add(rows);
        Children.Add(hint);
    }

    public VoiceRing Ring { get; }

    /// <summary>What stands inside the ring: the percent, or words of a smaller size.</summary>
    public TextBlock Label => label;

    /// <summary>A line under the rows; empty hides it.</summary>
    public string Hint
    {
        get => hint.Text;
        set
        {
            hint.Text = value;
            hint.Visibility = value == "" ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    public bool StagesShown
    {
        get => rows.Visibility == Visibility.Visible;
        set => rows.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Words inside the ring instead of the percent: they must fit.</summary>
    public void Say(string text, string size)
    {
        label.Text = text;
        label.MaxWidth = WordsWidth;
        label.Sized(size);
    }

    /// <summary>The ring is full and starts to gather into the logo.</summary>
    public void Complete()
    {
        Ring.Share = 1;
        label.Text = "100%";
    }

    /// <summary>One row for each model, the ring follows their sizes. The same list is not drawn twice.</summary>
    public void Draw(IReadOnlyList<Stage> stages)
    {
        if (drawn is { } last && ReferenceEquals(last.Stages, stages) && last.Russian == Speech.Russian) return;
        drawn = (stages, Speech.Russian);
        rows.Children.Clear();
        double done = 0, total = 0;
        foreach (var stage in stages)
        {
            var steps = Math.Max(1, stage.Total);
            total += steps;
            done += stage.State is "ready" or "failed" ? steps : stage.Done;
            var title = stage.Id switch
            {
                "speech" => Speech.Text("loading.finding-speech"),
                "text" => Speech.Text("loading.transcribing"),
                "speakers" => Speech.Text("loading.telling-voices-apart"),
                _ => stage.Id,
            };
            var state = stage.State switch
            {
                "loading" when stage.Total > 0 => Speech.Text("common.of", stage.Done, stage.Total),
                "loading" => Speech.Text("loading.loading"),
                "ready" => Speech.Text("common.done-small"),
                "failed" => Speech.Text("loading.did-not-load"),
                _ => Speech.Text("common.waiting-small"),
            };
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var detail = new TextBlock { Text = state };
            var color = stage.State switch { "failed" => "Warning", "loading" => "AccentText", _ => "Muted" };
            detail.SetResourceReference(TextBlock.ForegroundProperty, color);
            DockPanel.SetDock(detail, Dock.Right);
            var mark = new Ellipse { Width = 10, Height = 10, StrokeThickness = 2, Margin = new Thickness(0, 1, 10, 0) };
            mark.SetResourceReference(Shape.StrokeProperty, color);
            if (stage.State == "ready") mark.SetResourceReference(Shape.FillProperty, color);
            row.Children.Add(detail);
            row.Children.Add(mark);
            row.Children.Add(new TextBlock { Text = title });
            rows.Children.Add(row);
        }
        var share = total > 0 ? done / total : 0;
        if (done > 0) share = Math.Max(share, Ring.Share); // A stage may learn its size late. The ring must not go back.
        Ring.Share = share;
        label.Text = $"{Math.Round(share * 100)}%";
        label.MaxWidth = double.PositiveInfinity;
        label.Sized("PageSize");
    }
}
