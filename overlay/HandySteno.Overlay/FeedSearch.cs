using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using HandySteno.Client;

namespace HandySteno.Overlay;

public partial class FeedView
{
    private string searchQuery = "";
    private IReadOnlyList<SearchHit> searchHits = [];
    private int searchIndex = -1;
    internal event Action<int, int>? SearchChanged;

    internal void Search(string query)
    {
        searchQuery = query;
        searchIndex = -1;
        RefreshSearch(force: true);
        if (searchHits.Count > 0) SelectSearch(0);
    }

    internal void NextSearch(int direction) => SelectSearch(ConversationSearch.Move(searchIndex, searchHits.Count, direction));

    internal void JumpToSearch()
    {
        if (searchIndex < 0 || searchIndex >= searchHits.Count) return;
        var hit = searchHits[searchIndex];
        if (hit.Row >= client.Feed.Count) return;
        SelectSearch(searchIndex);
        listening.Go(client.Feed[hit.Row].Start);
    }

    private void RefreshSearch(bool force = false)
    {
        if (client == null) return;
        var hits = ConversationSearch.Find(client.Feed.Select(row => row.Part.Text), searchQuery);
        if (!force && hits.SequenceEqual(searchHits)) return;
        searchHits = hits;
        searchIndex = hits.Count == 0 ? -1 : Math.Clamp(searchIndex, 0, hits.Count - 1);
        PaintSearch();
        SearchChanged?.Invoke(searchIndex, hits.Count);
    }

    private void SelectSearch(int index)
    {
        searchIndex = index;
        PaintSearch();
        SearchChanged?.Invoke(index, searchHits.Count);
        if (index < 0) return;
        (follow, trail, reading) = (false, false, null);
        Dispatcher.BeginInvoke(() =>
        {
            if (searchIndex < 0 || searchIndex >= searchHits.Count) return;
            var hit = searchHits[searchIndex];
            if (GoTo(hit.Row) is not { } place || FeedList.ItemTemplate.FindName("Words", place) is not TextBlock words) return;
            words.UpdateLayout();
            var link = words.Inlines.OfType<Hyperlink>().FirstOrDefault(x => x.Tag is SearchHit h && h == hit);
            if (link != null)
            {
                var rect = link.ContentStart.GetCharacterRect(LogicalDirection.Forward);
                if (!rect.IsEmpty) words.BringIntoView(rect);
            }
        }, DispatcherPriority.Loaded);
    }

    private void SearchWordsLoaded(object sender, RoutedEventArgs e) => PaintWords((TextBlock)sender);
    private void SearchWordsChanged(object sender, DependencyPropertyChangedEventArgs e) => PaintWords((TextBlock)sender);

    private void PaintSearch()
    {
        void Visit(DependencyObject parent)
        {
            if (parent is TextBlock { Name: "Words" } words) PaintWords(words);
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) Visit(VisualTreeHelper.GetChild(parent, i));
        }
        Visit(FeedList);
    }

    private void PaintWords(TextBlock words)
    {
        if (words.DataContext is not FeedRow row || client == null) return;
        words.Inlines.Clear();
        if (PaintGrowing(words, row)) return;
        var text = row.Part.Text;
        var rowIndex = client.Feed.IndexOf(row);
        var hits = searchHits.Where(hit => hit.Row == rowIndex && hit.Offset + hit.Length <= text.Length).ToList();
        var doubts = (row.Part.Doubts ?? []).Where(doubt => doubt.At + doubt.Length <= text.Length).ToList();
        // What is searched for is marked over a doubtful word.
        var marks = hits.Select(hit => (From: hit.Offset, To: hit.Offset + hit.Length, Make: (Func<string, Inline>)(part => HitLink(row, hit, part))))
            .Concat(doubts.Where(doubt => !hits.Any(hit => hit.Offset < doubt.At + doubt.Length && doubt.At < hit.Offset + hit.Length))
                .Select(doubt => (From: doubt.At, To: doubt.At + doubt.Length, Make: (Func<string, Inline>)(part => DoubtLink(row, doubt, part)))))
            .OrderBy(mark => mark.From);
        var from = 0;
        foreach (var mark in marks)
        {
            words.Inlines.Add(new Run(text[from..mark.From]));
            words.Inlines.Add(mark.Make(text[mark.From..mark.To]));
            from = mark.To;
        }
        words.Inlines.Add(new Run(text[from..]));
    }

    private Hyperlink HitLink(FeedRow row, SearchHit hit, string text)
    {
        var link = new Hyperlink(new Run(text)) { Tag = hit, TextDecorations = null };
        var active = searchIndex >= 0 && searchHits[searchIndex] == hit;
        link.SetResourceReference(TextElement.BackgroundProperty, active ? "SearchCurrent" : "SearchMatch");
        link.SetResourceReference(TextElement.ForegroundProperty, "Ink");
        link.ToolTip = Speech.Text("feed.go-to-this-place");
        link.Click += (_, _) =>
        {
            SelectSearch(searchHits.ToList().IndexOf(hit));
            listening.Go(row.Start);
        };
        return link;
    }
}
