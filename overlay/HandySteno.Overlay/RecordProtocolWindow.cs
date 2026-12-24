using System.Windows;
using System.Windows.Controls;

namespace HandySteno.Overlay;

public partial class MinutesWindow
{
    private Window? protocolWindow;
    private Grid? protocolContent;
    private RaySign? protocolSign;
    private bool returningProtocol;
    private bool closingProtocol;

    private bool ProtocolDetached => protocolWindow != null && !returningProtocol;

    private async void OpenProtocolWindow(object sender, RoutedEventArgs e)
    {
        if (protocolWindow != null || !client.Past || !HasProtocol) return;
        var origin = DesktopFlight.ScreenBounds(ProtocolHost);
        MinutesList.CloseEditor();
        ProtocolContent.Children.Remove(MinutesList);
        var content = new Grid();
        content.Children.Add(MinutesList);
        var sign = new RaySign { Width = 24, Height = 24, Margin = new Thickness(18, 8, 8, 0), HorizontalAlignment = HorizontalAlignment.Left };
        var header = new DockPanel();
        header.Children.Add(sign);
        // The same header as the other windows: the sign, then the name.
        var name = new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 8, 8, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        DockPanel.SetDock(sign, Dock.Left);
        DockPanel.SetDock(name, Dock.Left);
        header.Children.Add(name);
        var copy = new Button { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 8, 0) };
        copy.SetResourceReference(StyleProperty, "Quiet");
        copy.Click += CopyMinutes;
        header.Children.Add(copy);
        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(content);
        var window = new Window
        {
            Owner = this, Content = root, MinWidth = ProtocolWindowPlan.MinWidth,
            MinHeight = ProtocolWindowPlan.MinHeight, FontFamily = FontFamily, FontSize = FontSize,
            UseLayoutRounding = true, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        void Name()
        {
            window.Title = ProtocolWindowTitle();
            name.Text = Speech.Text("record-minutes.minutes") + RecordTitle();
            copy.Content = Speech.Text("common.copy-the-minutes");
        }
        Name();
        window.FollowLanguage(Name);
        window.SetResourceReference(BackgroundProperty, "Surface");
        window.SetResourceReference(ForegroundProperty, "Ink");
        var area = SystemParameters.WorkArea;
        var place = ProtocolWindowPlan.Place(app.Options.RecordProtocolWindow, area.Width, area.Height);
        (window.Width, window.Height) = (place.Width, place.Height);
        if (double.IsFinite(place.Left) && double.IsFinite(place.Top) &&
            Native.Reachable(new Rect(place.Left, place.Top, place.Width, 52)))
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            (window.Left, window.Top) = (place.Left, place.Top);
        }
        if (place.Maximized) window.WindowState = WindowState.Maximized;
        protocolWindow = window;
        protocolContent = content;
        protocolSign = sign;
        window.Closing += (_, args) =>
        {
            if (closingProtocol) return;
            args.Cancel = true;
            if (!returningProtocol) Dispatcher.BeginInvoke(() => ReturnProtocolWindow(this, new RoutedEventArgs()));
        };
        DrawReadingLayout();
        await DesktopFlight.Arrive(window, sign, origin, open: window.Show);
        if (protocolWindow == window && !returningProtocol) window.Activate();
    }

    private string ProtocolWindowTitle() => Speech.Text("record-minutes.minutes-busy-daisy", RecordTitle());

    private async void ReturnProtocolWindow(object sender, RoutedEventArgs e)
    {
        if (protocolWindow is not { } window || returningProtocol) return;
        returningProtocol = true;
        MinutesList.CloseEditor();
        SaveProtocolPlace(window);
        protocolPane = true;
        DrawReadingLayout();
        UpdateLayout();
        var target = window.WindowState == WindowState.Minimized ? null : DesktopFlight.ScreenBounds(ProtocolHost);
        try { await DesktopFlight.Depart(window, protocolSign!, target); }
        finally
        {
            if (protocolWindow == window) CloseProtocolWindow(save: false);
        }
    }

    private void SaveProtocolPlace(Window window)
    {
        var rect = window.WindowState == WindowState.Normal
            ? new Rect(window.Left, window.Top, window.Width, window.Height) : window.RestoreBounds;
        if (rect.IsEmpty || !double.IsFinite(rect.Left) || !double.IsFinite(rect.Top)) return;
        app.SaveOptions(app.Options with
        {
            RecordProtocolWindow = new(rect.Left, rect.Top, rect.Width, rect.Height, window.WindowState == WindowState.Maximized)
        });
    }

    internal void CloseProtocolWindow(bool save = true)
    {
        if (protocolWindow is not { } window) return;
        if (save && !returningProtocol) SaveProtocolPlace(window);
        MinutesList.CloseEditor();
        protocolContent!.Children.Remove(MinutesList);
        ProtocolContent.Children.Add(MinutesList);
        protocolWindow = null;
        protocolContent = null;
        protocolSign = null;
        returningProtocol = false;
        closingProtocol = true;
        try { window.Close(); }
        finally { closingProtocol = false; }
        DrawReadingLayout();
    }
}
