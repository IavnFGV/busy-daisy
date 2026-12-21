using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HandySteno.Regression;

internal sealed record Shot(int Width, int Height, byte[] Pixels)
{
    /// <summary>What the window has drawn, without the frame of Windows. Null: it is gone or has no size.</summary>
    public static unsafe Shot? Take(nint window)
    {
        if (!GetClientRect(window, out var rect) || rect.Right < 1 || rect.Bottom < 1) return null;
        var screen = GetDC(0);
        var memory = CreateCompatibleDC(screen);
        var header = new BitmapHeader { Size = 40, Width = rect.Right, Height = -rect.Bottom, Planes = 1, Bits = 32 };
        var bitmap = CreateDIBSection(memory, ref header, 0, out var bits, 0, 0);
        var before = SelectObject(memory, bitmap);
        try
        {
            if (!PrintWindow(window, memory, 1)) return null; // PW_CLIENTONLY
            var pixels = new byte[rect.Right * rect.Bottom * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            return new(rect.Right, rect.Bottom, pixels);
        }
        finally
        {
            SelectObject(memory, before);
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }

    public bool Same(Shot? other) => other != null && Width == other.Width && Height == other.Height && Pixels.AsSpan().SequenceEqual(other.Pixels);

    public void Save(string path)
    {
        var png = new PngBitmapEncoder { Interlace = PngInterlaceOption.Off };
        png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgr32, null, Pixels, Width * 4)));
        using var file = File.Create(path);
        png.Save(file);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader { public int Size, Width, Height; public short Planes, Bits; public int Compression, Bytes, X, Y, Used, Important; }
    [DllImport("user32")] private static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32")] private static extern bool PrintWindow(nint window, nint target, uint flags);
    [DllImport("user32")] private static extern nint GetDC(nint window);
    [DllImport("user32")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] private static extern nint CreateDIBSection(nint dc, ref BitmapHeader header, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32")] private static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint item);
    [DllImport("gdi32")] private static extern bool DeleteDC(nint dc);
}

/// <summary>
/// Films one window into a folder that scripts/regression_frames.py reads: frames/000001.png, frames.csv (index, ms) and marks.json.
/// Only frames that differ from the one before are kept; the last one is written again at the end, so the length of rest is known.
/// </summary>
internal sealed class Camera : IDisposable
{
    private const int FrameMs = 30;
    private readonly string folder;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly BlockingCollection<(int Index, Shot Shot)> queue = new(60);
    private readonly StringBuilder times = new("index,ms\n");
    private readonly List<object> marks = [];
    private readonly Thread filming, writing;
    private volatile bool stop;

    public Camera(nint window, string folder)
    {
        this.folder = folder;
        Directory.CreateDirectory(Path.Combine(folder, "frames"));
        writing = new Thread(() =>
        {
            foreach (var (index, shot) in queue.GetConsumingEnumerable()) shot.Save(Path.Combine(folder, "frames", $"{index:000000}.png"));
        });
        filming = new Thread(() => Film(window));
        writing.Start();
        filming.Start();
    }

    public long Now => clock.ElapsedMilliseconds;

    public void Mark(string name) { lock (marks) marks.Add(new { name, ms = Now }); }

    private void Film(nint window)
    {
        Shot? last = null;
        var index = 0;
        void Keep(Shot shot, long ms)
        {
            times.Append(++index).Append(',').Append(ms).Append('\n');
            queue.Add((index, shot));
        }
        while (!stop)
        {
            var start = Now;
            if (Shot.Take(window) is { } shot && !shot.Same(last)) Keep(last = shot, start);
            Thread.Sleep((int)Math.Max(1, FrameMs - (Now - start)));
        }
        if (last != null) Keep(last, Now);
    }

    public void Dispose()
    {
        stop = true;
        filming.Join();
        queue.CompleteAdding();
        writing.Join();
        File.WriteAllText(Path.Combine(folder, "frames.csv"), times.ToString());
        File.WriteAllText(Path.Combine(folder, "marks.json"), JsonSerializer.Serialize(marks));
    }
}
