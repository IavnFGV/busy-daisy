using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BusyGarden.Support;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>
/// The player in the window of a recording, without the core: handy-steno.cmd --demo --player.
/// The call, its words and its sound are invented: tones are written to a temporary folder.
/// With --shots folder it goes through the states, saves pictures there and closes.
/// </summary>
internal sealed partial class PlayerDemo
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
    private string framesFolder = "";
    private DemoFrame[] frames = [];
    private CallClient client = null!;
    private Listening listening = null!;
    private MinutesWindow window = null!;

    private sealed record DemoFrame(string File, double At, bool Cover);

    public PlayerDemo(string? shots) => this.shots = shots;

    public async void Start()
    {
        Directory.CreateDirectory(root);
        var call = Folder("20261217-113000-call");
        WriteWave(Path.Combine(call, "mic.wav"), 16000, 1, speaker => speaker == 0);
        WriteWave(Path.Combine(call, "system.wav"), 16000, 1, speaker => speaker != 0);
        framesFolder = Folder("20261217-113000-video-frames");
        File.Copy(Path.Combine(call, "mic.wav"), Path.Combine(framesFolder, "mic.wav"), overwrite: true);
        File.Copy(Path.Combine(call, "system.wav"), Path.Combine(framesFolder, "system.wav"), overwrite: true);
        frames = WriteFrames(framesFolder);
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
        if (Array.IndexOf(args, "--breeze-bench") is var benchAt and >= 0 && benchAt + 1 < args.Length)
        {
            await new BreezeBench(window).Run(args[benchAt + 1]);
            window.CloseForGood();
            Application.Current.Shutdown();
            return;
        }
        if (Array.IndexOf(args, "--speed-check") is var speedAt and >= 0)
        {
            try { await CheckSpeed(call, speedAt + 1 < args.Length && File.Exists(args[speedAt + 1]) ? args[speedAt + 1] : null); }
            catch (Exception error) { log.AppendLine("Сбой: " + error); Environment.ExitCode = 1; }
            if (shots != null)
            {
                Directory.CreateDirectory(shots);
                await File.WriteAllTextAsync(Path.Combine(shots, "speed.txt"), log.ToString());
            }
            window.CloseForGood();
            Application.Current.Shutdown(Environment.ExitCode);
            return;
        }
        if (shots != null && args.Contains("--minutes-view-check"))
        {
            try { await CheckMinutesView(); }
            catch (Exception error) { log.AppendLine("Сбой: " + error); Environment.ExitCode = 1; }
            await File.WriteAllTextAsync(Path.Combine(shots, "minutes-view.txt"), log.ToString());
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

    /// <summary>Another speed while it sounds: the place must go on, without a stop and a new start.</summary>
    /// <param name="film">A video of a minute or longer, if there is one: its picture must stay with the sound.</param>
    private async Task CheckSpeed(string call, string? film)
    {
        var wave = Path.Combine(root, "лекция.wav");
        WriteWave(wave, 44100, 2, _ => true);
        var starts = 0;
        listening.PlayingStarted += () => starts++;
        var failed = false;
        foreach (var kind in film == null ? new[] { "Звонок", "Файл" } : ["Видео"])
        {
            await Open(kind == "Звонок" ? call : Folder("20261217-120000-" + (film == null ? "file" : "film")), film ?? (kind == "Файл" ? wave : null));
            if (film != null) core.Say(new { type = "session", session = new { kind = "video", title = "Проверка" } });
            await Task.Delay(500);
            if (film != null) listening.OpenVideo();
            listening.Go(20);
            listening.Play();
            await Task.Delay(film == null ? 2000 : 6000);
            starts = 0;
            for (var press = 0; press < 6; press++)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var (from, last, moved, still, back, apart) = (listening.Position, listening.Position, 0.0, 0.0, 0.0, 0.0);
                if (press > 0) listening.NextSpeed(); // The first time shows the usual step of the clock.
                var busy = watch.Elapsed.TotalMilliseconds;
                while (watch.ElapsedMilliseconds < (film == null ? 1500 : 3000))
                {
                    await Task.Delay(5);
                    var (at, now) = (listening.Position, watch.Elapsed.TotalMilliseconds);
                    back = Math.Max(back, last - at);
                    if (at > last) (last, moved) = (at, now);
                    still = Math.Max(still, now - moved);
                    if (film != null && now > 1500) apart = Math.Max(apart, Math.Abs(listening.Media.Position - at) / listening.Speed);
                }
                log.AppendLine($"{kind} {listening.Speed}: нажатие {busy:0} мс, место стояло {still:0} мс, назад {back * 1000:0} мс, " +
                               $"прошло {last - from:0.00} с за {watch.Elapsed.TotalSeconds:0.00} с, пусков {starts}" +
                               (film == null ? "" : $", картинка {(listening.Media.Playing ? "идёт" : "стоит")}, расходится не больше {apart * 1000:0} мс"));
                failed |= !listening.Playing || starts > 0 || back > .05 || still > 150 || film != null && (apart > .12 || !listening.Media.Playing);
            }
            listening.Pause();
        }
        if (failed) throw new InvalidOperationException("Смена скорости прерывает звук");
    }

    private async Task CheckVideo(string call, string source)
    {
        void Check(bool success, string name)
        {
            log.AppendLine($"{name}: {success}");
            if (!success && Speech.Russian) throw new InvalidOperationException(name);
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

        await ShootFrames(theme);
    }

    private async Task ShootFrames(string theme)
    {
        var garden = window.Player.Garden;
        window.Width = 1180;
        await Task.Delay(150);
        await Open(framesFolder, null);
        for (var wait = 0; wait < 60 && (!listening.HasVideo || client.Frames is not { Count: 10 }); wait++) await Task.Delay(50);
        Expect(listening.HasVideo && client.Frames is { Count: 10 }, "Видео с кадрами открыто");
        await Task.Delay(250);

        foreach (var at in new[] { 13d, 43, 76 })
        {
            listening.Go(at);
            await WaitPreview(at);
            Save($"player-{theme}-frames-button-{at:0}.png");
            log.AppendLine($"Кадры {CallTime.Format(at)}: кнопка {window.Player.FramePreviewState}");
            Expect(window.Player.FramePreviewState == "кадр", $"Превью кадра на {CallTime.Format(at)}");
        }

        await ShowPointerFrameAt(43);
        Save($"player-{theme}-frames-hover.png", includeZoom: true);
        log.AppendLine($"Карточка мыши: {garden.FrameCardReady}");
        Expect(garden.FrameCardReady, "Карточка над указателем");

        garden.ResetZoom();
        garden.ShowZoomForShot(13, 20, frozen: false);
        await ShowPointerFrameAt(13, resetZoom: false);
        Save($"player-{theme}-frames-hover-loupe.png", includeZoom: true);
        log.AppendLine($"Карточка над лупой: {garden.FrameCardReady}");
        Expect(garden.FrameCardReady, "Карточка над лупой");
        garden.ResetZoom();
        garden.HideFrameForShot();

        window.Activate();
        window.Player.Seek.Focus();
        var focused = window.Player.Seek.IsKeyboardFocusWithin;
        listening.Go(43);
        await WaitCard();
        Save($"player-{theme}-frames-focus.png", includeZoom: true);
        log.AppendLine($"Фокус шкалы: {focused}, {Keyboard.FocusedElement?.GetType().Name}, карточка {garden.FrameCardReady}");
        Expect(focused && garden.FrameCardReady, "Шкала в фокусе клавиатуры");
        listening.Go(52);
        await WaitCard();
        Save($"player-{theme}-frames-focus-moved.png", includeZoom: true);
        log.AppendLine($"Карточка фокуса после перемотки: {garden.FrameCardReady}");
        Expect(garden.FrameCardReady, "Карточка фокуса следует за местом");
        window.Player.PlayButton.Focus();
        await Task.Delay(150);
        log.AppendLine($"Карточка после ухода фокуса: {garden.FrameCardReady}");
        Expect(!garden.FrameCardReady, "Фокус ушёл — карточка скрыта");

        foreach (var width in new[] { 372, 420, 900 })
        {
            garden.ResetZoom();
            window.Player.Width = width;
            await Task.Delay(150);
            await ShowPointerFrameAt(93, resetZoom: false);
            Save($"player-{theme}-frames-width-{width}.png", includeZoom: true);
            log.AppendLine($"Ширина {width}: карточка {garden.FrameCardReady}, кнопка {window.Player.FramePreviewState}");
            Expect(garden.FrameCardReady, $"Карточка на ширине {width}");
        }
        window.Player.ClearValue(FrameworkElement.WidthProperty);
        await Task.Delay(150);
        garden.HideFrameForShot();

        await File.WriteAllTextAsync(Path.Combine(framesFolder, "frames", "frame-broken.jpg"), "not a jpeg");
        SendFrames(("frames/frame-broken.jpg", 0, false), ("frames/frame-missing.jpg", 60, false));
        await Task.Delay(200);
        listening.Go(13);
        await WaitNoPreview();
        garden.ShowPointerFrameForShot(new Point(garden.TimeX(13), 96), 13);
        await Task.Delay(350);
        listening.Play();
        await Task.Delay(300);
        Save($"player-{theme}-frames-broken.png");
        log.AppendLine($"Битый кадр: кнопка {window.Player.FramePreviewState}, карточка {garden.FrameCardReady}, играет {listening.Playing}");
        Expect(window.Player.FramePreviewState == "надпись" && !garden.FrameCardReady && listening.Playing, "Битый кадр не ломает плеер");
        listening.Pause();
        garden.HideFrameForShot();
        listening.Go(60);
        await WaitNoPreview();
        log.AppendLine($"Пропавший кадр: кнопка {window.Player.FramePreviewState}");
        Expect(window.Player.FramePreviewState == "надпись", "Пропавший кадр оставляет надпись");

        SendFrames();
        await Task.Delay(200);
        listening.Go(43);
        await WaitNoPreview();
        log.AppendLine($"Без кадров: кнопка {window.Player.FramePreviewState}");
        Expect(window.Player.FramePreviewState == "надпись", "Без кадров кнопка прежняя");
        SendFrames(frames.Select(f => (f.File, f.At, f.Cover)).ToArray());
        await Task.Delay(200);
        listening.Go(43);
        await WaitPreview(43);
        Expect(window.Player.FramePreviewState == "кадр", "Кадры вернулись");

        var motion = RayMotion.Current.User;
        try
        {
            RayMotion.Current.User = false;
            await Task.Delay(150);
            await ShowPointerFrameAt(43);
            Save($"player-{theme}-frames-still-hover.png", includeZoom: true);
            log.AppendLine($"Без анимации, карточка мыши: {garden.FrameCardReady}");
            Expect(garden.FrameCardReady, "Карточка без анимации");
            garden.HideFrameForShot();
            window.Activate();
            window.Player.Seek.Focus();
            await WaitCard();
            Save($"player-{theme}-frames-still-focus.png", includeZoom: true);
            Expect(garden.FrameCardReady, "Карточка фокуса без анимации");
            window.Player.PlayButton.Focus();
        }
        finally
        {
            RayMotion.Current.User = motion;
            garden.ResetZoom();
            garden.HideAllFrames();
        }
    }

    private async Task WaitPreview(double time)
    {
        for (var wait = 0; wait < 80 && !window.Player.FramePreviewReadyAt(time); wait++) await Task.Delay(50);
        window.UpdateLayout();
        await Task.Delay(100);
    }

    private async Task WaitNoPreview()
    {
        for (var wait = 0; wait < 80 && window.Player.FramePreviewState != "надпись"; wait++) await Task.Delay(50);
        window.UpdateLayout();
        await Task.Delay(100);
    }

    private async Task ShowPointerFrameAt(double time, bool resetZoom = true)
    {
        var garden = window.Player.Garden;
        if (resetZoom) garden.ResetZoom();
        garden.ShowPointerFrameForShot(new Point(garden.TimeX(time), 96), time);
        await WaitCard();
    }

    private async Task WaitCard()
    {
        var garden = window.Player.Garden;
        for (var wait = 0; wait < 80 && !garden.FrameCardReady; wait++) await Task.Delay(50);
        window.UpdateLayout();
        await Task.Delay(120);
    }

    private void SendFrames(params (string File, double At, bool Cover)[] items)
    {
        core.Say(new
        {
            type = "session",
            session = new { frames = items.Select(f => new { file = f.File, at_s = f.At, cover = f.Cover }).ToArray() },
        });
    }

    private void Expect(bool ok, string what)
    {
        log.AppendLine($"{what}: {(ok ? "да" : "нет")}");
        if (!ok) throw new InvalidOperationException(what);
    }

    private static DemoFrame[] WriteFrames(string folder)
    {
        var directory = Path.Combine(folder, "frames");
        Directory.CreateDirectory(directory);
        double[] times = [0, 10, 20, 30, 43, 55, 65, 76, 86, 92];
        var result = new DemoFrame[times.Length];
        for (var i = 0; i < times.Length; i++)
        {
            var file = $"frames/frame-{i:00}.jpg";
            WriteFrame(Path.Combine(directory, $"frame-{i:00}.jpg"), i, times[i]);
            result[i] = new DemoFrame(file, times[i], i == 1);
        }
        return result;
    }

    private static void WriteFrame(string path, int index, double at)
    {
        (Color From, Color To)[] palette =
        [
            (Color.FromRgb(0x23, 0x3b, 0x5c), Color.FromRgb(0x5a, 0x8a, 0xb8)),
            (Color.FromRgb(0x2a, 0x4a, 0x40), Color.FromRgb(0x66, 0xa8, 0x8e)),
            (Color.FromRgb(0x4a, 0x3a, 0x22), Color.FromRgb(0xa8, 0x86, 0x4a)),
            (Color.FromRgb(0x4b, 0x2a, 0x36), Color.FromRgb(0xa0, 0x5a, 0x76)),
            (Color.FromRgb(0x2a, 0x33, 0x55), Color.FromRgb(0x70, 0x7e, 0xc0)),
            (Color.FromRgb(0x3c, 0x46, 0x22), Color.FromRgb(0x8c, 0xa0, 0x52)),
            (Color.FromRgb(0x4a, 0x2a, 0x22), Color.FromRgb(0xb0, 0x6a, 0x4a)),
            (Color.FromRgb(0x22, 0x42, 0x4c), Color.FromRgb(0x52, 0x96, 0xa8)),
            (Color.FromRgb(0x3a, 0x2a, 0x52), Color.FromRgb(0x82, 0x64, 0xb8)),
            (Color.FromRgb(0x2c, 0x2c, 0x34), Color.FromRgb(0x7a, 0x7a, 0x90)),
        ];
        var (from, to) = palette[index % palette.Length];
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(from, to, 35), null, new Rect(0, 0, 320, 180));
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x55, 0xff, 0xff, 0xff)), null,
                new Point(64 + index * 24, 62 + index % 3 * 14), 34, 34);
            dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0xff, 0xff, 0xff)), 3),
                new Rect(16, 16, 288, 148));
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0xB0, 0x12, 0x14, 0x18)), null, new Rect(0, 132, 320, 48));
            var ru = CultureInfo.GetCultureInfo("ru-RU");
            var time = new FormattedText(CallTime.Format(at), ru, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 28, Brushes.White, 1);
            dc.DrawText(time, new Point(20, 136));
            var label = new FormattedText($"Кадр {index + 1}", ru, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 15,
                new SolidColorBrush(Color.FromArgb(0xDD, 0xff, 0xff, 0xff)), 1);
            dc.DrawText(label, new Point(208, 149));
        }
        var bitmap = new RenderTargetBitmap(320, 180, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        var jpeg = new JpegBitmapEncoder { QualityLevel = 88 };
        jpeg.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        jpeg.Save(file);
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
        var own = string.Equals(folder, framesFolder, StringComparison.OrdinalIgnoreCase) ? frames : null;
        core.Say(new { type = "session_started", session = Session(folder, source, own) });
        await Shown(Path.GetFileName(folder));
    }

    /// <summary>Waits for the client to take the recording, then shows it as the window does after «Открыть».</summary>
    private async Task Shown(string id)
    {
        while (client.Id != id) await Task.Delay(50);
        window.Open(calls: false);
    }

    private static object Session(string folder, string? source = null, DemoFrame[]? frameList = null)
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
        object Item(string id, string kind, string text, int utterance, int? owner = null, string? due = null, string? answer = null, string? summary = null) => new
        {
            id, kind, text, utterance, offset = 0, speaker = Lines[utterance - 1].Speaker, label = names[Lines[utterance - 1].Speaker ?? 0],
            owner = owner is { } o ? new { speaker = o, label = names[o] } : null, due, answer = answer == null ? null : new { text = answer }, cancelled = (object?)null, summary,
        };
        return new
        {
            id = Path.GetFileName(folder), folder, past = true, phase = "done", elapsed_s = Length, speakers_state = "done",
            kind = frameList != null ? "video" : null,
            frames = frameList?.Select(f => (object)new { file = f.File, at_s = f.At, cover = f.Cover }).ToArray(),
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
                Item("T1", "topic", "Подготовка стенда к выставке", 1, summary: "Договорились о дне монтажа и о том, кто встречает машину. Про розетки спросят у площадки."),
                Item("Q1", "question", "В какой день привезут стенд?", 1, answer: "В четверг утром, перевозчик подтвердил"),
                Item("D1", "decision", "Монтаж в четверг в два часа", 3),
                Item("A1", "action", "Встретить машину со стендом", 5, 3, "четверг"),
                Item("A2", "action", "Прислать номер водителя", 6, 2, "после звонка"),
                Item("Q2", "question", "Хватит ли розеток у стены?", 6),
                Item("P1", "point", "В прошлый раз интернета не было полдня", 9),
                Item("T2", "topic", "Каталоги", 10, summary: "Успели только спросить, сколько печатать."),
                Item("Q3", "question", "Печатаем двести каталогов, как в прошлом году?", 10),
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
