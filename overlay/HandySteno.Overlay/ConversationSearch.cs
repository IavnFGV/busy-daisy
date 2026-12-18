namespace HandySteno.Overlay;

internal readonly record struct SearchHit(int Row, int Offset, int Length);

internal static class ConversationSearch
{
    private static string Fold(string text) => text.ToUpperInvariant().Replace('Ё', 'Е');

    internal static IReadOnlyList<SearchHit> Find(IEnumerable<string> rows, string query)
    {
        var hits = new List<SearchHit>();
        if (string.IsNullOrWhiteSpace(query)) return hits;
        var needle = Fold(query);
        var row = 0;
        foreach (var text in rows)
        {
            var folded = Fold(text);
            var from = 0;
            while (folded.IndexOf(needle, from, StringComparison.Ordinal) is var at && at >= 0)
            {
                hits.Add(new(row, at, query.Length));
                from = at + query.Length;
            }
            row++;
        }
        return hits;
    }

    internal static int Move(int current, int count, int direction) => count == 0 ? -1
        : current < 0 ? direction < 0 ? count - 1 : 0
        : ((current + direction) % count + count) % count;
}
