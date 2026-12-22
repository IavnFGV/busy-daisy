using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>What will become of the chosen rows. Every recording is counted once.</summary>
internal sealed record BulkPlan(IReadOnlyList<SavedCall> Records, IReadOnlyList<SavedCall> Projects, IReadOnlyList<SavedCall> KeptProjects,
    IReadOnlyList<SavedCall> Owners, IReadOnlyList<(SavedCall Call, string Reason)> Skipped, bool Keep)
{
    public bool Nothing => Records.Count == 0 && Projects.Count == 0;
}

/// <summary>Deleting several rows without the window: what is chosen, what is busy and how it is said.</summary>
internal static class BulkDelete
{
    private const int Named = 5;

    /// <summary>Why this recording cannot go now, or null.</summary>
    public static string? Reason(SavedCall call, string? liveId, bool working, bool separate) =>
        call.Id == liveId ? "звонок ещё идёт" : separate ? "открыта в своём окне" : working ? "файл распознаётся или ждёт очереди" : null;

    /// <summary>A recording chosen together with its project belongs to the project, as in the core.</summary>
    public static (IReadOnlyList<SavedCall> Records, IReadOnlyList<SavedCall> Projects) Chosen(IEnumerable<SavedCall> calls, IReadOnlyCollection<string> ids)
    {
        var all = calls.ToList();
        var projects = all.Where(call => call.Sort == Kinds.Project && ids.Contains(call.Id)).ToList();
        var records = all.Except(projects)
            .SelectMany(call => call.Sort == Kinds.Project ? (call.Items ?? []).Select(item => item with { Project = call.Id }) : new[] { call })
            .Where(call => ids.Contains(call.Id)).DistinctBy(call => call.Id).ToList();
        return (records, projects);
    }

    public static BulkPlan Plan(IEnumerable<SavedCall> calls, IReadOnlyCollection<string> ids, bool keep, Func<SavedCall, string?> reason)
    {
        var all = calls.ToList();
        var (records, projects) = Chosen(all, ids);
        var inside = keep ? [] : projects.SelectMany(project => project.Items ?? []).Where(item => !item.Missing);
        var asked = records.Concat(inside).DistinctBy(call => call.Id).Select(call => (Call: call, Reason: reason(call))).ToList();
        var skipped = asked.Where(item => item.Reason != null).Select(item => (item.Call, item.Reason!)).ToList();
        var stay = skipped.Select(item => item.Call.Id).ToHashSet();
        var kept = keep ? [] : projects.Where(project => project.Items?.Any(item => stay.Contains(item.Id)) == true).ToList();
        var going = asked.Where(item => item.Reason == null).Select(item => item.Call).ToList();
        var owners = going.Select(call => call.Project).OfType<string>().ToHashSet();
        return new(going, projects.Except(kept).ToList(), kept,
            all.Where(call => call.Sort == Kinds.Project && owners.Contains(call.Id) && !projects.Contains(call)).ToList(), skipped, keep);
    }

    /// <summary>Several loose recordings can become a project.</summary>
    public static bool CanGather(IEnumerable<SavedCall> calls, IReadOnlyCollection<string> ids)
    {
        var (records, projects) = Chosen(calls, ids);
        return projects.Count == 0 && records.Count >= 2 && records.All(call => call.Project == null);
    }

    public static string Records(int count, bool genitive = false) => $"{count} {MinutesText.Plural(count, genitive ? "записи" : "запись", genitive ? "записей" : "записи", "записей")}";
    private static string Projects(int count) => $"{count} {MinutesText.Plural(count, "проект", "проекта", "проектов")}";

    public static string Count(int records, int projects) =>
        string.Join(" и ", new[] { records > 0 ? Records(records) : "", projects > 0 ? Projects(projects) : "" }.Where(part => part != ""));

    public static string Question(BulkPlan plan) => plan switch
    {
        { Nothing: true } => "Сейчас удалить нельзя",
        { Keep: true, Records.Count: 0 } => $"Удалить {Count(0, plan.Projects.Count)}, а записи оставить?",
        { Keep: true, Projects.Count: > 0 } => $"Удалить {Count(plan.Records.Count, plan.Projects.Count)}? Записи {(plan.Projects.Count == 1 ? "проекта" : "проектов")} останутся",
        _ => $"Удалить {Count(plan.Records.Count, plan.Projects.Count)}?",
    };

    /// <param name="hidden">Chosen rows that this filter does not show.</param>
    public static string Details(BulkPlan plan, int hidden = 0)
    {
        var lines = new List<string>();
        if (plan.Projects.Count > 0) lines.Add($"{(plan.Projects.Count == 1 ? "Проект" : "Проекты")}: {Names(plan.Projects)}.");
        if (plan.Owners.Count > 0) lines.Add($"Записи исчезнут и из {(plan.Owners.Count == 1 ? "проекта" : "проектов")} {Names(plan.Owners)}.");
        if (hidden > 0) lines.Add($"Из выбранного сейчас не видно в списке: {hidden}.");
        if (plan.Skipped.Count > 0)
            lines.Add("Останутся: " + Limited(plan.Skipped.Select(item => $"«{Shelf.Title(item.Call)}» — {item.Reason}"), "; ") + ".");
        if (plan.KeptProjects.Count > 0)
            lines.Add($"Из-за этого {(plan.KeptProjects.Count == 1 ? "останется проект" : "останутся проекты")} {Names(plan.KeptProjects)}.");
        if (plan.Records.Count > 0)
            lines.Add("Записи уйдут в корзину Windows." + (plan.Records.Any(call => call.Imported) ? " Исходные файлы останутся на своих местах." : ""));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>What has gone and what has stayed, by the answer of the core.</summary>
    /// <param name="name">The title of a row by its ID, remembered from before.</param>
    public static string Result(DeletedItems answer, Func<string, string> name)
    {
        var gone = Count(answer.Deleted.Count, answer.Projects.Count);
        return (gone == "" ? "Ничего не удалено." : $"Удалено: {gone}.") + Left("Остались", answer.Skipped, name);
    }

    public static string Returned(RestoredItems answer, Func<string, string> name)
    {
        var back = Count(answer.Restored.Count, answer.Projects.Count);
        return (back == "" ? "Вернуть не удалось." : $"Возвращено: {back}.") + Left("Ещё в корзине", answer.Failed, name);
    }

    private static string Left(string title, IReadOnlyList<ItemError> items, Func<string, string> name) => items.Count == 0 ? ""
        : $" {title}: " + Limited(items.Select(item => $"«{name(item.Id)}» — {Lower(item.Message.TrimEnd('.'))}"), "; ") + ".";

    private static string Lower(string text) => text.Length == 0 ? text : char.ToLower(text[0], CallsText.Russian) + text[1..];

    private static string Names(IEnumerable<SavedCall> projects) => string.Join(", ", projects.Select(project => $"«{Shelf.Title(project)}»"));

    private static string Limited(IEnumerable<string> items, string between)
    {
        var all = items.ToList();
        return string.Join(between, all.Take(Named)) + (all.Count > Named ? $" и ещё {all.Count - Named}" : "");
    }
}
