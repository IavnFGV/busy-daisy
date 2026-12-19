using System.Windows;
using System.Windows.Media;

namespace HandySteno.Overlay;

internal static class MicCutGlow
{
    public static void Draw(DrawingContext context, Brush color, Point from, Point to,
        double width, double size, double opacity)
    {
        if (opacity <= 0) return;
        var spread = size * .07;
        // Three translucent round strokes approximate a soft blur without a bitmap effect.
        DrawLayer(1, .06);
        DrawLayer(.65, .12);
        DrawLayer(.3, .24);

        void DrawLayer(double scale, double alpha)
        {
            var pen = new Pen(color, width + 2 * spread * scale)
                { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            context.PushOpacity(alpha * opacity);
            context.DrawLine(pen, from, to);
            context.Pop();
        }
    }
}
