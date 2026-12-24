using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BusyGarden.Support;
using Microsoft.Win32;

namespace HandySteno.Overlay;

internal sealed class ScreenshotException(string message) : Exception(message);

/// <summary>
/// A picture the user has attached. It is always drawn anew: that removes where and when a photo was taken,
/// and fits the limits of the hub. What is shown is what is sent.
/// </summary>
internal sealed record Screenshot(byte[] Data, BitmapSource Picture)
{
    private const int MaxSide = 2560;
    private const long MaxFile = 100_000_000, MaxPixels = 100_000_000;

    public static IReadOnlyList<string> Pick(Window owner)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Скриншоты", Filter = "Картинки (PNG, JPEG, WebP)|*.png;*.jpg;*.jpeg;*.webp", Multiselect = true,
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileNames : [];
    }

    /// <summary>Whether Ctrl+V means a picture. Text goes into the field as always, even when a picture comes with it.</summary>
    public static bool InClipboard()
    {
        try { return !Clipboard.ContainsText() && (Clipboard.ContainsImage() || Clipboard.ContainsFileDropList()); }
        catch (COMException) { return false; } // Another program holds the clipboard.
    }

    public static IReadOnlyList<Func<Screenshot>> FromClipboard()
    {
        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                StringCollection files = Clipboard.GetFileDropList();
                return [.. files.Cast<string>().Select(path => (Func<Screenshot>)(() => FromFile(path)))];
            }
            // The clipboard often calls every pixel transparent, so the transparency is dropped here.
            var image = Clipboard.GetImage();
            return image == null ? [] : [() => Guard(() => Make(new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0), false))];
        }
        catch (COMException) { throw new ScreenshotException("Буфер обмена занят другой программой. Попробуйте ещё раз."); }
    }

    public static Screenshot FromFile(string path) => Guard(() =>
    {
        if (new FileInfo(path).Length > MaxFile) throw new ScreenshotException("Файл слишком большой для скриншота.");
        return FromBytes(File.ReadAllBytes(path));
    });

    public static Screenshot FromBytes(byte[] bytes) => Guard(() =>
    {
        var type = Feedback.PictureType(bytes) ?? throw new ScreenshotException("Подходят только картинки PNG, JPEG и WebP.");
        BitmapFrame frame;
        try { frame = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0]; }
        catch (NotSupportedException) when (type == "webp")
        {
            throw new ScreenshotException("Windows на этом компьютере не открывает WebP. Сохраните картинку как PNG.");
        }
        if ((long)frame.PixelWidth * frame.PixelHeight > MaxPixels) throw new ScreenshotException("Картинка слишком большая.");
        return Make(Upright(frame), type == "jpg");
    });

    private static Screenshot Guard(Func<Screenshot> read)
    {
        try { return read(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or COMException
                                          or ArgumentException or OverflowException or InvalidOperationException or OutOfMemoryException)
        {
            throw new ScreenshotException("Не удалось прочитать картинку.");
        }
    }

    /// <summary>A phone writes down how it was held instead of turning the photo. That note does not survive redrawing.</summary>
    private static BitmapSource Upright(BitmapFrame frame)
    {
        object? note = null;
        try { note = (frame.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation"); }
        catch (Exception error) when (error is NotSupportedException or ArgumentException or InvalidOperationException or IOException or COMException) { }
        var (turn, mirror) = note is ushort value ? value switch
        {
            2 => (0, true), 3 => (180, false), 4 => (180, true), 5 => (270, true),
            6 => (90, false), 7 => (90, true), 8 => (270, false), _ => (0, false),
        } : (0, false);
        if (turn == 0 && !mirror) return frame;
        var change = new TransformGroup();
        if (mirror) change.Children.Add(new ScaleTransform(-1, 1));
        change.Children.Add(new RotateTransform(turn));
        return new TransformedBitmap(frame, change);
    }

    private static Screenshot Make(BitmapSource source, bool photo)
    {
        for (var side = MaxSide; ; side /= 2)
        {
            var picture = Redraw(source, side);
            if (!photo && Encode(new PngBitmapEncoder(), picture) is { } png) return new(png, picture);
            foreach (var quality in (int[])[90, 75, 60])
                if (Encode(new JpegBitmapEncoder { QualityLevel = quality }, picture) is { } jpeg) return new(jpeg, picture);
        }
    }

    /// <summary>The same pixels on white, without anything written next to them.</summary>
    private static BitmapSource Redraw(BitmapSource source, int side)
    {
        var scale = (double)side / Math.Max(source.PixelWidth, source.PixelHeight);
        if (scale < 1)
            source = new TransformedBitmap(source, new ScaleTransform(
                Math.Max(scale, 1.0 / source.PixelWidth), Math.Max(scale, 1.0 / source.PixelHeight)));
        var flat = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        var stride = flat.PixelWidth * 4;
        var pixels = new byte[stride * flat.PixelHeight];
        flat.CopyPixels(pixels, stride, 0);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var white = 255 - pixels[i + 3];
            if (white == 0) continue;
            for (var channel = i; channel < i + 3; channel++) pixels[channel] = (byte)Math.Min(255, pixels[channel] + white);
        }
        var picture = BitmapSource.Create(flat.PixelWidth, flat.PixelHeight, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
        picture.Freeze();
        return picture;
    }

    private static byte[]? Encode(BitmapEncoder encoder, BitmapSource picture)
    {
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using var memory = new MemoryStream();
        encoder.Save(memory);
        return memory.Length <= Feedback.MaxPicture ? memory.ToArray() : null;
    }
}
