using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AppSupport;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>
/// The player in the window of a recording, without the core: handy-steno.cmd --demo --player.
/// The call, its words and its sound are invented: tones are written to a temporary folder.
/// With --shots folder it goes through the states, saves pictures there and closes.
/// </summary>
internal sealed class PlayerDemo
{
    private const int Length = 95;
    private static readonly (string At, int? Speaker, string Text)[] Lines =
    [
        ("0:06", 1, "Давайте начнём с выставки. Стенд привезут в среду или в четверг?"),
        ("0:13", 2, "В четверг утром. Я вчера звонил перевозчику, он подтвердил."),
        ("0:21", 0, "Хорошо, тогда монтаж ставим на четверг, на два часа."),
        ("0:30", 1, "А кто встречает машину? Мне в это время забирать каталоги."),
        ("0:44", 3, "Могу я, только пришлите номер водителя."),
        ("0:52", 2, "Пришлю после звонка. И ещё: хватит ли нам розеток у стены?"),
        ("1:01", 0, "Не знаю, надо спросить у площадки."),
        ("1:10", 1, "Я напишу им сегодня. Заодно спрошу про свет."),
        ("1:17", null, ""),
        ("1:25", 2, "Тогда каталоги печатаем двести штук, как в том году?"),
    ];

    private readonly string? shots;
    private readonly string root = Path.Combine(Path.GetTempPath(), "handy-steno-player-demo");
    private readonly DemoCore core = new();
    private readonly StringBuilder log = new();
    private CallClient client = null!;
    private Listening listening = null!;
    private MinutesWindow window = null!;

    public PlayerDemo(string? shots) => this.shots = shots;

    public async void Start()
    {
        Directory.CreateDirectory(root);
        var call = Folder("20261217-113000-call");
        WriteWave(Path.Combine(call, "mic.wav"), 16000, 1, speaker => speaker == 0);
        WriteWave(Path.Combine(call, "system.wav"), 16000, 1, speaker => speaker != 0);
        client = new CallClient(core);
        _ = client.RunAsync();
        core.Say(new { type = "snapshot", state = new { processing = "local", devices = new { mic = Array.Empty<object>(), system = Array.Empty<object>() }, notices = Array.Empty<object>(), session = Session(call) } });
        listening = new Listening(client, () => false);
        var files = new FileDesk(client, () => null);
        window = new MinutesWindow(client, listening, files, _ => { }, () => false) { Width = 1180, Height = 760 };
        listening.Failed += message => log.AppendLine("Сообщение: " + message);
        await Shown(Path.GetFileName(call));
        var args = Environment.GetCommandLineArgs();
        if (Array.IndexOf(args, "--video-test") is var videoAt and >= 0 && videoAt + 1 < args.Length)
        {
            try { await CheckVideo(call, args[videoAt + 1]); }
            catch (Exception error) { log.AppendLine("Сбой: " + error); Environment.ExitCode = 1; }
            if (shots != null)
            {
                Directory.CreateDirectory(shots);
                await File.WriteAllTextAsync(Path.Combine(shots, "video.txt"), log.ToString());
            }
            window.CloseForGood();
            Application.Current.Shutdown(Environment.ExitCode);
            return;
        }
        if (shots == null) return;
        try { await Shoot(call); }
        catch (Exception error) { log.AppendLine("Сбой: " + error); }
        await File.WriteAllTextAsync(Path.Combine(shots, "player.txt"), log.ToString());
        window.CloseForGood();
        Application.Current.Shutdown();
    }

