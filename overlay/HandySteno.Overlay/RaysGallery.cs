using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace HandySteno.Overlay;

/// <summary>
/// Every kind of the sign of rays on one page, to compare with the mock-ups: handy-steno.cmd --demo --rays.
/// With --shots folder it saves a picture and a count of frames there and closes. Speakers are invented.
/// </summary>
internal sealed class RaysGallery : Window
{
    private static readonly RaySpeakerPart[] Talk = [new(1, .34), new(0, .22), new(2, .18), new(1, .12), new(3, .14)];
    private readonly List<(RaySign Sign, RaySignState State)> working = [];
    private readonly DispatcherTimer second = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer voice = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly TextBlock frames = Small(""), reason = Small("");
    private readonly RaySign changing, opening, sounding;
    private readonly string? shots;
    private long counted;
    private int form;

    public RaysGallery(string? shots)
    {
        this.shots = shots;
        Title = "Ромашка — знаки из лучей";
        Width = 1000;
        Height = 860;
        if (shots != null) SizeToContent = SizeToContent.Height; // The whole page in one picture.
        SetResourceReference(BackgroundProperty, "Surface");
        SetResourceReference(ForegroundProperty, "Ink");
        FontFamily = BusyGarden.Wpf.Fonts.Text;
        this.Sized("TextSize");

        var page = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        page.Children.Add(new TextBlock { Text = "Знаки из лучей", FontWeight = FontWeights.SemiBold }.Sized("PageSize"));
        page.Children.Add(Small("Выдуманные говорящие. Движется только то, что работает или звучит: на паузе знак не рисуется."));

        var list = Row("Список записей");
        Add(list, "Ромашка", 48, new());
        Add(list, "Ждёт очереди", 48, new() { Count = 48, Progress = 0 });
        Add(list, "Распознаётся, 40 %", 48, new() { Count = 48, Progress = .4, Working = true });
        Add(list, "Остановлено", 48, new() { Count = 48, Progress = .4 });
        Add(list, "Готово, по говорящим", 48, new() { Count = 48, Speakers = Talk });
        Add(list, "Не распозналось", 48, new() { Count = 48, Failed = true });
        Add(list, "Проект из трёх", 60, new() { Count = 48, Speakers = Talk }).Number = 3;
        Cover(list, "Звонок, знак записи", RaySignForm.Phone);
        Cover(list, "Видео распознаётся", RaySignForm.Camera, .3);
        page.Children.Add(list);

        var kinds = Row("Значки: звонок, видео, звук, проект");
        Add(kinds, "Звонок", 40, new() { Form = RaySignForm.Phone, Count = 12 });
        Add(kinds, "Видео", 40, new() { Form = RaySignForm.Camera, Count = 12 });
        Add(kinds, "Звук", 40, new() { Form = RaySignForm.Speaker, Count = 12 });
        Add(kinds, "Проект", 40, new() { Form = RaySignForm.Project, Count = 12 });
        Add(kinds, "Видео, 48 лучей", 56, new() { Form = RaySignForm.Camera, Count = 48 });
        page.Children.Add(kinds);

        var open = Row("Открытие файла: 72 луча");
        opening = Add(open, "Распознаётся, 65 %", 150, new() { Count = 72, Progress = .65, Working = true });
        Add(open, "Готово, собрано в знак", 150, new() { Count = 72, Speakers = Talk, Gather = true });
        sounding = Add(open, "Звучит", 150, new() { Speakers = Talk });
        changing = Add(open, "Перестроение", 150, new() { Count = 12 });
        page.Children.Add(open);

        var flowers = Row("Цветочки у реплик: половина и вся реплика");
        foreach (var bloom in Enum.GetValues<RayBloom>())
        foreach (var heard in new[] { 0, .5, 1 })
            Add(flowers, $"{BloomName(bloom)}, {heard:P0}", 40,
                new() { Form = RaySignForm.Flower, Count = 18, Bloom = bloom, Progress = heard, Speakers = [new(2, 1)] });
        page.Children.Add(flowers);

        var menu = Row("Значки меню: 48 лучей, хвост цвета знака");
        foreach (var size in new[] { 20, 48 })
        foreach (var icon in BusyGarden.Motion.Data.Icons.All)
            menu.Children.Add(new MenuIconView { Icon = icon.Id, Width = size, Height = size, Margin = new Thickness(10), ToolTip = icon.Name });
        page.Children.Add(menu);
        var morph = Row("Значок меню становится знаком: хвост ведёт");
        foreach (var icon in new[] { "settings", "record" })
        foreach (var p in new[] { 0, .25, .5, .75, 1 })
            morph.Children.Add(new FlightSign { Icon = icon, Morph = p, Width = 48, Height = 48, Margin = new Thickness(10) });
        page.Children.Add(morph);

        var icons = Row("Значок программы на тёмной и светлой панели задач: все цвета, 16, 24 и 32 px");
        foreach (var dark in new[] { true, false })
        foreach (var colors in Palettes.Choices.Select(pair => dark ? (pair.Icon.First, pair.Icon.Second) : pair.Sign(dark: false)))
        {
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 0, 10), Background = App.Brush(dark ? 0xff202020 : 0xffeeeeee) };
            foreach (var size in new[] { 16, 24, 32 })
            {
                var drawing = new DrawingVisual();
                using (var canvas = drawing.RenderOpen()) AppIcon.Draw(canvas, size, BusyGarden.Wpf.Theme.Color(colors.Item1), BusyGarden.Wpf.Theme.Color(colors.Item2));
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(drawing);
                bar.Children.Add(new Image { Source = bitmap, Width = size, Height = size, Margin = new Thickness(10) });
            }
            icons.Children.Add(bar);
        }
        page.Children.Add(icons);

        var buttons = new WrapPanel { Margin = new Thickness(-10, 12, 0, 0) };
        buttons.Children.Add(Button("Перестроить", Reshape));
        buttons.Children.Add(Button("Ход работы заново", Restart));
        buttons.Children.Add(Button("Пауза", Pause));
        buttons.Children.Add(Button("Говорить", Speak));
        buttons.Children.Add(Button("Компьютер не успевает", Slow));
        var animation = new CheckBox { Content = "Анимация", IsChecked = RayMotion.Current.User, Margin = new Thickness(10, 8, 0, 0) };
        animation.Click += (_, _) => RayMotion.Current.User = animation.IsChecked == true; // Only for this page, not saved.
        buttons.Children.Add(animation);
        page.Children.Add(buttons);
        page.Children.Add(reason);
        page.Children.Add(frames);
        Content = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        RayMotion.Current.Changed += DrawReason;
        DrawReason();
        second.Tick += (_, _) => CountFrames();
        voice.Tick += (_, _) => sounding.Push(.4 + .6 * Math.Abs(Math.Sin(Environment.TickCount64 / 180.0)));
        Loaded += async (_, _) =>
        {
            second.Start();
            if (shots != null) await Shoot(shots);
        };
        Closed += (_, _) =>
        {
            RayMotion.Current.Changed -= DrawReason;
            second.Stop();
            voice.Stop();
        };
    }

    private static string BloomName(RayBloom bloom) => bloom switch
    {
        RayBloom.Ray => "Лучи",
        RayBloom.Bud => "Бутон",
        _ => "Краска",
    };

    private static TextBlock Small(string text) => new TextBlock
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
    }.Sized("NoteSize").Muted();

    private static WrapPanel Row(string title)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 18, 0, 0) };
        row.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Width = 940, Margin = new Thickness(0, 0, 0, 6) }.Sized("SectionSize"));
        return row;
    }

    private RaySign Add(Panel row, string name, double size, RaySignState state)
    {
        var sign = new RaySign { Width = size, Height = size, State = state, HorizontalAlignment = HorizontalAlignment.Center };
        var cell = new StackPanel { Width = Math.Max(size, 96) + 12, Margin = new Thickness(0, 0, 8, 8) };
        cell.Children.Add(sign);
        cell.Children.Add(new TextBlock { Text = name, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap }.Sized("NoteSize").Muted());
        row.Children.Add(cell);
        if (state.Working) working.Add((sign, state));
        return sign;
    }

    // A recording in the list: the ring of the sign with its kind inside, as in recording-window.html.
    private void Cover(Panel row, string name, RaySignForm kind, double? progress = null)
    {
        var ring = Add(row, name, 60, new() { Count = progress == null ? 24 : 48, Progress = progress, Working = progress != null,
            Speakers = progress == null ? Talk : null });
        var cell = (StackPanel)ring.Parent;
        cell.Children.Remove(ring);
        var cover = new Grid { Width = 60, Height = 60 };
        cover.Children.Add(ring);
        cover.Children.Add(new RaySign { Width = 24, Height = 24, State = new() { Form = kind, Count = 12, Quiet = true } });
        cell.Children.Insert(0, cover);
    }

    private static Button Button(string text, Action click)
    {
        var button = new Button { Content = text };
        button.Click += (_, _) => click();
        return button;
    }

    private void Reshape()
    {
        RaySignForm[] forms = [RaySignForm.Ring, RaySignForm.Phone, RaySignForm.Camera, RaySignForm.Speaker, RaySignForm.Project];
        form = (form + 1) % forms.Length;
        changing.State = changing.State with { Form = forms[form] };
        changing.Number = forms[form] == RaySignForm.Project ? 3 : null;
    }

    // Invented stages, uneven as real ones, then the speakers.
    private async void Restart()
    {
        var steps = new[] { 0, .12, .35, .35, .52, .7, .85, .93, 1 };
        foreach (var step in steps)
        {
            opening.State = new RaySignState { Count = 72, Progress = step, Working = true };
            await Task.Delay(700);
        }
        opening.State = new RaySignState { Count = 72, Speakers = Talk, Gather = true };
    }

    private void Pause()
    {
        foreach (var (sign, state) in working)
            sign.State = sign.State.Working ? sign.State with { Working = false } : state;
    }

    private void Speak()
    {
        if (voice.IsEnabled) voice.Stop();
        else voice.Start();
    }

    private static void Slow() => RayMotion.Current.Load = (RayLoad)(((int)RayMotion.Current.Load + 1) % 3);

    private void DrawReason() => reason.Text = RayMotion.Current.Reason ?? "Всё движется.";

    private void CountFrames()
    {
        var now = RaySign.Frames;
        frames.Text = $"Кадров за секунду: {now - counted}. Знаков в движении: {RaySign.Running}.";
        counted = now;
    }

    private async Task Shoot(string folder)
    {
        Directory.CreateDirectory(folder);
        var theme = Environment.GetEnvironmentVariable("HANDY_STENO_THEME") is { Length: > 0 } named ? named
            : ((App)Application.Current).Dark ? "dark" : "light";
        await Task.Delay(400);
        sounding.Push(1);
        await Task.Delay(60);
        Save(Path.Combine(folder, $"rays-{theme}.png"));
        // Mid-change: the sign flies from the ring to the phone.
        Reshape();
        await Task.Delay(350);
        Save(Path.Combine(folder, $"rays-{theme}-moving.png"));

        // Frames with work going on, then with everything paused.
        await Task.Delay(1500);
        var before = RaySign.Frames;
        await Task.Delay(2000);
        var busy = RaySign.Frames - before;
        Pause();
        await Task.Delay(1500); // The voice calms down, the change of shape ends.
        before = RaySign.Frames;
        var running = RaySign.Running;
        await Task.Delay(2000);
        var still = RaySign.Frames - before;
        await File.WriteAllTextAsync(Path.Combine(folder, $"frames-{theme}.txt"),
            $"Работа идёт: {busy} кадров за 2 с.\nВсё на паузе: {still} кадров за 2 с, знаков в движении: {running}.\n");
        Close();
    }

    private void Save(string path)
    {
        var root = (FrameworkElement)Content;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var bitmap = new RenderTargetBitmap((int)(root.ActualWidth * scale), (int)(root.ActualHeight * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        using (var context = back.RenderOpen())
            context.DrawRectangle(Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        bitmap.Render(back);
        bitmap.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        png.Save(file);
    }
}

internal static class GalleryText
{
    public static TextBlock Muted(this TextBlock text)
    {
        text.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return text;
    }
}
