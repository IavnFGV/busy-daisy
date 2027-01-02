using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BusyGarden.Support;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>
/// The list of recordings and the opening of files without the core: handy-steno.cmd --demo --recordings.
/// Recordings, frames, words and sound are invented and written to a temporary folder.
/// With --shots folder it goes through the list, several files, the opening and the flight into the player, saves pictures there and closes.
/// </summary>
internal sealed partial class RecordingsDemo
{
    private static readonly (string At, int? Speaker, string Text)[] Lines =
    [
        ("0:06", 1, "Проложим маршрут. Не по прямой, а так, чтобы линии пересекались пореже."),
        ("0:14", 2, "Как понять, сколько займёт подъём?"),
        ("0:22", 1, "Час на четыре километра и ещё час на каждые шестьсот метров набора."),
        ("0:31", 0, "А если тропа размыта после дождя?"),
        ("0:40", 1, "Тогда закладываем запас. Лучше вернуться засветло, чем спешить."),
        ("0:49", null, ""),
        ("0:55", 2, "Посмотрите на левую сторону карты, там всё подписано."),
    ];

    private readonly string? shots;
    private readonly string root = Path.Combine(Path.GetTempPath(), "handy-steno-recordings-demo");
    private readonly StringBuilder log = new();
    private readonly List<Dictionary<string, object?>> calls = [];
    private readonly Dictionary<string, Dictionary<string, object?>> jobs = [];
    private DemoCore core = null!;
    private CallClient client = null!;
    private MinutesWindow window = null!;
    private Listening listening = null!;
    private bool empty;
    private bool gardenDemo;

    public RecordingsDemo(string? shots) => this.shots = shots;

    private string Recordings => Path.Combine(root, "recordings");