    private async Task CheckVideo(string call, string source)
    {
        void Check(bool success, string name)
        {
            log.AppendLine($"{name}: {success}");
            if (!success) throw new InvalidOperationException(name);
        }
        var folder = Folder("20261218-120000-video");
        await Open(folder, source);
        core.Say(new { type = "session", session = new { kind = "video", title = "Выдуманное видео" } });
        await Task.Delay(150);
        Check(listening.HasVideo, "Кнопка видео");
        listening.Go(2);
        listening.OpenVideo();
        await Task.Delay(1600);
        var video = Application.Current.Windows.OfType<VideoWindow>().Single();
        Check(listening.Media.Opened && listening.Media.Player?.HasVideo == true, "Windows открыл картинку");
        Check(!listening.Playing && Math.Abs(listening.Media.Position - 2) < .3, "Кадр на паузе");
        listening.Play();
        await Task.Delay(650);
        Check(listening.Playing && listening.Position > 2.2, "Звук и видео идут");
        listening.Pause();
        var at = listening.Position;
        await Task.Delay(300);
        Check(Math.Abs(listening.Media.Position - at) < .2, "Пауза общая");
        listening.Go(5);
        listening.NextSpeed();
        await Task.Delay(250);
        Check(Math.Abs(listening.Media.Position - 5) < .2 && listening.Media.Player?.SpeedRatio == 1.25, "Перемотка и скорость");
        if (shots != null)
        {
            Directory.CreateDirectory(shots);
            SaveVideo(video, "video.png");
            (video.Width, video.Height) = (420, 300);
            SaveVideo(video, "narrow.png");
            (video.Width, video.Height) = (720, 500);
        }
        await Open(call, null);
        await Task.Delay(250);
        Check(video.IsVisible && !listening.HasVideo, "Окно остаётся у звука");
        if (shots != null) SaveVideo(video, "audio.png");
        await Open(folder, Path.Combine(call, "mic.wav"));
        core.Say(new { type = "session", session = new { kind = "video" } });
        await Task.Delay(1200);
        listening.Play();
        for (var attempt = 0; attempt < 50 && !listening.Media.Opened && listening.Playing; attempt++) await Task.Delay(100);
        await Task.Delay(350);
        Note("Файл без картинки");
        log.AppendLine($"Windows: открыт {listening.Media.Opened}, картинка {listening.Media.Player?.HasVideo}, вид {client.Kind}");
        Check(listening.Playing && listening.Position > .1 && listening.Media.Opened && listening.Media.Player?.HasVideo == false,
            "Нет картинки — доступный звук играет");
        if (shots != null) SaveVideo(video, "no-picture.png");
        var broken = Path.Combine(root, "broken-video.mp4");
        await File.WriteAllTextAsync(broken, "Invented broken video");
        await Open(Folder("20261218-121000-broken"), broken);
        core.Say(new { type = "session", session = new { kind = "video" } });
        await Task.Delay(1300);
        Check(!listening.Playing && !listening.Choice.Playable && client.Feed.Count > 0, "Отказ Windows сохраняет текст");
        if (shots != null) SaveVideo(video, "refused.png");
        core.Say(new { type = "session", session = new { phase = "live" } });
        await Task.Delay(200);
        listening.Play();
        Check(!listening.Playing && listening.Media.Player == null, "Защита живого звонка");
    }

    private void SaveVideo(VideoWindow video, string name)
    {
        video.UpdateLayout();
        var content = (FrameworkElement)video.Content;
        var bitmap = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(Path.Combine(shots!, name));
        png.Save(output);
    }

