using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace HandySteno.Overlay;

/// <summary>The icon near the clock. A red dot on it means that sound is being recorded.</summary>
internal sealed class TrayIcon : IDisposable
{
    private const int Callback = 0x8001, ContextMenu = 0x7B, Selected = 0x400, KeySelected = 0x401;
    private static readonly Uri Picture = new("pack://application:,,,/HandySteno;component/app.ico");
    private readonly Func<TrayState> state;
    private readonly Action<TrayAction, Rect?, Rect?> act;
    private Rect? selectedItem;
    private readonly HwndSource source;
    private readonly HwndSourceHook receive; // The source itself holds it weakly.
    private readonly TrayShell shell;
    private readonly DispatcherTimer retry = new();
    private readonly uint taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private bool? pictured;
    private string tip = "";
    private IntPtr icon;
    private long clicked;
    private bool menuOpen, disposed;

    public TrayIcon(Func<TrayState> state, Action<TrayAction, Rect?, Rect?> act)
    {
        (this.state, this.act) = (state, act);
        // A hidden window of its own, not a message-only one: those are not told that Explorer has restarted.
        source = new HwndSource(new HwndSourceParameters("HandyStenoTray") { WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x80 });
        source.AddHook(receive = Receive);
        shell = new TrayShell(Send);
        retry.Tick += (_, _) => Draw();
        Draw();
    }

    public void Draw()
    {
        if (disposed) return;
        var now = state();
        if (pictured != now.Recording) MakeIcon(now.Recording);
        tip = now.Tip;
        if (shell.Update((now.Recording, now.Tip), DateTime.UtcNow) is { } wait)
        {
            retry.Stop();
            retry.Interval = wait;
            retry.Start();
        }
        else retry.Stop();
    }

    private bool Send(uint message)
    {
        if (message != TrayShell.Delete && icon == IntPtr.Zero) return false;
        var data = Data();
        return Shell_NotifyIcon(message, ref data);
    }