    internal (CallClient Client, ICoreChannel Channel) PrepareCore()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        Directory.CreateDirectory(Recordings);
        Invent();
        InventProjects();
        core = new DemoCore(this);
        client = new CallClient(core);
        core.Say(new
        {
            type = "snapshot",
            state = new
            {
                processing = "local", devices = new { mic = new[] { new { id = "demo-mic", name = "Демо-микрофон" } }, system = new[] { new { id = "demo-system", name = "Демо-звук" } } }, notices = Array.Empty<object>(),
                recordings = new { folder = Recordings, @default = true, cloud = false, sound_days = (int?)(careCheck ? 30 : null), damaged = settingsDamaged },
                sound_waiting = Waiting(),
                minutes_models = new object[]
                {
                    new { id = "ollama", name = "Ollama", place = "local", address = "http://localhost:11434", model = "demo", key = (string?)null },
                    new { id = "gemini", name = "Gemini", place = "cloud", address = "demo.invalid", model = "demo", key = "saved" },
                    new { id = "claude", name = "Claude", place = "cloud", address = "demo.invalid", model = "demo", key = "none" },
                },
                session = (object?)null, file_job = (object?)null, file_jobs = Jobs(),
            },
        });
        return (client, core);
    }

    public async void Start()
    {
        bool gardenCheck = Environment.GetCommandLineArgs().Contains("--garden-stream-check");
        gardenDemo = shots == null || gardenCheck;
        PrepareCore();
        _ = client.RunAsync();
        listening = new Listening(client, () => false);
        var files = new FileDesk(client, () => null);
        while (!client.Connected) await Task.Delay(30);
        // The header as in the program: the buttons are there, they only do nothing here.
        window = new MinutesWindow(client, listening, files, _ => { }, () => false)
            { Width = 1180, Height = 780, PrepareCall = () => { }, SettingsOpening = _ => { } };
        window.Open(calls: true);
        if (gardenDemo) GardenDemoPlayback.Start();
        if (shots == null) return;
        try
        {
            if (gardenCheck) await CheckGardenStream();
            else if (Environment.GetCommandLineArgs().Contains("--bulk-delete-check")) await CheckBulkDelete();
            else if (Environment.GetCommandLineArgs().Contains("--minutes-queue-check")) await CheckMinutesQueue();
            else if (Environment.GetCommandLineArgs().Contains("--speakers-check")) await CheckSpeakers();
            else if (Environment.GetCommandLineArgs().Contains("--new-file-check")) await CheckNewFile();
            else if (Environment.GetCommandLineArgs().Contains("--text-check")) await CheckText();
            else if (Environment.GetCommandLineArgs().Contains("--overview-check")) await CheckOverview();
            else if (careCheck) await CheckCare();
            else await Shoot();
        }
        catch (Exception error) { log.AppendLine("Сбой: " + error); Environment.ExitCode = 1; }
        await File.WriteAllTextAsync(Path.Combine(shots, "recordings.txt"), log.ToString());
        window.CloseForGood();
        Application.Current.Shutdown(Environment.ExitCode);
    }

    private async Task CheckGardenStream()
    {
        Directory.CreateDirectory(shots!);
        RayMotion.Current.System = false;
        async Task Open(string id)
        {
            window.Open(calls: true);
            await Task.Delay(150);
            window.CallsPage.OpenRow(id);
            for (int i = 0; i < 100 && (client.Id != id || !window.Player.IsVisible); i++) await Task.Delay(30);
            CheckReading(client.Id == id && window.Player.IsVisible, $"Открыта запись {id}");
        }
        async Task Status(string expected)
        {
            for (int i = 0; i < 500 && window.Player.Garden.Status != expected; i++) await Task.Delay(30);
            CheckReading(window.Player.Garden.Status == expected, expected == "" ? "Работа продолжилась" : expected);
        }
        await Open("20000000-staroe");
        CheckReading(Enumerable.Range(1, 9).Any(place => window.Player.Garden.Status == Motion.GardenScene.QueueMessage(place)), "Виден номер в очереди");
        await Status(Speech.Text("garden.the-file"));
        await Open(GardenDemoStream.Busy);
        await Status(Speech.Text("garden.waiting-a-call-is-going"));
        await Status("");
        await Open(GardenDemoStream.Silence);
        await Status(Motion.GardenScene.SpeechMessage("silence")!);
        await Open("20000000-zametka");
        await Status(Speech.Text("garden.could-not-measure-the-loudness"));
        foreach (var id in new[] { "20000000-lekcia", "20000000-planerka" })
        {
            await Open(id);
            CheckReading(!window.Player.Garden.Waiting && window.Player.Garden.Status == "", $"Готовая грядка {id}");
        }
    }

    private async Task Shoot()
    {
        Directory.CreateDirectory(shots!);
        var theme = Environment.GetEnvironmentVariable("HANDY_STENO_THEME") is { Length: > 0 } named ? named
            : ((App)Application.Current).Dark ? "dark" : "light";
        var shot = (string name) => Save($"{name}-{theme}.png");
        await Task.Delay(1500);
        shot("list");
        // The sign in the header under the mouse: each variant in the middle of its life, and the falling petal.
        var (user, windowsMotion) = (RayMotion.Current.User, RayMotion.Current.System);
        RayMotion.Current.User = true;
        RayMotion.Current.System = true;
        window.SignHoverDemo(true);
        foreach (var name in new[] { "flower", "bud", "wave", "wind" })
        {
            await Task.Delay(1200);
            shot($"sign-{name}");
            await Task.Delay(1200);
        }
        window.SignHoverDemo(false);
        await Task.Delay(700);
        (RayMotion.Current.User, RayMotion.Current.System) = (user, windowsMotion);
        window.CallsPage.LightRowDemo("20000000-lekcia", true);
        await Task.Delay(100);
        shot("row-hover");
        window.CallsPage.LightRowDemo("20000000-lekcia", false);
        var rowMenu = window.CallsPage.OpenRowMenuDemo("20000000-lekcia")
            ?? throw new InvalidOperationException("Не открылось меню записи.");
        await Task.Delay(250);
        var anchor = rowMenu.PlacementTarget.PointToScreen(rowMenu.PlacementRectangle.TopLeft);
        var corner = rowMenu.PointToScreen(new Point(8, 8));
        CheckReading((corner - anchor).Length <= 2, "Меню записи открывается справа и вниз от указателя");
        DemoSnapshot.Save(window, Path.Combine(shots!, $"row-menu-{theme}.png"), rowMenu);
        rowMenu.IsOpen = false;
        await window.CallsPage.OpenSeparateDemo("20000000-lekcia");
        window.Restore();
        shot("list-separate");
        await window.CallsPage.OpenSeparateDemo("20000000-lekcia");
        var separate = Application.Current.Windows.OfType<MinutesWindow>().Single(item => item != window);
        Save("record-separate-" + theme + ".png", separate);
        separate.Close();
        for (var i = 0; i < 80 && Application.Current.Windows.OfType<MinutesWindow>().Count() > 1; i++) await Task.Delay(100);
        CheckReading(Application.Current.Windows.OfType<MinutesWindow>().Count() == 1, "Отдельное окно закрыто, дубликатов нет");

        window.CallsPage.OpenRow("20000000-planerka");
        await Task.Delay(350);
        CheckReading(!window.Flight.Unrolling, "Без громкости разворота нет");
        await FinishPlayerFlight();
        CheckReading(client.Id == "20000000-planerka" && window.Player.IsVisible && window.Player.Garden.Waiting, "Ромашка ждёт громкость");
        shot("record-garden-waiting");
        window.Open(calls: true);
        await Task.Delay(350);
        var animations = RayMotion.Current.System;
        RayMotion.Current.System = false;
        try
        {
            await window.CallsPage.OpenSeparateDemo("20000000-stend");
            await window.CallsPage.OpenSeparateDemo("20000000-planerka");
            CheckReading(Application.Current.Windows.OfType<MinutesWindow>().Count() == 3, "Две записи открылись без анимации");
            foreach (var reader in Application.Current.Windows.OfType<MinutesWindow>().Where(item => item != window).ToArray()) reader.Close();
            await Task.Delay(150);
            CheckReading(Application.Current.Windows.OfType<MinutesWindow>().Count() == 1, "Записи закрылись без анимации");
        }
        finally { RayMotion.Current.System = animations; }
        await window.CallsPage.DeleteDemoRow("20000000-planerka");
        CheckReading(client.Calls!.All(call => call.Id != "20000000-planerka") && window.CallsPage.DeletedNote.IsVisible, "Удалённая запись исчезла из списка");
        await Task.Delay(150);
        shot("list-deleted");
        await window.CallsPage.RestoreDeleted();
        CheckReading(client.Calls!.Any(call => call.Id == "20000000-planerka") && !window.CallsPage.DeletedNote.IsVisible, "Запись вернулась после отмены");
        await Task.Delay(150);
        window.CallsPage.ExpandProject("project-demo-lecture");
        await Task.Delay(150);
        shot("project-list");
        window.CallsPage.OpenRow("project-demo-lecture");
        await Task.Delay(900);
        await FinishPlayerFlight();
        shot("project-open");
        window.FindConversation("карт");
        await Task.Delay(350);
        shot("project-search");
        await CheckReadingSearch();
        listening.Go(94.8);
        listening.Play();
        await Task.Delay(1300);
        listening.Pause();
        log.AppendLine($"После конца первой записи: {ProjectTimeline.At(client.Items, listening.Position)?.Id}, общее время {listening.Position:0.00}; ожидается demo-part-2, больше 95");
        listening.Go(95.2);
        await client.MoveInProjectAsync("project-demo-lecture", "demo-part-2", 0);
        await Task.Delay(250);
        log.AppendLine($"После перестановки: {ProjectTimeline.At(client.Items, listening.Position)?.Id}, местное время {listening.Position:0.00}; ожидается demo-part-2, 0,20");
        window.ShowProjectOrder();
        await Task.Delay(300);
        shot("project-order");
        window.CloseProjectOrder();
        await client.MoveInProjectAsync("project-demo-lecture", "demo-part-2", 1);
        var testProject = await client.CreateProjectAsync(["20000000-stend", "20000000-planerka"]);
        await client.RenameProjectAsync(testProject, "Демонстрационный проект");
        await client.AddToProjectAsync(testProject, ["20000000-zvuk"]);
        await client.RemoveFromProjectAsync(testProject, "20000000-zvuk");
        await client.DissolveProjectAsync(testProject);
        log.AppendLine("Создание, название, добавление, исключение и разбор проекта: выполнены.");
        window.Width = 720;
        await Task.Delay(300);
        shot("project-narrow");
        window.Width = 1180;
        window.Open(calls: true);

        window.CallsPage.Filter(ShelfFilter.Video);
        await Task.Delay(700);
        shot("list-video");
        window.CallsPage.Filter(ShelfFilter.All);

        // Several files at once: one does not fit.
        var dropped = new[] { "Выставка, осмотр площадки.mp4", "Выставка, голосовая заметка.m4a", "Выставка, вопросы.mp3" }
            .Select(name => Path.Combine(root, name)).ToArray();
        window.Import(new(dropped, ["Смета.xlsx"], Folder: "Выставка", Skipped: 2));
        await Task.Delay(1500);
        shot("list-many");
        Note("Несколько файлов");
        window.CallsPage.Filter(ShelfFilter.Working);
        await Task.Delay(400);
        shot("list-working");
        window.CallsPage.Filter(ShelfFilter.All);
        await Task.Delay(200);
        // Rows of the queue under the mouse: one waits, one is being recognised.
        foreach (var (row, name) in new[] { (window.CallsPage.FirstWaitingDemo(), "queue-hover-waiting"), ("20000000-vitrina", "queue-hover-running") })
        {
            window.CallsPage.LightRowDemo(row, true);
            await Task.Delay(150);
            shot(name);
            window.CallsPage.LightRowDemo(row, false);
        }

        // A file still being recognised opens with the big sign.
        window.CallsPage.OpenRow("20000000-vitrina");
        await Task.Delay(1200);
        shot("open");
        Note("Открыт распознаваемый файл");

        window.Intake.ReadReady();
        await Task.Delay(600);
        shot("open-reading");
        Note("Готовое, только для чтения");

        // It becomes ready: the ring gathers and flies into the player.
        window.ShowProgressPage(); // The page of progress comes back for the end.
        await Task.Delay(300);
        Finish("20000000-vitrina");
        await Task.Delay(300);
        shot("open-ready");
        await Task.Delay(1000);
        shot("open-flight");
        await Task.Delay(1200);
        await FinishPlayerFlight();
        shot("record");
        Note("Распознано и открыто");
        window.FindConversation("подъем");
        await Task.Delay(350);
        shot("record-search");
        window.Width = 720;
        await Task.Delay(350);
        shot("record-search-narrow");
        CheckReading(window.Talk.IsVisible && !window.ProtocolHost.IsVisible && !window.PaneTabs.IsVisible, "Без протокола разговор занимает всю ширину");
        shot("record-narrow");
        window.Width = 1180;
        window.Open(calls: true);
        await Task.Delay(350);
        window.CallsPage.OpenRow("20000000-zvuk");
        await Task.Delay(1500);
        await FinishPlayerFlight();
        CheckPlayerKeys();
        await Task.Delay(200);
        shot("record-player");
        // The end of the unroll must look like the scale it turns into.
        foreach (var (at, part) in new[] { (.45, "middle"), (.89, "landing"), (.999, "end") })
        {
            window.HoldUnroll(at);
            await Task.Delay(120);
            shot("record-unroll-" + part);
        }
        window.HoldUnroll(null);
        window.Player.SpeakersCheck.IsChecked = false;
        CheckReading(!window.Player.Garden.ShowSpeakers, "Галочка скрывает знаки");
        window.Player.SpeakersCheck.IsChecked = true;
        CheckReading(window.Player.Garden.ShowSpeakers, "Галочка возвращает знаки");

        // From the list straight into the player.
        foreach (var turn in new[] { 1, 2 })
        {
            window.Open(calls: true);
            await Task.Delay(700);
            window.CallsPage.OpenRow("20000000-lekcia");
            await Task.Delay(420);
            shot($"list-flight-{turn}");
            await Task.Delay(1400);
            await FinishPlayerFlight();
            Note($"Из списка в плеер, {turn}");
        }
        shot("record-list");
        window.FindConversation("карт");
        await Task.Delay(200);
        shot("record-protocol-search");
        window.Width = 759;
        await Task.Delay(150);
        CheckReading(window.Talk.IsVisible && !window.MinutesList.IsVisible && window.Player.IsVisible, "759: разговор в одну колонку");
        window.ProtocolTab.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        await Task.Delay(150);
        CheckReading(window.MinutesList.IsVisible && !window.Talk.IsVisible && window.Player.IsVisible, "759: переключение на готовый протокол");
        shot("record-protocol-narrow");
        window.Width = 760;
        await Task.Delay(150);
        CheckReading(window.Talk.IsVisible && window.MinutesList.IsVisible, "760: две колонки с готовым протоколом");
        window.Width = 1180;
        await Task.Delay(150);
        window.OpenProtocolButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        await Task.Delay(1200);
        var protocol = Window.GetWindow(window.MinutesList);
        CheckReading(protocol != null && protocol != window && window.ProtocolNotice.IsVisible && window.Talk.IsVisible,
            "Протокол открыт отдельно, разговор занял всю ширину");
        shot("record-protocol-detached");
        Save("protocol-window-" + theme + ".png", protocol);
        protocol!.Close();
        for (var i = 0; i < 50 && Window.GetWindow(window.MinutesList) != window; i++) await Task.Delay(100);
        await Task.Delay(150);
        shot("record-protocol-returned");
        CheckReading(Window.GetWindow(window.MinutesList) == window && window.MinutesList.IsVisible && !window.ProtocolNotice.IsVisible,
            "Протокол вернулся в запись");
        RayMotion.Current.System = false;
        try
        {
            window.OpenProtocolButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            protocol = Window.GetWindow(window.MinutesList);
            CheckReading(protocol != null && protocol != window, "Протокол открылся без анимации");
            protocol!.Width = 570;
            protocol.Height = 510;
            window.ReturnProtocolButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckReading(Window.GetWindow(window.MinutesList) == window, "Кнопка «Вернуть» вернула протокол без анимации");
            window.OpenProtocolButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            protocol = Window.GetWindow(window.MinutesList);
            CheckReading(protocol is { Width: 570, Height: 510 }, "Размер окна протокола восстановлен");
            window.Open(calls: true);
            CheckReading(Window.GetWindow(window.MinutesList) == window && !Application.Current.Windows.OfType<Window>().Contains(protocol),
                "При выходе из записи окно протокола закрыто");
            window.Open(calls: false);
        }
        finally { RayMotion.Current.System = animations; }

        await CheckMinutes(theme);

        // The same file again.
        window.Import(new([Path.Combine(root, "Лекция 3.mp4")], []));
        await Task.Delay(1200);
        shot("open-again");
        Note("Тот же файл");

        empty = true;
        window.Open(calls: true);
        window.RefreshArchive();
        core.Say(new { type = "calls", calls = Array.Empty<object>() });
        await Task.Delay(900);
        shot("list-empty");
    }

    /// <summary>«Составить протокол»: from a row, without speakers, with a consent, stopped and done.</summary>
    private async Task CheckMinutes(string theme)
    {
        var bar = window.Strip;
        void Shot(string name) => DemoSnapshot.Save(window, Path.Combine(shots!, $"{name}-{theme}.png"), bar.MenuOpen ? (FrameworkElement)bar.Choices.Child : null);
        async Task Until(Func<bool> done)
        {
            for (var i = 0; i < 200 && !done(); i++) await Task.Delay(50);
            await Task.Delay(200);
        }
        System.Windows.Controls.Button? Choice(string words) => bar.MenuItems.Children.OfType<System.Windows.Controls.Button>()
            .FirstOrDefault(button => (button.Content as string ?? System.Windows.Automation.AutomationProperties.GetName(button)).StartsWith(words));
        void Press(string words) => (Choice(words) ?? throw new InvalidOperationException($"Нет «{words}» в меню протокола."))
            .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        async Task FromRow(string id)
        {
            window.Open(calls: true);
            window.CallsPage.Filter(ShelfFilter.Calls);
            await Task.Delay(500);
            var menu = window.CallsPage.OpenRowMenuDemo(id)!;
            await Task.Delay(250);
            var item = menu.Items.OfType<System.Windows.Controls.MenuItem>().Single(item => (string)item.Header == RecordMinutes.Name);
            CheckReading(item.IsEnabled, "«Составить протокол» есть в меню строки");
            if (id == Unsplit) DemoSnapshot.Save(window, Path.Combine(shots!, $"minutes-row-menu-{theme}.png"), menu);
            menu.IsOpen = false;
            item.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            await Until(() => bar.MenuOpen);
            CheckReading(bar.MenuOpen && client.Id == id, "Запись открылась, следом меню протокола");
        }
        await FromRow(Unsplit);
        Shot("minutes-speakers-first");
        Press(Speech.Text("common.work-out-who-speaks"));
        await Until(() => !RecordMinutes.NeedsSpeakers(client));
        CheckReading(!RecordMinutes.NeedsSpeakers(client) && client.Minutes == null, "Сначала разобраны собеседники, протокол не начат");
        await FromRow(Unsplit);
        Shot("minutes-choice");
        Press("Gemini");
        await Task.Delay(200);
        CheckReading(client.Minutes == null, "До согласия ничего не отправлено");
        Shot("minutes-consent");
        Press(Speech.Text("minutes.send-the-whole-conversation"));
        await Until(() => client.Minutes is { State: "finishing" });
        CheckReading(window.MinutesList.WorkingSign.IsVisible, "Ромашка показывает, что протокол собирается");
        Shot("minutes-working");
        bar.Compose(null);
        await Task.Delay(200);
        Shot("minutes-stop");
        Press(Speech.Text("common.stop"));
        await Until(() => client.Minutes == null);
        CheckReading(client.MinuteItems.Count == 0 && !window.MinutesList.IsVisible, "Протокол остановлен");
        bar.Compose(null);
        Press("Ollama");
        await Until(() => client.MinuteItems.Count > 0);
        Shot("minutes-ready");
        window.Open(calls: true);
        await Task.Delay(400);
        window.CallsPage.OpenRow("20000000-zvuk");
        await Until(() => client.Id == "20000000-zvuk");
        CheckReading(client.MinuteItems.Count == 0, "У другой записи протокола нет");
        await FinishPlayerFlight();
        window.Open(calls: true);
        await Task.Delay(400);
        CheckReading(window.CallsPage.OpenRowMenuDemo(Unsplit) is { } done && !done.Items.OfType<System.Windows.Controls.MenuItem>()
            .Any(item => (string)item.Header == RecordMinutes.Name) && !(done.IsOpen = false), "С готовым протоколом пункта больше нет");
        window.CallsPage.OpenRow(Unsplit);
        await Until(() => client.Id == Unsplit);
        await FinishPlayerFlight();
        CheckReading(client.MinuteItems.Count > 0, "Протокол остался в записи");
    }

    private void Note(string what) =>
        log.AppendLine($"{what}: запись {client.Id}, только чтение {client.ReadOnly}, заданий {client.FileJobs.Count}, в фокусе {System.Windows.Input.Keyboard.FocusedElement?.GetType().Name}");

    // Invented recordings

    private void Invent()
    {
        var today = DateTime.Today;
        Add("20000000-vitrina", today.AddHours(14).AddMinutes(20), "Разбор новой витрины", Kinds.Video, 2880, frame: 1, job: ("running", "speech", 1270));
        Add("20000000-intervju", today.AddHours(14).AddMinutes(21), "Интервью с поставщиком", Kinds.Audio, 1260, job: ("waiting", "loading", 0));
        Add("20000000-lekcia", today.AddHours(10).AddMinutes(5), "Лекция 3. Как читать карту", Kinds.Video, 1980, frame: 2,
            parts: [[1, .34], [0, .12], [2, .2], [1, .22], [null, .04], [2, .08]], minutes: true);
        Add(Recorded, today.AddDays(-1).AddHours(11).AddMinutes(30), null, Kinds.Call, 94, topic: "Подготовка стенда к выставке",
            parts: [[1, .4], [0, .3], [3, .3]], minutes: true);
        Add("20000000-planerka", today.AddDays(-1).AddHours(9), null, Kinds.Call, 1500, topic: "Планёрка", parts: [[0, .25], [1, .35], [2, .25], [3, .15]], minutes: true);
        Add("20000000-podryadchik", today.AddDays(-5).AddHours(16), "Созвон с подрядчиком", Kinds.Video, 2400, frame: 3, marked: true, parts: [[0, .5], [1, .5]]);
        Add("20000000-zvuk", today.AddDays(-6).AddHours(12), "Лекция 3, только звук", Kinds.Audio, 95, parts: [[1, .7], [2, .3]]);
        Add("20000000-zametka", today.AddDays(-8).AddHours(19), "Голосовая заметка", Kinds.Audio, 240, job: gardenDemo ? null : ("failed", "speech", 30));
        Add("20000000-staroe", today.AddDays(-40).AddHours(10), null, Kinds.Call, 3960, topic: "Итоги квартала", parts: [[0, .3], [1, .7]]);
        if (Environment.GetCommandLineArgs().Contains("--overview-check")) Add(LongCall, today.AddDays(-3), "Четыре часа на складе", Kinds.Call, 14400);
        if (gardenDemo)
        {
            Add(GardenDemoStream.Silence, today.AddDays(-2), "Запись без звука", Kinds.Call, 60);
            Add(GardenDemoStream.Busy, today.AddDays(-3), "Разбор после звонка", Kinds.Call, 120);
            Add("demo-project-failed", today.AddDays(-8), "Заметка к выставке", Kinds.Audio, 240, job: ("failed", "speech", 30));
        }
    }

    private void Add(string id, DateTime started, string? title, string kind, int length, int frame = 0, double?[][]? parts = null,
        bool minutes = false, bool marked = false, string? topic = null, (string State, string Stage, double Done)? job = null)
    {
        var folder = Path.Combine(Recordings, id);
        Directory.CreateDirectory(folder);
        var source = kind == Kinds.Call ? null : Path.Combine(root, (title ?? id) + ".wav");
        if (source != null) PlayerDemo.WriteWave(source, 16000, 1, speaker => speaker != null);
        if (frame > 0) Picture(Path.Combine(folder, "frames", "cover.png"), frame);
        var file = source == null ? null : new Dictionary<string, object?>
        {
            ["state"] = job?.State ?? "done", ["stage"] = job?.Stage ?? "done", ["processed_s"] = job?.Done ?? length, ["duration_s"] = length,
            ["progress"] = job is { Stage: "speech" } j && j.State != "failed" ? 100.0 * j.Done / length : null,
            ["error"] = job?.State == "failed" ? new { code = "codec", message = "Файл повреждён: звук не читается дальше 0:30." } : null,
            ["source"] = Source(source),
        };
        calls.Add(new()
        {
            ["id"] = id, ["started"] = started.ToString("s"), ["length_s"] = job == null ? length : 0, ["bytes"] = 1 << 20, ["sound"] = 1 << 20,
            ["minutes"] = minutes, ["away"] = false, ["topic"] = topic, ["words"] = job == null && id != GardenDemoStream.Silence ? Lines[0].Text : null, ["from_file"] = source != null, ["file"] = file,
            ["title"] = title, ["kind"] = kind, ["marked"] = marked,
            ["parts"] = job == null ? parts : null,
            ["frames"] = frame > 0 ? new[] { new { file = "frames/cover.png", at_s = 60, cover = true } } : Array.Empty<object>(),
        });
        if (job != null)
            jobs[id] = new(file!) { ["call"] = id, ["name"] = Path.GetFileName(source) };
    }

    private static object Source(string path)
    {
        var info = new FileInfo(path);
        return new { name = Path.GetFileNameWithoutExtension(path) + ".mp4", path = info.FullName, size = info.Length,
            mtime_ns = (info.LastWriteTimeUtc.Ticks - DateTime.UnixEpoch.Ticks) * 100, error = (object?)null };
    }

    /// <summary>A made-up still of a video: a map, a room or a screen.</summary>
    private static void Picture(string path, int kind)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var visual = new DrawingVisual();
        using (var g = visual.RenderOpen())
        {
            Brush back = kind switch
            {
                1 => new LinearGradientBrush(Color.FromRgb(0x3a, 0x2a, 0x22), Color.FromRgb(0x8a, 0x5a, 0x3a), 90),
                2 => new SolidColorBrush(Color.FromRgb(0x1f, 0x33, 0x2e)),
                _ => new LinearGradientBrush(Color.FromRgb(0x24, 0x3b, 0x5a), Color.FromRgb(0x6a, 0x8a, 0xaa), 45),
            };
            g.DrawRectangle(back, null, new Rect(0, 0, 320, 180));
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0xff, 0xff, 0xff)), 3);
            if (kind == 2)
                for (var i = 0; i < 5; i++) g.DrawEllipse(null, pen, new Point(200 + i * 6, 110), 30 + i * 18, 18 + i * 11);
            else if (kind == 1)
            {
                g.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xf2, 0xc9, 0x8a)), null, new Rect(40, 40, 240, 70));
                g.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x6a, 0x3a, 0x2a)), null, new Rect(70, 110, 40, 60));
                g.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x6a, 0x3a, 0x2a)), null, new Rect(220, 110, 30, 60));
            }
            else
            {
                g.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xe8, 0xd0, 0xb8)), null, new Point(110, 95), 34, 40);
                g.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xd8, 0xc0, 0xa8)), null, new Point(220, 100), 30, 36);
            }
        }
        var bitmap = new RenderTargetBitmap(320, 180, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        png.Save(file);
    }

    private object[] Jobs() => jobs.Values.ToArray<object>();

    private Dictionary<string, object?> Find(string id) => calls.First(call => (string)call["id"]! == id);

    // «Составить протокол»: an invented model. In this recording nobody is told apart until the speakers are looked for.
    internal const string Recorded = "20000000-stend"; // A call of this program, not a file.
    internal const string Unsplit = "20000000-podryadchik";
    private bool split;
    private readonly HashSet<string> composed = [];
    private readonly Dictionary<string, string> composing = [];
    private int turn;

    private static object MinutesNow(string state, string provider) => new
    {
        state, provider, model = "demo", place = provider == "ollama" ? "local" : "cloud", waiting = 0, held = 0, complete = state == "done",
        usage = new { requests = 1, cost_usd = (double?)null },
    };

    private static object[] Items() =>
    [
        new { id = "D1", kind = "decision", text = "Прокладывать маршрут так, чтобы линии пересекались пореже", utterance = 0, offset = 0 },
        new { id = "D2", kind = "decision", text = "Закладывать запас времени на плохую тропу", utterance = 4, offset = 0 },
    ];

    private object Compose(JsonElement args, int request)
    {
        var (call, provider) = (client.Id!, args.GetProperty("provider").GetString()!);
        if (provider != "ollama" && !args.GetProperty("consent").GetBoolean())
            return new { type = "reply", id = request, ok = false, error = new { code = "no_consent", message = "Нужно согласие на этот звонок." } };
        var mine = ++turn;
        composing[call] = provider;
        core.Say(new { type = "session", session = new { minutes = MinutesNow("finishing", provider) } });
        _ = Finish();
        return new { type = "reply", id = request, ok = true, changed = true };

        async Task Finish()
        {
            await Task.Delay(4000);
            if (mine != turn || !composing.Remove(call)) return;
            composed.Add(call);
            Find(call)["minutes"] = true;
            if (client.Id == call) core.Say(new { type = "session", session = new { minutes = MinutesNow("done", provider), minutes_items = Items() } });
        }
    }

    private void StopComposing()
    {
        if (client.Id is not { } call) return;
        composing.Remove(call);
        core.Say(new { type = "session", session = new { minutes = (object?)null } });
    }

    private object Session(string id)
    {
        var call = Find(id);
        var job = jobs.GetValueOrDefault(id);
        var partial = job != null && (string)job["state"]! != "done";
        var unsplit = id == Unsplit && !split;
        var lines = id == GardenDemoStream.Silence ? [] : partial ? Lines.Take(4).ToArray() : Lines;
        var names = new[] { "Я", "Ведущий", "Собеседник 2", "Собеседник 3" };
        if (id == LongCall) lines = LongLines();
        var utterances = lines.Select((line, i) => new
        {
            id = i,
            track = line.Speaker == 0 && !unsplit ? Tracks.Mic : Tracks.System,
            parts = new[]
            {
                new
                {
                    offset = 0, start = Seconds(line.At), end = Seconds(line.At) + (longGap && i == 1 ? 20 : 6.5), text = fixes.GetValueOrDefault(i) ?? Said(i, line.Text), heard = fixes.ContainsKey(i) ? Said(i, line.Text) : null,
                    speaker = unsplit || partial && line.Speaker != 0 ? null : line.Speaker,
                    label = unsplit || partial && line.Speaker != 0 ? "Собеседник" : line.Speaker is { } s ? names[s] : "Не знаю",
                    certainty = partial || line.Speaker == null ? "unknown" : "certain",
                    reason = (string?)null, overlap = false, manual = false, pending = false, incomplete = partly && i == 1,
                },
            },
        });
        var file = call["file"] is Dictionary<string, object?> saved ? new Dictionary<string, object?>(saved) : null;
        if (file != null && job != null)
            foreach (var key in new[] { "state", "stage", "processed_s", "progress", "error" }) file[key] = job[key];
        return new
        {
            id, folder = Path.Combine(Recordings, id), past = true, phase = "done", elapsed_s = call["length_s"] is 0 ? (object?)95 : call["length_s"],
            speakers_state = partial ? "pending" : "done",
            speakers = partial || unsplit ? Array.Empty<object>() : names.Skip(1).Select((name, i) => new { id = i + 1, name, count = 2 }).ToArray<object>(),
            utterances, file,
            minutes = composing.TryGetValue(id, out var provider) ? MinutesNow("finishing", provider)
                : id == "20000000-lekcia" ? MinutesNow("done", "ollama") : null,
            minutes_items = id == "20000000-lekcia" || composed.Contains(id) ? Items() : [],
            title = call["title"], kind = call["kind"], marked = call["marked"], read_only = partial, previous_text = previousText,
            parts = partial ? null : call["parts"] ?? new double?[][] { [1, .34], [0, .12], [2, .3], [1, .24] },
            frames = call["frames"], loudness = id == bareLoudness && partial || id == "20000000-planerka" || GardenDemoPlayback.Current?.Contains(id) == true ? null : Enumerable.Range(0, 1000).Select(i => .25 + .6 * Math.Abs(Math.Sin(i * .173) * Math.Cos(i * .061))).ToArray(),
        };
    }

    private void Finish(string id, bool openSession = true)
    {
        var job = jobs[id];
        (job["state"], job["stage"], job["processed_s"], job["progress"]) = ("done", "done", job["duration_s"], null);
        var call = Find(id);
        (call["length_s"], call["parts"]) = (job["duration_s"], new double?[][] { [1, .3], [0, .15], [2, .25], [1, .2], [3, .1] });
        ((Dictionary<string, object?>)call["file"]!)["state"] = "done";
        ((Dictionary<string, object?>)call["file"]!)["stage"] = "done";
        core.Say(new { type = "file_jobs", file_jobs = Jobs() });
        if (openSession) core.Say(new { type = "session_started", session = Session(id) });
    }

    private static double Seconds(string at) => at.Split(':').Aggregate(0.0, (sum, part) => sum * 60 + double.Parse(part));

    private object[] Imported(JsonElement paths)
    {
        var answers = new List<object>();
        foreach (var path in paths.EnumerateArray().Select(item => item.GetString()!))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (name == "Лекция 3")
            {
                answers.Add(new { path, changed = false, same = "20000000-lekcia" });
                continue;
            }
            var id = $"20000000-new{calls.Count}";
            Add(id, DateTime.Now, name, path.EndsWith(".mp4") ? Kinds.Video : Kinds.Audio, 720, frame: path.EndsWith(".mp4") ? 3 : 0,
                job: (jobs.Count == 2 ? "running" : "waiting", "speech", 0));
            calls.Insert(0, calls[^1]);
            calls.RemoveAt(calls.Count - 1);
            answers.Add(new { path, changed = true, call = id });
        }
        core.Say(new { type = "file_jobs", file_jobs = Jobs() });
        return answers.ToArray();
    }

    private async Task FinishPlayerFlight()
    {
        await window.Flight.Completion.WaitAsync(TimeSpan.FromSeconds(20));
        await Task.Delay(100);
    }

    private void Save(string name, Window? target = null) =>
        DemoSnapshot.Save(target ?? window, Path.Combine(shots!, name));

    /// <summary>Answers commands as the core would, with the invented recordings.</summary>
    private sealed class DemoCore(RecordingsDemo demo) : ICoreChannel
    {
        private Dictionary<string, object?>? deleted;
        private readonly List<MinutesQueueItem> minutesQueue = [];
        private int queueGeneration;
        private void QueueChanged() => Say(new { type = "minutes_queue", minutes_queue = minutesQueue.Select(item => new { call = item.Call, state = item.State, reason = item.Reason }).ToArray() });

        private async Task RunQueue(int generation)
        {
            for (var i = 0; i < minutesQueue.Count && generation == queueGeneration; i++)
            {
                if (!minutesQueue[i].Active) continue;
                var item = minutesQueue[i];
                var call = demo.Find(item.Call);
                if (call.GetValueOrDefault("minutes") is true)
                {
                    minutesQueue[i] = item with { State = "skipped", Reason = "Протокол уже есть." };
                    QueueChanged();
                    continue;
                }
                minutesQueue[i] = item with { State = "running" };
                QueueChanged();
                if (demo.queueSteps != null) await demo.queueSteps.WaitAsync();
                else await Task.Delay(1800);
                if (generation != queueGeneration) return;
                if (!minutesQueue[i].Active) continue;
                if (item.Call == "20000000-zvuk")
                {
                    minutesQueue[i] = item with { State = "failed", Reason = "Модель не ответила." };
                    QueueChanged();
                    continue;
                }
                minutesQueue[i] = item with { State = "done" };
                demo.composed.Add(item.Call);
                call["minutes"] = true;
                QueueChanged();
                Say(new { type = "calls", calls = demo.Library() });
            }
        }
        private readonly Channel<string> lines = Channel.CreateUnbounded<string>();

        public void Say(object message) => lines.Writer.TryWrite(JsonSerializer.Serialize(message));

        public IAsyncEnumerable<string> ReadAsync() => lines.Reader.ReadAllAsync();

        public Task SendAsync(string line)
        {
            var request = JsonDocument.Parse(line).RootElement;
            var id = request.GetProperty("id").GetInt32();
            var args = request.GetProperty("args");
            object reply = new { type = "reply", id, ok = true, changed = true };
            if (demo.ProjectCommand(request.GetProperty("command").GetString()!, args, id, Say)
                || demo.CareCommand(request.GetProperty("command").GetString()!, args, id, Say)
                || demo.DeleteCommand(request.GetProperty("command").GetString()!, args, id, Say)) return Task.CompletedTask;
            switch (request.GetProperty("command").GetString())
            {
                case "list_calls":
                    Say(new { type = "calls", calls = demo.empty ? Array.Empty<object>() : demo.Library(), projects_damaged = demo.projectsDamaged });
                    break;
                case "delete_call":
                    deleted = demo.Find(args.GetProperty("call").GetString()!);
                    demo.calls.Remove(deleted);
                    if (demo.client.Id == (string)deleted["id"]!) Say(new { type = "session_closed" });
                    break;
                case "restore_call":
                    if (deleted != null && (string)deleted["id"]! == args.GetProperty("call").GetString())
                    {
                        demo.calls.Add(deleted);
                        deleted = null;
                    }
                    else reply = new { type = "reply", id, ok = false, error = new { code = "unknown_call", message = "Эту запись уже нельзя вернуть." } };
                    break;
                case "read_call":
                    reply = new { type = "reply", id, ok = true, changed = false, session = demo.Session(args.GetProperty("call").GetString()!) };
                    break;
                case "open_call":
                    Say(new { type = "session_started", session = demo.Session(args.GetProperty("call").GetString()!) });
                    break;
                case "start_minutes_queue":
                    if (args.GetProperty("provider").GetString() != "ollama" && !args.GetProperty("consent").GetBoolean())
                    {
                        reply = new { type = "reply", id, ok = false, error = new { code = "no_consent", message = "Нужно согласие на эти записи." } };
                        break;
                    }
                    if (minutesQueue.Any(item => item.Active)) break;
                    minutesQueue.Clear();
                    minutesQueue.AddRange(args.GetProperty("calls").EnumerateArray().Select(call => new MinutesQueueItem(call.GetString()!, "waiting", null)));
                    QueueChanged();
                    _ = RunQueue(++queueGeneration);
                    break;
                case "stop_minutes_queue":
                    var stopId = args.TryGetProperty("call", out var queuedCall) ? queuedCall.GetString() : null;
                    for (var i = 0; i < minutesQueue.Count; i++)
                        if (minutesQueue[i].Active && (stopId == null || stopId == minutesQueue[i].Call))
                            minutesQueue[i] = minutesQueue[i] with { State = "stopped", Reason = "Остановлено пользователем." };
                    QueueChanged();
                    break;
                case "start_minutes":
                    reply = demo.Compose(args, id);
                    break;
                case "stop_minutes":
                    demo.StopComposing();
                    break;
                case "fix_text":
                    demo.commands.Add(line);
                    var fixedRow = args.GetProperty("utterance").GetInt32();
                    if (args.GetProperty("text").GetString() is { } fixedText) demo.fixes[fixedRow] = fixedText;
                    else demo.fixes.Remove(fixedRow);
                    Say(new { type = "session_started", session = demo.Session(demo.client.Id!) });
                    break;
                case "export_text":
                    demo.commands.Add(line);
                    reply = new { type = "reply", id, ok = true, changed = false, text = "1\n00:00:00,000 --> 00:00:02,000\nДобрый день.\n" };
                    break;
                case "find_speakers" when demo.slowVoices:
                    demo.listened = args.GetProperty("call").GetString()!;
                    break;
                case "recognize_again" when demo.refusal is { } refusal:
                    demo.commands.Add(line);
                    reply = new { type = "reply", id, ok = false, error = new { code = "unavailable", message = refusal } };
                    break;
                case "rename_speaker" or "merge_speakers" or "mark_file_me" or "undo_speaker" or "pause_file" or "find_text" or "recognize_again" or "restore_text":
                    demo.commands.Add(line);
                    break;
                case "find_speakers" when args.GetProperty("call").GetString() == Unsplit:
                    demo.split = true;
                    if (demo.client.Id == Unsplit) Say(new { type = "session_started", session = demo.Session(Unsplit) });
                    break;
                case "import_files":
                    reply = new { type = "reply", id, ok = true, changed = true, files = demo.Imported(args.GetProperty("paths")) };
                    break;
                case "rename_call" or "mark_call":
                    var call = demo.Find(args.GetProperty("call").GetString()!);
                    if (args.TryGetProperty("title", out var title)) call["title"] = title.GetString();
                    if (args.TryGetProperty("marked", out var marked)) call["marked"] = marked.GetBoolean();
                    Say(new { type = "call_updated", call_updated = new { call = call["id"], title = call["title"], kind = call["kind"], marked = call["marked"] } });
                    break;
            }
            Say(reply);
            return Task.CompletedTask;
        }

        public Task<EventError?> FailureAsync() => Task.FromResult<EventError?>(null);

        public ValueTask DisposeAsync() { lines.Writer.TryComplete(); return ValueTask.CompletedTask; }
    }
}
