namespace HandySteno.Overlay;

internal sealed class ProjectSelection
{
    private readonly HashSet<string> selected = [];
    private string? anchor;
    public IReadOnlyCollection<string> Ids => selected;
    public void Clear() { selected.Clear(); anchor = null; }
    public void Set(IEnumerable<string> ids)
    {
        Clear();
        selected.UnionWith(ids);
    }
    public void Retain(IEnumerable<string> ids)
    {
        selected.IntersectWith(ids);
        if (anchor != null && !selected.Contains(anchor)) anchor = null;
    }
    public void Choose(string id, IReadOnlyList<string> order, bool range)
    {
        if (!order.Contains(id)) return;
        if (range && anchor != null && order.Contains(anchor))
        {
            var start = order.ToList().IndexOf(anchor);
            var end = order.ToList().IndexOf(id);
            selected.Clear();
            foreach (var item in order.Skip(Math.Min(start, end)).Take(Math.Abs(end - start) + 1)) selected.Add(item);
        }
        else
        {
            if (!selected.Add(id)) selected.Remove(id);
            anchor = id;
        }
    }
}