    /// <summary>Takes the icon away. Windows itself leaves the icon of a dead program until the mouse passes over it.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Send(TrayShell.Delete);
        if (icon != IntPtr.Zero) DestroyIcon(icon);
        if (!source.CheckAccess()) return; // A crash may come from another thread.
        retry.Stop();
        source.Dispose();
    }

    /// <summary>Where the icon is on the screen, in pixels; null when Explorer does not say.</summary>
    public System.Drawing.Rectangle? Bounds()
    {
        var id = new NotifyIconIdentifier { Size = Marshal.SizeOf<NotifyIconIdentifier>(), Window = source.Handle, Id = 1 };
        return Shell_NotifyIconGetRect(ref id, out var rect) == 0 && rect.Right > rect.Left && rect.Bottom > rect.Top
            ? System.Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom) : null;
    }

    private NotifyIconData Data() => new()
    {
        Size = Marshal.SizeOf<NotifyIconData>(), Window = source.Handle, Id = 1,
        Flags = 0x01 | 0x02 | 0x04 | 0x80, // Message, icon, tip, show the tip.
        Message = Callback, Icon = icon, Tip = tip, Info = "", InfoTitle = "", Version = 4,
    };

    private IntPtr Receive(IntPtr window, int message, IntPtr word, IntPtr data, ref bool handled)
    {
        if (message == taskbarCreated)
        {
            shell.Forget();
            pictured = null;
            retry.Stop();
            Draw();
        }
        else if (message == 0x011F && menuOpen) // WM_MENUSELECT
        {
            var id = (uint)((long)word & 0xFFFF);
            if (data != IntPtr.Zero && id is >= 1 and <= 4 && GetMenuItemRect(source.Handle, data, id == 4 ? 4u : id - 1, out var item))
                selectedItem = new Rect(item.Left, item.Top, item.Right - item.Left, item.Bottom - item.Top);
        }
        else if (message == Callback)
        {
            handled = true;
            switch ((int)data & 0xFFFF)
            {
                case Selected or KeySelected:
                    // A double click is one wish, not two.
                    var now = Environment.TickCount64;
                    if (now - clicked > Native.GetDoubleClickTime()) act(TrayAction.Menu, null, null);
                    clicked = now;
                    break;
                case ContextMenu:
                    ShowMenu((short)((long)word & 0xFFFF), (short)((long)word >> 16 & 0xFFFF));
                    break;
            }
        }
        return IntPtr.Zero;
    }

    /// <summary>A menu of Windows itself: keyboard, screen reader and high contrast work in it as everywhere.</summary>
    private void ShowMenu(int x, int y)
    {
        if (menuOpen) return;
        var now = state();
        TrayAction[] actions = [TrayAction.ToggleWindow, now.MenuRecord, TrayAction.Records, TrayAction.Exit];
        var menu = CreatePopupMenu();
        menuOpen = true;
        selectedItem = null;
        try
        {
            const uint gray = 0x01, separator = 0x800, returnCommand = 0x100, rightButton = 0x02;
            AppendMenu(menu, 0, 1, now.Window);
            AppendMenu(menu, now.MenuRecord == TrayAction.None ? gray : 0, 2, now.MenuRecord is TrayAction.Start or TrayAction.Prepare ? "Записать звонок" : now.Record);
            AppendMenu(menu, 0, 3, "Все записи");
            AppendMenu(menu, separator, 0, null);
            AppendMenu(menu, 0, 4, now.Exit);
            SetMenuDefaultItem(menu, 1, 0);
            SetForegroundWindow(source.Handle); // Or a click elsewhere would not close the menu.
            var chosen = TrackPopupMenuEx(menu, returnCommand | rightButton, x, y, source.Handle, IntPtr.Zero);
            // The call could have ended while the menu was open.
            if (chosen is 1 or 3 or 4 || chosen == 2 && state().MenuRecord == now.MenuRecord) act(actions[chosen - 1], selectedItem ?? DesktopFlight.TrayBounds(Bounds()), null);
        }
        finally
        {
            menuOpen = false;
            DestroyMenu(menu);
        }
    }

    private void MakeIcon(bool recording)
    {
        var size = Math.Max(16, GetSystemMetricsForDpi(49, GetDpiForSystem())); // Width of a small icon.
        var frames = BitmapDecoder.Create(Picture, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames;
        var frame = frames.Where(item => item.PixelWidth >= size).MinBy(item => item.PixelWidth) ?? frames.MaxBy(item => item.PixelWidth)!;
        var drawing = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(drawing, BitmapScalingMode.HighQuality);
        using (var canvas = drawing.RenderOpen())
        {
            canvas.DrawImage(frame, new Rect(0, 0, size, size));
            if (recording)
            {
                var (radius, edge) = (size * 0.3, Math.Max(1, size / 16.0));
                canvas.DrawEllipse(App.Brush(0xFFD1242F), new Pen(Brushes.White, edge),
                    new Point(size - radius - edge / 2, size - radius - edge / 2), radius, radius);
            }
        }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        using var stream = new MemoryStream();
        encoder.Save(stream);
        var old = icon;
        icon = CreateIconFromResourceEx(stream.ToArray(), (uint)stream.Length, true, 0x00030000, size, size, 0);
        pictured = icon == IntPtr.Zero ? null : recording;
        if (old != IntPtr.Zero) DestroyIcon(old); // Explorer keeps a copy.
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int Size;
        public IntPtr Window;
        public uint Id, Flags, Message;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public IntPtr BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NotifyIconIdentifier
    {
        public int Size;
        public IntPtr Window;
        public uint Id;
        public Guid Guid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconRect { public int Left, Top, Right, Bottom; }

    [DllImport("shell32.dll")] private static extern int Shell_NotifyIconGetRect(ref NotifyIconIdentifier id, out IconRect rect);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] private static extern IntPtr CreateIconFromResourceEx(byte[] bits, uint size, bool icon, uint version, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern bool GetMenuItemRect(IntPtr window, IntPtr menu, uint position, out IconRect rect);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr menu, uint flags, nuint id, string? text);
    [DllImport("user32.dll")] private static extern bool SetMenuDefaultItem(IntPtr menu, uint item, uint byPosition);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr window, IntPtr area);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
}