    private async Task Shoot(string call)
    {
        Directory.CreateDirectory(shots!);
        var theme = Environment.GetEnvironmentVariable("HANDY_STENO_THEME") is { Length: > 0 } named ? named
            : ((App)Application.Current).Dark ? "dark" : "light";
        await Task.Delay(800);
        Save($"player-{theme}-call.png");

        var app = (App)Application.Current;
        var previousZoom = app.Options.ScaleZoomMode;
        double previousPosition = listening.Position;
        try
        {
            listening.Go(13);
            foreach (var mode in new[] { "loupe", "fisheye" })
            {
                app.ChooseScaleZoom(mode);
                window.Player.Garden.ShowZoomForShot(13, 20);
                await Task.Delay(150);
                Save($"player-{theme}-zoom-{mode}.png", includeZoom: true);
                await window.Player.Garden.BlowForShot(13);
                Save($"player-{theme}-breeze-{mode}.png", includeZoom: true);
            }
        }
        finally
        {
            window.Player.Garden.ResetZoom();
            app.ChooseScaleZoom(previousZoom);
            for (var wait = 0; window.Player.Garden.IsMoving && wait < 30; wait++) await Task.Delay(100);
            if (window.Player.Garden.IsMoving) throw new InvalidOperationException("Ветерок не затих");
            listening.Go(previousPosition);
        }

        foreach (var width in new[] { 372, 420, 900 })
        {
            window.Player.Width = width;
            await Task.Delay(150);
            Save($"player-{theme}-width-{width}.png");
        }
        window.Player.ClearValue(FrameworkElement.WidthProperty);
        await Task.Delay(150);

        listening.Go(43);
        listening.Play();
        await Task.Delay(1500);
        Note("Звонок, играет");
        Save($"player-{theme}-call-playing.png");
        listening.NextSpeed();
        await Task.Delay(1000);
        Note("Звонок, 1,25×");
        listening.Pause();
        Note("Звонок, пауза");

        // A file Windows plays: the program does not read WAV of this kind itself.
        var wave = Path.Combine(root, "лекция.wav");
        WriteWave(wave, 44100, 2, _ => true);
        await Open(Folder("20261217-120000-file"), wave);
        await Task.Delay(500);
        listening.Go(43);
        listening.Play();
        await Task.Delay(2500);
        Note("Файл через Windows, играет");
        Save($"player-{theme}-file-playing.png");
        listening.Pause();

        var broken = Path.Combine(root, "сломанный.mp3");
        await File.WriteAllBytesAsync(broken, Enumerable.Range(0, 4096).Select(i => (byte)(i * 37 % 251)).ToArray());
        await Open(Folder("20261217-130000-broken"), broken);
        await Task.Delay(500);
        listening.Play();
        await Task.Delay(2500);
        Note("Сломанный файл");
        Save($"player-{theme}-refused.png");

        var removed = Folder("20261217-140000-removed");
        await File.WriteAllTextAsync(Path.Combine(removed, "sound.json"), "{\"length_s\": 95}");
        await Open(removed, null);
        await Task.Delay(700);
        Note("Звук удалён");
        Save($"player-{theme}-removed.png");

        await Open(call, null);
        window.Width = 720;
        await Task.Delay(700);
        listening.Go(52);
        await Task.Delay(500);
        Save($"player-{theme}-narrow.png");
    }

    private void Note(string what) =>
        log.AppendLine($"{what}: играет {listening.Playing}, место {listening.Position:0.0} с, скорость {listening.Speed}, " +
                       $"{listening.Choice.From} {listening.Choice.Message}");

