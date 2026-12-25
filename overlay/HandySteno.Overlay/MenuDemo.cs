using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HandySteno.Overlay;

public partial class OverlayWindow
{
    private System.Drawing.Rectangle? demoTrayPlace;

    internal async void MenuShots(string folder)
    {
        Directory.CreateDirectory(folder);
        try
        {
            for (var i = 0; i < 100 && !client.Connected; i++) await Task.Delay(50);
            if (!client.Connected) throw new InvalidOperationException("Демо не подключилось.");
            var trayFound = DesktopFlight.TrayBounds(tray?.Bounds()) != null;
            if (!trayFound && DesktopFlight.ScreenBounds(Minutes()) is { } library)
                demoTrayPlace = new System.Drawing.Rectangle((int)library.Right - 24, (int)library.Bottom, 24, 24);
            Minutes().Hide();
            ShowTrayMenu();
            await WaitFor(() => trayMenu?.Ready == true, "Меню не открылось.");
            var menu = trayMenu!;
            // Taking the keyboard would close the flyout of hidden icons the menu was opened from.
            if (menu.IsActive) throw new InvalidOperationException("Меню забрало клавиатуру при открытии.");
            var animated = RayMotion.Current.Allows(RayRole.Morph);
            var theme = app.Dark ? "dark" : "light";
            DemoSnapshot.Save(menu, Path.Combine(folder, $"tray-menu-{theme}.png"));
            menu.Dismiss();
            // It slides back toward the taskbar for a moment, then hides.
            if (animated && !menu.IsVisible) throw new InvalidOperationException("Меню закрылось без анимации.");
            await WaitFor(() => !menu.IsVisible, "Меню не закрылось.");
            await WaitFor(() => !DesktopFlight.Flying, "Полёт меню не закончился.");
            await Task.Delay(350);
            ShowTrayMenu();
            await WaitFor(() => menu.Ready, "Меню не открылось снова.");
            if (IsVisible || DesktopFlight.Flying) throw new InvalidOperationException("Подготовка показала окно звонка раньше полёта.");
            Press(Item(menu, 0));
            if (animated && !DesktopFlight.Flying) throw new InvalidOperationException("Значок записи не полетел.");
            await WaitFor(() => IsVisible && Opacity == 1 && !DesktopFlight.Flying, "Окно подготовки не открылось.");
            DemoSnapshot.Save(this, Path.Combine(folder, $"call-prepare-{theme}.png"));
            HideCall();
            await Task.Delay(350);
            ShowTrayMenu();
            await WaitFor(() => menu.Ready, "Меню списка не открылось.");
            Item(menu, 1).Focus();
            if (Minutes().IsVisible || DesktopFlight.Flying) throw new InvalidOperationException("Подготовка показала список раньше полёта.");
            Press(Item(menu, 1));
            if (animated && !DesktopFlight.Flying) throw new InvalidOperationException("Значок списка не полетел.");
            await WaitFor(() => Minutes().IsVisible && !Native.Cloaked(Minutes()) && !DesktopFlight.Flying, "Список не открылся.");
            DemoSnapshot.Save(Minutes(), Path.Combine(folder, $"list-menu-{theme}.png"));
            var gear = Minutes().SettingsIcon;
            if (Minutes().NewDot.Visibility != Visibility.Visible)
                throw new InvalidOperationException("На шестерёнке списка нет точки обновления.");
            void Hover(bool on) => Minutes().SettingsButton.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount)
                { RoutedEvent = on ? System.Windows.Input.Mouse.MouseEnterEvent : System.Windows.Input.Mouse.MouseLeaveEvent });
            var hoverUser = RayMotion.Current.User;
            var hoverWindows = RayMotion.Current.System;
            RayMotion.Current.User = RayMotion.Current.System = true;
            try
            {
                Hover(true);
                await WaitFor(() => gear.IsAnimating, "Шестерёнка списка не ожила.");
                await Task.Delay(700);
                DemoSnapshot.Save(Minutes(), Path.Combine(folder, $"records-gear-hover-{theme}.png"));
                await Task.Delay(700);
                DemoSnapshot.Save(Minutes(), Path.Combine(folder, $"records-gear-live-{theme}.png"));
            }
            finally
            {
                Hover(false);
                RayMotion.Current.User = hoverUser;
                RayMotion.Current.System = hoverWindows;
            }
            Minutes().Hide();
            await Task.Delay(350);
            var animations = RayMotion.Current.System;
            RayMotion.Current.System = false;
            try
            {
                ShowTrayMenu();
                Press(Item(menu, 1));
                if (!Minutes().IsVisible || Minutes().Opacity != 1) throw new InvalidOperationException("Список не открылся сразу.");
            }
            finally { RayMotion.Current.System = animations; }
            await Task.Delay(400);
            ShowTrayMenu();
            await WaitFor(() => menu.Ready, "Меню настроек не открылось.");
            Item(menu, 2).Focus();
            if (settings.IsVisible || DesktopFlight.Flying) throw new InvalidOperationException("Подготовка показала настройки раньше полёта.");
            Press(Item(menu, 2));
            if (animated && settings.IsVisible && !Native.Cloaked(settings)) throw new InvalidOperationException("Настройки показались раньше полёта.");
            await WaitFor(() => settings.IsVisible && !Native.Cloaked(settings), "Настройки не открылись.");
            settings.Navigation.SelectedIndex = (int)SettingsSection.Update;
            settings.UpdateLayout();
            DemoSnapshot.Save(settings, Path.Combine(folder, $"update-ready-{theme}.png"));
            await FeedbackShots(folder, theme);
            settings.Navigation.SelectedIndex = (int)SettingsSection.Recording;
            await Task.Delay(400);
            settings.SettingsScreen.StartupBox.BringIntoView();
            settings.UpdateLayout();
            DemoSnapshot.Save(settings, Path.Combine(folder, $"settings-start-{theme}.png"));
            settings.Navigation.SelectedIndex = (int)SettingsSection.Appearance;
            await Task.Delay(400);
            DemoSnapshot.Save(settings, Path.Combine(folder, $"settings-view-{theme}.png"));
            Press(settings.ResetButton);
            settings.UpdateLayout();
            DemoSnapshot.Save(settings, Path.Combine(folder, $"settings-reset-{theme}.png"));
            Press(settings.ResetNo);
            settings.Navigation.SelectedIndex = (int)SettingsSection.About;
            await Task.Delay(1000);
            DemoSnapshot.Save(settings, Path.Combine(folder, $"about-{theme}.png"));
            // Every flight closes its layer: a hidden layer left open would keep the program alive.
            if (DesktopFlight.Layers > 0) throw new InvalidOperationException($"Слоёв полёта не закрыто: {DesktopFlight.Layers}.");
            settings.RestartDemo();
            await WaitFor(() => !settings.IsVisible || Native.Cloaked(settings), "Настройки не улетели при перезапуске.");
            File.WriteAllText(Path.Combine(folder, "menu.txt"),
                $"Меню, подготовка, список, настройки и перезапуск: да. Прямоугольник трея: {(trayFound ? "Windows" : "демо")}. Анимация Windows: {animated}.");
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(folder, "menu.txt"), error.Message);
            Environment.ExitCode = 1;
            ExitProgram();
        }
    }

    /// <summary>The invented windows just saved serve as screenshots. The page itself is tested in Busy Garden.</summary>
    private async Task FeedbackShots(string folder, string theme)
    {
        settings.Navigation.SelectedIndex = (int)SettingsSection.Feedback;
        var page = settings.FeedbackScreen;
        T Part<T>(string name) => (T)page.FindName(name);
        page.Attach([Path.Combine(folder, $"list-menu-{theme}.png"), Path.Combine(folder, $"call-prepare-{theme}.png")]);
        Part<TextBox>("MessageBox").Text = "Кнопка внизу списка не помещается, если сделать окно узким.";
        if (!Part<Button>("SendButton").IsEnabled) throw new InvalidOperationException("Готовое сообщение нельзя отправить.");
        await Task.Delay(400);
        DemoSnapshot.Save(settings, Path.Combine(folder, $"feedback-{theme}.png"));
        var preview = Part<Button>("PreviewButton");
        Press(preview);
        await Task.Delay(100);
        DemoSnapshot.Save(settings, Path.Combine(folder, $"feedback-preview-{theme}.png"));
        Press(preview);
        var size = (settings.Width, settings.Height);
        (settings.Width, settings.Height) = (settings.MinWidth, settings.MinHeight);
        await Task.Delay(100);
        Part<ScrollViewer>("Scroll").ScrollToEnd();
        await Task.Delay(100);
        DemoSnapshot.Save(settings, Path.Combine(folder, $"feedback-small-{theme}.png"));
        (settings.Width, settings.Height) = size;
    }

    private static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>An item of the menu near the clock, by its place: the recording, the list, the settings, the exit.</summary>
    private static Button Item(TrayMenu menu, int at) => ((Panel)menu.FindName("List")).Children.OfType<Button>().ElementAt(at);

    private static async Task WaitFor(Func<bool> ready, string message)
    {
        for (var i = 0; i < 100; i++)
        {
            if (ready()) return;
            await Task.Delay(50);
        }
        throw new InvalidOperationException(message);
    }
}

internal static class DemoSnapshot
{
    internal static void Save(Window window, string path, FrameworkElement? popup = null)
    {
        window.UpdateLayout();
        // The header of a window of Busy Garden is in its template and not in its content.
        var content = window is BusyGarden.Wpf.BusyGardenWindow ? (FrameworkElement)VisualTreeHelper.GetChild(window, 0) : (FrameworkElement)window.Content;
        var scale = VisualTreeHelper.GetDpi(window);
        var bitmap = new RenderTargetBitmap((int)(content.ActualWidth * scale.DpiScaleX),
            (int)(content.ActualHeight * scale.DpiScaleY), scale.PixelsPerInchX, scale.PixelsPerInchY, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        using (var context = back.RenderOpen())
            context.DrawRectangle(window.Background, null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
        bitmap.Render(back);
        bitmap.Render(content);
        if (popup != null)
        {
            var position = content.PointFromScreen(popup.PointToScreen(new Point()));
            var layer = new DrawingVisual();
            using (var context = layer.RenderOpen())
                context.DrawRectangle(new VisualBrush(popup), null, new Rect(position, popup.RenderSize));
            bitmap.Render(layer);
        }
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        png.Save(file);
    }
}
