using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HandySteno.Client;

namespace HandySteno.Overlay;

internal sealed class GardenDemo : Window
{
    private readonly StackPanel page = new() { Margin = new Thickness(12) };
    private readonly ComboBox scenario = new() { ItemsSource = new[] { "Обычная запись", "Тесные голоса", "Семь собеседников", "Тишина", "Звонок прервал работу", "Файл в облаке", "Ошибка", "Готовая запись", "Разобрать, кто говорит" }, SelectedIndex = 0 };
    private readonly CheckBox speakers = new() { Content = "Собеседники", IsChecked = true };
    private readonly ContentControl host = new();
    private GardenStrip strip = new();
    private TextBlock? zoomHint;
    private CancellationTokenSource? run;
    private readonly string? shots;
    private bool noAnimation;
    private readonly ComboBox widths, theme;
    private readonly CheckBox animation;
    private static readonly int[] ShotWidths = [372, 420, 900];

    public GardenDemo(string? shots)
    {
        this.shots = shots;
        Title = "Стенограф — грядка";
        WindowFrame.Follow(this);
        Width = 420;
        SizeToContent = SizeToContent.Height;
        SetResourceReference(BackgroundProperty, "Surface");
        SetResourceReference(ForegroundProperty, "Ink");
        var controls = new WrapPanel();
        var restart = new Button { Content = "Заново", Margin = new Thickness(4) };
        restart.Click += (_, _) => Restart();
        widths = new ComboBox { ItemsSource = new[] { 372, 420, 900 }, SelectedIndex = 1, Margin = new Thickness(4) };
        widths.SelectionChanged += (_, _) => Width = (int)widths.SelectedItem;
        theme = new ComboBox { ItemsSource = new[] { "Светлая", "Тёмная" }, SelectedIndex = ((App)Application.Current).Dark ? 1 : 0, Margin = new Thickness(4) };
        theme.SelectionChanged += (_, _) => ((App)Application.Current).ChooseTheme(theme.SelectedIndex == 1 ? "dark" : "light");
        controls.Children.Add(restart);
        controls.Children.Add(widths);
        controls.Children.Add(theme);
        animation = new CheckBox { Content = "Анимация", IsChecked = RayMotion.Current.User, Margin = new Thickness(4) };
        animation.Click += (_, _) => RayMotion.Current.User = animation.IsChecked == true;
        controls.Children.Add(animation);
        page.Children.Add(scenario);
        page.Children.Add(controls);
        page.Children.Add(host);
        page.Children.Add(speakers);
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        page.Children.Add(hint);
        zoomHint = hint;
        Content = new Border { Child = page };
        speakers.Click += (_, _) => strip.ShowSpeakers = speakers.IsChecked == true;
        scenario.SelectionChanged += (_, _) => { if (IsLoaded && shots == null) Restart(); };
        Loaded += async (_, _) =>
        {
            if (shots == null) Restart();
            else
            {
                Directory.CreateDirectory(shots);
                var app = (App)Application.Current;
                string? original = app.Options.Theme;
                for (int i = 0; i < scenario.Items.Count; i++)
                {
                    scenario.SelectedIndex = i;
                    await Play(i, CancellationToken.None);
                    await Task.Delay(100);
                    for (int wait = 0; strip.IsMoving && wait < 200; wait++) await Task.Delay(100);
                    Capture(i, "final");
                }
                // Without animation the final state must be there as soon as the data is.
                bool user = RayMotion.Current.User;
                RayMotion.Current.User = false;
                animation.IsChecked = false;
                noAnimation = true;
                for (int i = 0; i < scenario.Items.Count; i++)
                {
                    scenario.SelectedIndex = i;
                    await Play(i, CancellationToken.None);
                    Capture(i, "final");
                }
                noAnimation = false;
                RayMotion.Current.User = user;
                animation.IsChecked = user;
                app.ChooseTheme(original);
                Close();
            }
        };
        Closed += (_, _) => run?.Cancel();
    }

    private async void Restart()
    {
        run?.Cancel();
        run = new CancellationTokenSource();
        try { await Play(scenario.SelectedIndex, run.Token); }
        catch (OperationCanceledException) { }
    }

