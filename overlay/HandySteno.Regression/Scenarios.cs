using System.Windows.Automation;

namespace HandySteno.Regression;

internal static class Scenarios
{
    public static readonly Dictionary<string, Action<Setup, List<Stage>>> All = new()
    {
        ["dump"] = Dump,
    };

    public static int Run(Action<Setup, List<Stage>> play, Setup setup)
    {
        var stages = new List<Stage>();
        try { play(setup, stages); }
        catch (Exception error) when (stages.Count > 0) { stages[^1].Check(false, "Сценарий прошёл до конца", error.Message); }
        finally { foreach (var stage in stages) stage.Dispose(); }
        return stages.All(stage => stage.Checks.All(check => check.Passed)) ? 0 : 1;
    }

    private static Stage Records(Setup setup, List<Stage> stages, bool animation = true)
    {
        var stage = new Stage(setup, "--demo --recordings", new { Hotkey = "Ctrl+Alt+Shift+F11", Animation = animation });
        stages.Add(stage);
        return stage;
    }

    private static nint List(Stage stage)
    {
        var window = stage.Window(title => title.StartsWith("Записи"));
        stage.Resize(window, stage.Setup.Width, stage.Setup.Height);
        Stage.Until(() => Stage.Find(window, ControlType.Button, name => name.StartsWith("Лекция 3. Как")) != null);
        return window;
    }

    /// <summary>Everything the program says about itself: to write a scenario from.</summary>
    private static void Dump(Setup setup, List<Stage> stages)
    {
        var stage = Records(setup, stages);
        var window = List(stage);
        void Say(string what, nint from)
        {
            Console.WriteLine($"== {what}: " + string.Join(" | ", stage.Windows().Select(w => $"{w.Title} {w.Width}x{w.Height}")));
            foreach (var type in new[] { ControlType.Button, ControlType.Text, ControlType.MenuItem })
                Console.WriteLine($"{type.ProgrammaticName}: " + string.Join(" | ", Stage.Names(from, type)));
        }
        Say("Список", window);
        var row = Stage.Button(window, name => name.StartsWith("Лекция 3. Как"), "Лекция");
        row.SetFocus();
        stage.Check(true, "Фокус на строке", Stage.Tree(window).Current.HasKeyboardFocus + " " + row.Current.HasKeyboardFocus, window);
        Stage.Key(window, Stage.Apps);
        var menu = stage.Menu(window);
        Console.WriteLine("Меню: " + string.Join(" | ", Stage.Items(menu)));
        if (menu != 0) { stage.Check(true, "Меню", null, menu); Stage.Key(menu, Stage.Escape); }
        Console.WriteLine("Esc закрыл: " + Stage.Until(() => !stage.Windows().Any(w => w.Handle == menu)));
        stage.Film("open", window, camera =>
        {
            camera.Mark("open");
            Stage.Press(row);
            Thread.Sleep(3500);
        });
        Say("Запись", window);
        stage.Check(true, "Запись", null, window);
    }
}
