using System.IO;
using System.Windows;
using System.Windows.Input;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>--recordings --overview-check --shots folder: the strip over the scale of a long recording (#149).</summary>
internal sealed partial class RecordingsDemo
{
    private const string LongCall = "20000000-sklad";

    private static (string At, int? Speaker, string Text)[] LongLines() =>
        [.. Enumerable.Range(0, 340).Select(i => (CallTime.Format(20 + i * 42), (int?)(i * 7 % 5 % 4), Lines[i % Lines.Length].Text))];

    private async Task CheckOverview()
    {
        Directory.CreateDirectory(shots!);
        async Task Until(Func<bool> done) { for (var i = 0; i < 200 && !done(); i++) await Task.Delay(30); await Task.Delay(150); }
        var player = window.Player;
        var (strip, garden) = (player.Overview, player.Garden);
        var view = strip.View;
        void Shot(string name) { window.UpdateLayout(); DemoSnapshot.Save(window, Path.Combine(shots!, $"{name}.png")); }
        double Seen(double time) => garden.TranslatePoint(new Point(garden.TimeX(time), 0), player.Room).X;
        void Key(Key key) => strip.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(strip)!, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
        window.Width = 900;
        window.Open(calls: true);
        await Task.Delay(300);
        window.CallsPage.OpenRow("20000000-podryadchik");
        await Until(() => client.Id == "20000000-podryadchik" && player.IsVisible);
        await FinishPlayerFlight();
        await Task.Delay(800);
        CheckReading(!strip.IsVisible && player.Wide.ActualWidth == player.Room.ActualWidth, "У короткой записи обзора нет");
        window.CallsPage.OpenRow(LongCall);
        await Until(() => client.Id == LongCall && strip.IsVisible);
        await FinishPlayerFlight();
        await Task.Delay(1200);
        CheckReading(view.Whole && view.Duration >= 14400 && Math.Abs(player.Wide.ActualWidth - player.Room.ActualWidth) < .5, "Длинная запись открыта целиком");
        int signs = garden.SignCount;
        Shot("whole");
        view.Show(5400, 7200);
        strip.Tell();
        await Task.Delay(400);
        CheckReading(Math.Abs(Seen(5400) - 13) < 1 && Math.Abs(Seen(7200) - (player.Room.ActualWidth - 13)) < 1, "Шкала показывает выбранную часть от края до края");
        CheckReading(garden.SignCount > signs * 2, $"Знаки собеседников расходятся: было {signs}, стало {garden.SignCount}");
        Shot("part");
        garden.ShowZoomForShot(5430, 60); // The real pointer may take it away, so the picture is made at once.
        var loupe = garden.LoupeForShot;
        CheckReading(garden.TranslatePoint(loupe.TopLeft, player.Room).X >= 0 && garden.TranslatePoint(loupe.BottomRight, player.Room).X <= player.Room.ActualWidth, "Лупа у края части остаётся в окне");
        // The loupe lies in the layer of the window, not in its content.
        window.UpdateLayout();
        var root = (FrameworkElement)System.Windows.Media.VisualTreeHelper.GetChild(window, 0);
        var picture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        picture.Render(root);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create(picture) } };
        using (var file = File.Create(Path.Combine(shots!, "loupe.png"))) png.Save(file);
        garden.ResetZoom();
        player.Seek.Value = 0;
        strip.Position = 7199.95;
        strip.Position = 7200.05;
        CheckReading(view.From > 5400 && view.From < 7200 && view.To > 7200, "Часть едет за воспроизведением");
        view.MoveTo(0);
        strip.Tell();
        strip.Position = 7200.15;
        CheckReading(view.From == 0, "Отодвинутая рукой часть стоит на месте");
        double length = view.Length;
        Key(System.Windows.Input.Key.Right);
        CheckReading(Math.Abs(view.From - length / 10) < .1, "Стрелка сдвигает часть");
        Key(System.Windows.Input.Key.Up);
        CheckReading(view.Length < length, "Стрелка вверх показывает крупнее");
        window.Width = 640;
        await Task.Delay(400);
        CheckReading(Math.Abs(Seen(view.From) - 13) < 1 && Math.Abs(Seen(view.To) - (player.Room.ActualWidth - 13)) < 1, "В узком окне часть та же");
        Shot("narrow");
        window.Width = 900;
        for (int i = 0; i < 20; i++) view.Zoom(9000, .8);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        strip.Tell();
        window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        CheckReading(clock.ElapsedMilliseconds < 1500 && Math.Abs(view.Length - 900) < 1, $"Самая крупная часть – четверть часа, рисуется за {clock.ElapsedMilliseconds} мс");
        await Task.Delay(300);
        Shot("closest");
        Key(System.Windows.Input.Key.Escape);
        await Task.Delay(200);
        CheckReading(view.Whole && Math.Abs(player.Wide.ActualWidth - player.Room.ActualWidth) < .5, "Esc возвращает всю запись");
    }
}