    private async Task Play(int mode, CancellationToken token)
    {
        strip = new GardenStrip { ShowSpeakers = speakers.IsChecked == true };
        host.Content = strip;
        if (zoomHint != null)
        {
            zoomHint.Text = strip.ZoomHint;
            strip.ZoomChanged += () => zoomHint.Text = strip.ZoomHint;
        }
        strip.ZoomSeek = time => { strip.PlaybackTime = time; strip.RefreshZoomPosition(); };
        const double duration = 240;
        if (mode == 7)
        {
            strip.ShowReady(Enumerable.Range(0, 1000).Select(i => .1 + .6 * Math.Abs(Math.Sin(i * .12))).ToArray(),
                [new WorkSpeakerPiece(0, 30, 1, null, WorkSigns.Sure), new WorkSpeakerPiece(30, 90, 7, null, WorkSigns.Sure)], duration);
            return;
        }
        if (mode == 8)
        {
            // A ready recording, then «Разобрать, кто говорит»: pieces come in the pace of the core, then the revise.
            strip.ShowReady(Enumerable.Range(0, 1000).Select(i => .1 + .6 * Math.Abs(Math.Sin(i * .12))).ToArray(), [], duration);
            await Task.Delay(800, token);
            string[] signs = [WorkSigns.Sure, WorkSigns.Weak, WorkSigns.Unknown, WorkSigns.Overlap, WorkSigns.Manual];
            var all = new List<WorkSpeakerPiece>();
            for (int step = 0; step < 10; step++)
            {
                await Task.Delay(400, token);
                string sign = signs[step % signs.Length];
                var piece = new WorkSpeakerPiece(duration * step / 10, duration * (step + 1) / 10,
                    sign is WorkSigns.Unknown or WorkSigns.Overlap ? null : step % 3 + 1, sign == WorkSigns.Overlap ? [1, 2] : null, sign);
                all.Add(piece);
                strip.AddSpeakers([piece]);
                if (shots != null && !noAnimation && step == 6) Capture(mode, "working");
            }
            await Task.Delay(600, token);
            // The final pass changes three signs: the gardener walks to each, thinks and replants.
            all[0] = all[0] with { Sign = WorkSigns.Weak };
            all[2] = all[2] with { Speaker = 2, Sign = WorkSigns.Sure };
            all[6] = all[6] with { Speaker = 3 };
            strip.Revise(all);
            if (shots != null && !noAnimation && Environment.GetEnvironmentVariable("HANDY_STENO_REVISE_SERIES") == null) { await Task.Delay(1000, token); Capture(mode, "revise"); }
            else if (shots != null && !noAnimation) for (int i = 1; i <= 14; i++) { await Task.Delay(500, token); Capture(mode, $"revise{i:00}"); }
            return;
        }
        strip.SetQueue(2);
        await Task.Delay(250, token);
        if (mode == 5) { strip.Stop("skipped", "offline"); return; }
        strip.SetQueue(0);
        strip.SetPlow(0, duration);
        var pieces = new List<WorkSpeakerPiece>();
        strip.SpeakerPicked += (piece, speaker) =>
        {
            int index = pieces.IndexOf(piece);
            if (index < 0) return;
            pieces[index] = piece with { Speaker = speaker ?? 8, Speakers = null, Sign = WorkSigns.Manual };
            strip.Revise(pieces);
        };
        for (int step = 0; step < (mode == 6 ? 5 : 10); step++)
        {
            await Task.Delay(250, token);
            double[] values = Enumerable.Range(step * 100, 100).Select(i =>
                mode == 3 || i is > 300 and < 420 ? 0 : .1 + .7 * Math.Abs(Math.Sin(i * .17) * Math.Cos(i * .031))).ToArray();
            strip.AddLoudness(step * 100, values);
            strip.SetPlow(duration * (step + 1) / 10, duration);
            if (mode != 3)
            {
                var sign = new[] { WorkSigns.Sure, WorkSigns.Weak, WorkSigns.Unknown, WorkSigns.Overlap, WorkSigns.Manual }[step % 5];
                int speaker = step % (mode == 2 ? 7 : 3) + 1;
                double start = mode == 1 ? step * .7 : duration * step / 10;
                var piece = new WorkSpeakerPiece(start, mode == 1 ? start + .7 : duration * (step + 1) / 10,
                    sign is WorkSigns.Unknown or WorkSigns.Overlap ? null : speaker, sign == WorkSigns.Overlap ? [speaker, speaker + 1] : null, sign);
                pieces.Add(piece);
                strip.AddSpeakers([piece]);
            }
            if (mode == 4 && step == 6)
            {
                strip.Stop("skipped", "busy");
                await Task.Delay(1500, token);
                if (shots != null && !noAnimation) Capture(mode, "busy");
                strip.SetPlow(duration * (step + 1) / 10, duration);
            }
            if (shots != null && !noAnimation && step == 7) Capture(mode, "working");
        }
        if (mode == 6)
        {
            await Task.Delay(900, token);
            strip.Stop("failed", null);
            return;
        }
        if (mode == 3) strip.ShowNoSpeech("silence");
        if (pieces.Count > 0) pieces[0] = pieces[0] with { Sign = WorkSigns.Weak };
        strip.Revise(pieces);
        strip.Finish();
    }

    // The strip keeps time by a clock, so this synchronous loop catches one moment in every theme and width.
    private void Capture(int mode, string stage)
    {
        if (shots == null) return;
        var app = (App)Application.Current;
        bool dark = app.Dark;
        double width = Width;
        foreach (var theme in new[] { "light", "dark" })
        {
            this.theme.SelectedIndex = theme == "dark" ? 1 : 0;
            foreach (int shotWidth in noAnimation ? [420] : ShotWidths)
            {
                widths.SelectedItem = shotWidth;
                UpdateLayout();
                string name = noAnimation ? $"garden-{mode}-{stage}-noanim-{theme}-{shotWidth}.png" : $"garden-{mode}-{stage}-{theme}-{shotWidth}.png";
                if (noAnimation && strip.IsMoving) Console.Error.WriteLine($"still moving: {name}");
                Save(name);
            }
        }
        this.theme.SelectedIndex = dark ? 1 : 0;
        widths.SelectedItem = (int)width;
        UpdateLayout();
    }

    private void Save(string name)
    {
        var root = (FrameworkElement)Content;
        var dpi = VisualTreeHelper.GetDpi(root);
        var bitmap = new RenderTargetBitmap((int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        using (var dc = back.RenderOpen()) dc.DrawRectangle(Background, null, new Rect(root.RenderSize));
        bitmap.Render(back);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(shots!, name));
        encoder.Save(file);
    }
}
