using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HandySteno.Overlay;

/// <summary>
/// The sign of the program for the taskbar and the tray, in the colors chosen in the settings.
/// The file app.ico stays for shortcuts and Explorer: Windows does not let a program repaint those.
/// </summary>
internal static class AppIcon
{
    private static readonly int[] Sizes = [16, 20, 24, 32, 40, 48, 64, 256];

    // The shape of design/logo/handysteno-small.svg, on a field of 16 units, with bolder rays.
    private static readonly Geometry Rays = Shape();
    private const double Bold = 1.85;

    private static Geometry Shape()
    {
        var shape = Geometry.Parse("M8,1.65v2.55 M12,3.03l-.91,1.11 M14.17,6.91l-1.42,.25 M13.41,11.13l-2.06,-1.19 M10.14,13.87l-.51,-1.4 " +
            "M5.86,13.87l.51,-1.4 M4.65,9.94L2.59,11.13 1.77,12.52 M1.83,6.91l1.42,.25 M4,3.03l.91,1.11");
        shape.Freeze();
        return shape;
    }

    public static void Draw(DrawingContext canvas, double size, Color first, Color second)
    {
        var brush = new LinearGradientBrush(first, second, new Point(1, 0), new Point(15, 0)) { MappingMode = BrushMappingMode.Absolute };
        var pen = new Pen(brush, Bold) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        canvas.PushTransform(new ScaleTransform(size / 16, size / 16));
        canvas.DrawGeometry(null, pen, Rays);
        canvas.Pop();
    }

    /// <summary>All sizes in one: Windows takes a small one for the title and a large one for the taskbar.</summary>
    public static ImageSource Make(Color first, Color second)
    {
        var pictures = Sizes.Select(size => Png(size, first, second)).ToArray();
        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)Sizes.Length);
        var offset = 6 + 16 * Sizes.Length;
        foreach (var (size, picture) in Sizes.Zip(pictures))
        {
            writer.Write((byte)size); // 256 is written as 0.
            writer.Write((byte)size);
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write((uint)picture.Length);
            writer.Write((uint)offset);
            offset += picture.Length;
        }
        foreach (var picture in pictures) writer.Write(picture);
        writer.Flush();
        file.Position = 0;
        return BitmapFrame.Create(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
    }

    private static byte[] Png(int size, Color first, Color second)
    {
        var drawing = new DrawingVisual();
        using (var canvas = drawing.RenderOpen()) Draw(canvas, size, first, second);
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        return buffer.ToArray();
    }
}
