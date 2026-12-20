using System.Text.Json;
using HandySteno.Client;

namespace HandySteno.Overlay;

internal sealed partial class RecordingsDemo
{
    private readonly Dictionary<string, (string Title, List<string> Calls)> projects = [];

    private void InventProjects()
    {
        for (var i = 1; i <= 3; i++)
            Add($"demo-part-{i}", DateTime.Today.AddHours(8).AddMinutes(i), $"Курс по картам. Часть {i}", Kinds.Audio, 95,
                parts: [[1, .6], [2, .4]]);
        projects["project-demo-lecture"] = ("Курс по картам", ["demo-part-1", "demo-part-2", "demo-part-3"]);
        projects["project-demo-busy"] = ("Заметки к выставке", ["20000000-intervju", gardenDemo ? "demo-project-failed" : "20000000-zametka"]);
    }

    private Dictionary<string, object?> ProjectRow(string id)
    {
        var project = projects[id];
        var items = new List<Dictionary<string, object?>>();
        var parts = new List<object>();
        double start = 0;
        foreach (var call in project.Calls.Select(Find))
        {
            var duration = Convert.ToDouble(call["length_s"]);
            if (duration == 0 && call["file"] is Dictionary<string, object?> file) duration = Convert.ToDouble(file["duration_s"]);
            var item = new Dictionary<string, object?>(call)
            {
                ["project"] = id, ["index"] = items.Count, ["start_s"] = start, ["end_s"] = start + duration,
                ["duration_s"] = duration, ["missing"] = false, ["folder"] = System.IO.Path.Combine(Recordings, (string)call["id"]!),
            };
            parts.Add(new { call = call["id"], index = items.Count, start_s = start, end_s = start + duration,
                missing = false, parts = call["parts"] ?? new double?[][] { [null, 1] } });
            items.Add(item);
            start += duration;
        }
        return new()
        {
            ["id"] = id, ["title"] = project.Title, ["kind"] = Kinds.Project,
            ["started"] = items.Select(item => (string)item["started"]!).OrderDescending().FirstOrDefault() ?? "",
            ["items"] = items, ["parts"] = parts, ["length_s"] = (int)start, ["duration_s"] = start,
            ["bytes"] = items.Count * (1 << 20), ["sound"] = items.Count * (1 << 20), ["minutes"] = false, ["away"] = false,
        };
    }

    private object[] Library() => calls.Where(call => !projects.Values.Any(p => p.Calls.Contains((string)call["id"]!)))
        .Cast<object>().Concat(projects.Keys.Select(ProjectRow)).ToArray();

    private object ProjectSession(string id)
    {
        var row = ProjectRow(id);
        var utterances = new List<object>();
        foreach (var item in (List<Dictionary<string, object?>>)row["items"]!)
        {
            var call = (string)item["id"]!;
            var session = JsonSerializer.SerializeToElement(Session(call));
            foreach (var utterance in session.GetProperty("utterances").EnumerateArray())
                utterances.Add(new { id = $"{call}:{utterance.GetProperty("id")}", call,
                    utterance = utterance.GetProperty("id").GetInt32(), start_s = item["start_s"],
                    track = utterance.GetProperty("track").GetString(), parts = utterance.GetProperty("parts").Clone() });
        }
        return new Dictionary<string, object?>(row)
        {
            ["past"] = true, ["phase"] = "done", ["read_only"] = true, ["folder"] = null,
            ["elapsed_s"] = row["duration_s"], ["utterances"] = utterances,
            ["loudness"] = Enumerable.Range(0, 1000).Select(i => .25 + .6 * Math.Abs(Math.Sin(i * .173) * Math.Cos(i * .061))).ToArray(),
            ["speakers"] = new[] { new { id = 1, name = "Ведущий", count = 8 }, new { id = 2, name = "Собеседник 2", count = 4 } },
            ["minutes"] = null, ["minutes_items"] = Array.Empty<object>(),
        };
    }

    private bool ProjectCommand(string command, JsonElement args, int request, Action<object> say)
    {
        if (command is not ("open_project" or "create_project" or "rename_project" or "add_to_project" or "remove_from_project"
            or "move_in_project" or "dissolve_project" or "delete_project_with_calls")) return false;
        var id = command == "create_project" ? "project-" + Guid.NewGuid().ToString("N") : args.GetProperty("project").GetString()!;
        if (command == "open_project") say(new { type = "session_started", session = ProjectSession(id) });
        else
        {
            if (command == "create_project")
                projects[id] = (args.TryGetProperty("title", out var name) && name.GetString() is { } title ? title : "Новый проект", args.GetProperty("calls").EnumerateArray().Select(c => c.GetString()!).ToList());
            else if (command == "rename_project") projects[id] = (args.GetProperty("title").GetString()!, projects[id].Calls);
            else if (command == "add_to_project") projects[id].Calls.AddRange(args.GetProperty("calls").EnumerateArray().Select(c => c.GetString()!));
            else if (command == "remove_from_project") projects[id].Calls.Remove(args.GetProperty("call").GetString()!);
            else if (command == "move_in_project")
            {
                var call = args.GetProperty("call").GetString()!;
                projects[id].Calls.Remove(call); projects[id].Calls.Insert(args.GetProperty("index").GetInt32(), call);
            }
            else
            {
                if (command == "delete_project_with_calls") calls.RemoveAll(c => projects[id].Calls.Contains((string)c["id"]!));
                projects.Remove(id);
            }
            say(new { type = "calls", calls = Library() });
            if (client.Id == id)
            {
                if (projects.ContainsKey(id)) say(new { type = "session_started", session = ProjectSession(id) });
                else say(new { type = "session_closed" });
            }
        }
        say(new { type = "reply", id = request, ok = true, changed = true, project = id });
        return true;
    }
}