    private string Folder(string id)
    {
        var folder = Path.Combine(root, id);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private async Task Open(string folder, string? source)
    {
        core.Say(new { type = "session_started", session = Session(folder, source) });
        await Shown(Path.GetFileName(folder));
    }

    /// <summary>Waits for the client to take the recording, then shows it as the window does after «Открыть».</summary>
    private async Task Shown(string id)
    {
        while (client.Id != id) await Task.Delay(50);
        window.Open(calls: false);
    }

    private static object Session(string folder, string? source = null)
    {
        object? file = null;
        if (source != null)
        {
            var info = new FileInfo(source);
            file = new
            {
                state = "done", stage = "done", processed_s = Length, duration_s = Length, error = (object?)null,
                source = new
                {
                    name = info.Name, path = info.FullName, size = info.Length,
                    mtime_ns = (info.LastWriteTimeUtc.Ticks - DateTime.UnixEpoch.Ticks) * 100, error = (object?)null,
                },
            };
        }
        var names = new[] { "Я", "Марта", "Собеседник 2", "Собеседник 3" };
        var utterances = Lines.Select((line, i) => new
        {
            id = i + 1,
            track = line.Speaker == 0 ? Tracks.Mic : Tracks.System,
            parts = new[]
            {
                new
                {
                    offset = 0, start = Seconds(line.At), end = Seconds(line.At) + 6.5, text = line.Text, speaker = line.Speaker,
                    label = line.Speaker is { } s ? names[s] : "Не знаю", certainty = line.Speaker == null ? "unknown" : "certain",
                    reason = (string?)null, overlap = false, manual = false, pending = false, incomplete = false,
                },
            },
        });
        object Item(string id, string kind, string text, int utterance, int? owner = null, string? due = null) => new
        {
            id, kind, text, utterance, offset = 0, speaker = Lines[utterance - 1].Speaker, label = names[Lines[utterance - 1].Speaker ?? 0],
            owner = owner is { } o ? new { speaker = o, label = names[o] } : null, due, answer = (object?)null, cancelled = (object?)null,
        };
        return new
        {
            id = Path.GetFileName(folder), folder, past = true, phase = "done", elapsed_s = Length, speakers_state = "done",
            speakers = names.Skip(1).Select((name, i) => new { id = i + 1, name, count = 3 }),
            utterances, file,
            loudness = Enumerable.Range(0, 1000).Select(i => .25 + .6 * Math.Abs(Math.Sin(i * .173) * Math.Cos(i * .061))).ToArray(),
            minutes = new
            {
                state = "done", provider = "ollama", model = "m", place = "local", address = "", waiting = 0, held = 0, complete = true,
                error = (object?)null, retry_s = (object?)null, updated_s = Length, usage = new { requests = 1, tokens_in = 1, tokens_out = 1, cost_usd = 0 },
            },
            minutes_items = new[]
            {
                Item("Q1", "question", "Хватит ли розеток у стены?", 6),
                Item("Q2", "question", "Печатаем двести каталогов, как в прошлом году?", 10),
                Item("A1", "action", "Встретить машину со стендом", 5, 3, "четверг"),
                Item("A2", "action", "Прислать номер водителя", 6, 2, "после звонка"),
                Item("A3", "action", "Написать площадке про розетки и свет", 8, 1, "сегодня"),
                Item("D1", "decision", "Монтаж в четверг в два часа", 3),
            },
        };
    }

    private static double Seconds(string at) => at.Split(':').Aggregate(0.0, (sum, part) => sum * 60 + double.Parse(part));

    /// <summary>A voice-like tone during the words of the chosen speakers, silence elsewhere.</summary>
    internal static void WriteWave(string path, int rate, int channels, Func<int?, bool> heard)
    {
        var samples = rate * Length;
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("RIFF"u8);
        writer.Write(36 + samples * channels * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)channels);
        writer.Write(rate);
        writer.Write(rate * channels * 2);
        writer.Write((short)(channels * 2));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples * channels * 2);
        var spans = Lines.Where(line => heard(line.Speaker)).Select(line => (From: Seconds(line.At), Pitch: 110 + 30 * (line.Speaker ?? 2))).ToArray();
        for (var i = 0; i < samples; i++)
        {
            var t = (double)i / rate;
            var value = 0.0;
            foreach (var (from, pitch) in spans)
                if (t >= from && t < from + 6)
                {
                    var syllables = .5 + .5 * Math.Sin(2 * Math.PI * 4 * (t - from));
                    value = syllables * (Math.Sin(2 * Math.PI * pitch * t) + .5 * Math.Sin(4 * Math.PI * pitch * t)) * 5000;
                }
            for (var c = 0; c < channels; c++) writer.Write((short)value);
        }
    }

    private void Save(string name, bool includeZoom = false)
    {
        window.UpdateLayout();
        var root = (FrameworkElement)window.Content;
        if (includeZoom && System.Windows.Documents.AdornerLayer.GetAdornerLayer(window.Player.Garden) is { } layer
            && VisualTreeHelper.GetParent(layer) is FrameworkElement decorated)
            root = decorated;
        var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        var bitmap = new RenderTargetBitmap((int)(root.ActualWidth * scale), (int)(root.ActualHeight * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        using (var context = back.RenderOpen())
            context.DrawRectangle(window.Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        bitmap.Render(back);
        bitmap.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(shots!, name));
        png.Save(file);
    }

    /// <summary>Answers every command with yes and passes on what the page says.</summary>
    private sealed class DemoCore : ICoreChannel
    {
        private readonly Channel<string> lines = Channel.CreateUnbounded<string>();

        public void Say(object message) => lines.Writer.TryWrite(JsonSerializer.Serialize(message));

        public IAsyncEnumerable<string> ReadAsync() => lines.Reader.ReadAllAsync();

        public Task SendAsync(string line)
        {
            var id = JsonDocument.Parse(line).RootElement.GetProperty("id").GetInt32();
            lines.Writer.TryWrite($$"""{"type":"reply","id":{{id}},"ok":true,"changed":false}""");
            return Task.CompletedTask;
        }

        public Task<EventError?> FailureAsync() => Task.FromResult<EventError?>(null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
