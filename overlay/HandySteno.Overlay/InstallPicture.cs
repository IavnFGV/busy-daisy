using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BusyGarden.Motion;
using BusyGarden.Motion.Data;
using BusyGarden.Wpf;
using static System.Math;
using Garden = BusyGarden.Motion.RaySignShape;

namespace HandySteno.Overlay;

/// <summary>
/// What is seen while an update is being installed: a daisy grows out of the bed as far as the files are in their places.
/// Then it waits for the program and sways in the wind. The garden draws all frames beforehand and shows them, see docs/motion.md.
/// </summary>
internal static class InstallPicture
{
    private const int Petals = 24;
    private const double Ground = 91, Bloom = 25; // In a box of 100 by 100.
    private static readonly Point Root = new(50, Ground), Top = new(50, 58);

    public static InstallMovie Movie()
    {
        var painter = new RayPainter();
        return new InstallMovie((canvas, box, share) => Draw(canvas, box, share, 0)) { Ready = (canvas, box, moment) => Draw(canvas, box, 1, moment) };

        void Draw(DrawingContext canvas, Rect box, double share, double moment)
        {
            var scale = Min(box.Width, box.Height) / 100;
            canvas.PushTransform(new TranslateTransform(box.X, box.Y));
            canvas.PushTransform(new ScaleTransform(scale, scale));
            Plant(canvas, painter, (Of("SignFirst"), Of("SignSecond"), Of("Hero")), share, moment);
            canvas.Pop();
            canvas.Pop();
        }

        static Color Of(string name) => ((SolidColorBrush)Application.Current.FindResource(name)).Color;
    }

    private static void Plant(DrawingContext canvas, RayPainter painter, (Color First, Color Second, Color Hero) colors, double share, double moment)
    {
        var wind = Sin(Tau * moment); // One whole swing: the last frame meets the first.
        var (grass, stem, leaves, bloom) = (Part(share, 0, .22), Part(share, .1, .5), Part(share, .3, .6), Part(share, .45, 1));
        var green = new LinearGradientBrush(colors.First, colors.Second, new Point(8, 0), new Point(92, 0)) { MappingMode = BrushMappingMode.Absolute };

        // Grass comes up from the middle to the sides.
        for (var i = -7; i <= 7; i++)
        {
            var grown = Garden.Smooth(grass * 2.2 - Abs(i) / 7.0 * 1.2);
            if (grown <= 0) continue;
            var from = new Point(50 + i * 5.6, Ground + 2);
            var height = (6 + 3.5 * Abs(Sin(i * 2.3))) * grown;
            Stroke(from, from + new Vector(i * .12 + .5 * wind, -height * .6), from + new Vector(i * .3 + (1.1 + .3 * Sin(i)) * wind, -height), 2.2);
        }

        // The hero is the stem: in the sign of the program it is the tail. It is there from the start, short and leaning like the tail.
        var head = new Point(Root.X - 6 * (1 - stem) + 3.2 * wind * stem, Garden.Mix(Ground - 7, Top.Y, stem));
        var bend = new Point(Root.X - 1.5 * (1 - stem) + 10 * stem * (1 - stem) + .6 * wind, Garden.Mix(Ground - 4, 75, stem));
        Stroke(Root, bend, head, 3.6, new SolidColorBrush(colors.Hero));
        foreach (var side in new[] { -1, 1 })
        {
            if (leaves <= 0) continue;
            var from = new Point(50 + .3 * wind, side < 0 ? 84 : 78);
            var to = from + new Vector(side * 15 * leaves, -9 * leaves + side * .8 * wind);
            Stroke(from, from + new Vector(side * 9 * leaves, -1 * leaves), to, 3.2);
        }

        // Rays of the sign: closed into a bud they look up, then the fan opens into the whole ring.
        if (stem < .35) return;
        var born = Garden.Smooth((stem - .35) / .65);
        var open = Garden.Smooth(bloom);
        var lean = .06 * wind;
        var rays = Garden.Of(Flower.Get("daisy"), Petals).Where(ray => !ray.Hero).Select(ray =>
        {
            var angle = Atan2(ray.X, -ray.Y);
            var far = Sqrt(ray.X * ray.X + ray.Y * ray.Y);
            var turned = angle * Garden.Mix(.11, 1, open) + lean;
            var along = far * Garden.Mix(.6, 1, open);
            return ray with
            {
                X = along * Sin(turned), Y = -along * Cos(turned), Angle = turned - PI / 2,
                Half = ray.Half * Garden.Mix(1.5, 1, open) * born, Width = ray.Width * Garden.Mix(.8, 1, open),
            };
        });
        // A bud sits on the stem; the ring stands above it, as far as the tail is from the ring in the sign.
        var up = Bloom * Garden.Mix(-.3, 1.12, open);
        painter.Draw(canvas, new Rect(head.X + up * Sin(lean) - Bloom, head.Y - up * Cos(lean) - Bloom, 2 * Bloom, 2 * Bloom), rays, colors);

        void Stroke(Point from, Point over, Point to, double width, Brush? brush = null)
        {
            var line = new StreamGeometry();
            using (var path = line.Open())
            {
                path.BeginFigure(from, false, false);
                path.QuadraticBezierTo(over, to, true, false);
            }
            canvas.DrawGeometry(null, new Pen(brush ?? green, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, line);
        }
    }

    private static double Part(double share, double from, double to) => Garden.Smooth((share - from) / (to - from));

    /// <summary>For a look at it without an update: --demo --install-picture --shots folder.</summary>
    internal static void Shots(string folder, string name)
    {
        const double side = 144, gap = 16, label = 26;
        var movie = Movie();
        (string Words, Action<DrawingContext, Rect> Draw)[] frames =
        [
            .. new[] { 0, .25, .5, .75, 1 }.Select(share => ($"{share * 100:0} %", new Action<DrawingContext, Rect>((canvas, box) => movie.Draw(canvas, box, share)))),
            .. new[] { .25, .75 }.Select(moment => ($"100 % + {moment}", new Action<DrawingContext, Rect>((canvas, box) => movie.Ready!(canvas, box, moment)))),
        ];
        var size = new Size(gap + frames.Length * (side + gap), side + label + 2 * gap);
        var picture = new DrawingVisual();
        using (var canvas = picture.RenderOpen())
        {
            canvas.DrawRectangle((Brush)Application.Current.FindResource("Raised"), null, new Rect(size));
            for (var i = 0; i < frames.Length; i++)
            {
                var left = gap + i * (side + gap);
                frames[i].Draw(canvas, new Rect(left, gap, side, side));
                var words = new FormattedText(frames[i].Words, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(BusyGarden.Wpf.Fonts.Text, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                    (double)Application.Current.FindResource("NoteSize"), (Brush)Application.Current.FindResource("Muted"), 2);
                canvas.DrawText(words, new Point(left + (side - words.Width) / 2, gap + side + 6));
            }
        }
        var bitmap = new RenderTargetBitmap((int)(size.Width * 2), (int)(size.Height * 2), 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(picture);
        Directory.CreateDirectory(folder);
        using var file = File.Create(Path.Combine(folder, name));
        new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } }.Save(file);
    }
}
