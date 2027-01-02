using System.Collections.Specialized;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using BusyGarden.Motion;
using BusyGarden.Wpf;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>The check of a phrase by the second model (#275): grey letters, the bed beside the name and the doubtful words.</summary>
public partial class FeedView
{
    private readonly Dictionary<(string? Call, int Utterance, int Offset), PhraseBed> beds = [];
    private readonly HashSet<BedView> bedViews = [];
    // The words that are not all dark yet.
    private readonly HashSet<TextBlock> growing = [];
    private readonly DraftBed systemGrass = new(), micGrass = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private RayTicker? bedTicker;

    internal double Now => clock.Elapsed.TotalSeconds;
    internal PhraseBed? BedOf(FeedRow row) => beds.GetValueOrDefault(PlaceOf(row));
    private static (string?, int, int) PlaceOf(FeedRow row) => (row.Call, row.Utterance, row.Part.Offset);
    private static bool Animated => RayMotion.Current.Allows(RayRole.Morph);

    private void WatchBeds()
    {
        (SystemGrass.Owner, SystemGrass.Draft) = (this, systemGrass);
        (MicGrass.Owner, MicGrass.Draft) = (this, micGrass);
        bedTicker = new RayTicker(() => CompositionTarget.Rendering += BedFrame, () => CompositionTarget.Rendering -= BedFrame);
        client.Feed.CollectionChanged += FeedChanged;
        Unloaded += (_, _) => bedTicker.Want(false);
        Loaded += (_, _) => WantFrames();
    }

    private void FeedChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset) beds.Clear();
        foreach (var row in e.NewItems?.OfType<FeedRow>() ?? []) Observe(row);
        WantFrames();
    }

    private void Observe(FeedRow row)
    {
        var bed = BedOf(row);
        bed?.Forget(Now);
        if (row.Part.Checking)
        {
            if (bed == null) beds[PlaceOf(row)] = new(Animated ? Now : double.NegativeInfinity, row.Part.Text);
            else bed.Text = row.Part.Text;
        }
        else if (row.Part.Unchecked) beds.Remove(PlaceOf(row)); // Nobody mows here: a mown bed would say that the phrase is checked.
        else if (bed is { RunAt: null })
        {
            // One gardener: he drops the phrase he is late with.
            if (PhraseBed.Count(row.Part.Text) >= PhraseBed.LongWords)
                foreach (var other in beds.Values) other.Finish(Now);
            bed.Start(Now, Animated);
        }
    }

    private void DrawGrass()
    {
        systemGrass.Hear(client.ChecksWords ? client.SystemDraft : "", Now);
        micGrass.Hear(client.ChecksWords ? client.MicDraft : "", Now);
        Show(SystemGrass, client.ChecksWords && client.SystemDraft != "");
        Show(MicGrass, client.ChecksWords && client.MicDraft != "");
        SystemGrass.InvalidateVisual();
        MicGrass.InvalidateVisual();
        WantFrames();
    }

    private void WantFrames()
    {
        var now = Now;
        bedTicker?.Want(IsLoaded && (systemGrass.Moving(now) || micGrass.Moving(now) || beds.Values.Any(bed => bed.Moving(now)) ||
            growing.Any(words => words.DataContext is FeedRow row && BedOf(row)?.RunAt != null)));
    }

    private void BedFrame(object? sender, EventArgs e)
    {
        foreach (var words in growing.ToArray()) PaintWords(words);
        foreach (var view in bedViews) view.InvalidateVisual();
        SystemGrass.InvalidateVisual();
        MicGrass.InvalidateVisual();
        WantFrames();
    }

    private void BedLoaded(object sender, RoutedEventArgs e)
    {
        var view = (BedView)sender;
        if (!bedViews.Add(view)) return;
        view.Owner = this;
        view.Lit += LightWord;
        view.Chosen += ChooseDaisy;
        view.InvalidateVisual();
    }

    private void BedUnloaded(object sender, RoutedEventArgs e)
    {
        var view = (BedView)sender;
        if (!bedViews.Remove(view)) return;
        view.Lit -= LightWord;
        view.Chosen -= ChooseDaisy;
    }

    private void WordsUnloaded(object sender, RoutedEventArgs e) => growing.Remove((TextBlock)sender);

    /// <summary>Grey words, darker and darker behind the gardener. False when they are all dark already.</summary>
    private bool PaintGrowing(TextBlock words, FeedRow row)
    {
        growing.Remove(words);
        if (BedOf(row) is not { } bed || bed.Read(Now)) return false;
        growing.Add(words);
        var now = Now;
        Color grey = ((SolidColorBrush)FindResource("Muted")).Color, ink = ((SolidColorBrush)FindResource("Ink")).Color;
        var said = row.Part.Text.Split(' ');
        var before = bed.Text.Split(' ');
        for (var i = 0; i < said.Length; i++)
        {
            var dark = (float)bed.Dark(i, said.Length, now);
            // Words the second model gave come behind the gardener too, if they stand one for one.
            var word = dark == 0 && before.Length == said.Length ? before[i] : said[i];
            var brush = new SolidColorBrush(grey + (ink - grey) * dark) { Opacity = .85 + .15 * dark };
            brush.Freeze();
            words.Inlines.Add(new Run(i == said.Length - 1 ? word : word + " ") { Foreground = brush });
        }
        return true;
    }

    // Doubtful words

    private bool CanSettle => !client.ReadOnly && !client.Project && client.File is null or { State: "done" };

    private Hyperlink DoubtLink(FeedRow row, Doubt doubt, string text)
    {
        var link = new Hyperlink(new Run(text)) { Tag = doubt, ToolTip = Speech.Text("feed.second-model-heard", doubt.Text) };
        var pen = new Pen((Brush)FindResource("Accent"), 1.6);
        link.TextDecorations = [new TextDecoration(TextDecorationLocation.Underline, pen, 2, TextDecorationUnit.Pixel, TextDecorationUnit.Pixel)];
        link.SetResourceReference(TextElement.ForegroundProperty, "Ink");
        link.Click += (_, _) => OpenDoubt((FrameworkElement)link.Parent, row, doubt, keyboard: !link.IsMouseOver);
        return link;
    }

    private TextBlock? WordsOf(BedView view) =>
        FeedList.ItemContainerGenerator.ContainerFromItem(view.DataContext) is ContentPresenter place
            ? FeedList.ItemTemplate.FindName("Words", place) as TextBlock : null;

    private void LightWord(BedView view, Doubt? doubt)
    {
        foreach (var link in WordsOf(view)?.Inlines.OfType<Hyperlink>().Where(link => link.Tag is Doubt) ?? [])
            if (link.Tag.Equals(doubt)) link.SetResourceReference(TextElement.BackgroundProperty, "Tint");
            else link.ClearValue(TextElement.BackgroundProperty);
    }

    private void ChooseDaisy(BedView view, Doubt doubt) => OpenDoubt(view, (FeedRow)view.DataContext, doubt, keyboard: false);

    private void OpenDoubt(FrameworkElement target, FeedRow row, Doubt doubt, bool keyboard)
    {
        if (CanSettle) DoubtMenu(target, row, doubt, keyboard).IsOpen = true;
    }

    internal ContextMenu DoubtMenu(FrameworkElement target, FeedRow row, Doubt doubt, bool keyboard)
    {
        var menu = ContextMenus.Create(target, keyboard);
        void Add(string text, string? note, Action act)
        {
            // An underscore in the words is not a shortcut.
            var item = new MenuItem { Header = new TextBlock { Text = text.Trim('.', ',', '!', '?', ':', ';') }, InputGestureText = note ?? "" };
            item.Click += (_, _) => Dispatcher.BeginInvoke(act);
            menu.Items.Add(item);
        }
        Add(row.Part.Text.Substring(doubt.At, doubt.Length), Speech.Text("feed.as-now"), () => Settle(row, doubt, false));
        Add(doubt.Text, Speech.Text("feed.second-model"), () => Settle(row, doubt, true));
        // Free words wait for the end of the call, as everywhere (#35).
        if (CanFix) Add(Speech.Text("feed.write-your-own"), null, () => OpenFix(row));
        if (Playable && doubt.Start is { } start) Add(Speech.Text("feed.listen-to-the-word"), null, () =>
        {
            listening.Go(row.StartS + Math.Max(0, start - 1));
            if (!listening.Playing) listening.Play();
        });
        return menu;
    }

    private void Settle(FeedRow row, Doubt doubt, bool other) => run(async () =>
    {
        var place = PhraseBed.Place(doubt, row.Part.Text);
        if (!beds.TryGetValue(PlaceOf(row), out var bed)) beds[PlaceOf(row)] = bed = PhraseBed.Settled(row.Part.Text);
        if (Animated) bed.Pick(place, Now);
        WantFrames();
        var changed = false;
        try { changed = await client.SettleAsync(row, doubt, other); }
        finally
        {
            if (!changed) bed.Unpick(place);
        }
    });
}
