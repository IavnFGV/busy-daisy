using HandySteno.Motion;
using System.Windows;

namespace HandySteno.Overlay;

public sealed partial class GardenStrip
{
    private const double BreezeRadius = 80, BreezeReach = 60;
    private readonly Breeze breeze = new();
    private double pointerX;
    private bool pointerOnLoupe, sheltered;

    /// <summary>The ring is unrolling into the grass: its rays land on blades that stand still.</summary>
    internal bool Sheltered
    {
        set
        {
            if (sheltered == value) return;
            sheltered = value;
            if (value) breeze.Calm();
        }
    }

    private double Wind(double x) => breeze.At(x - (pointerOnLoupe ? X(cursorTime) : pointerX), x, BreezeRadius);

    private void Blow(Point p)
    {
        if (sheltered || !Animate || !IsLoaded || !started) return;
        pointerOnLoupe = OnLoupe(p);
        pointerX = p.X;
        double dx = Math.Max(0, Math.Max(-p.X, p.X - ActualWidth)), dy = Math.Max(0, Math.Max(-p.Y, p.Y - ActualHeight));
        double reach = pointerOnLoupe ? 1 : 1 - Ease(Math.Sqrt(dx * dx + dy * dy) / BreezeReach);
        breeze.Move(p.X, p.Y, reach, Now);
        if (breeze.Blowing(Now)) Tick(true);
    }

    /// <summary>A hand passing over the chosen moment, for pictures of the demo.</summary>
    internal async Task BlowForShot(double time)
    {
        double x = Left + Span * ScaleFraction(time);
        for (int i = 0; i < 20; i++)
        {
            Blow(new Point(x - 100 + i * 5, Ground));
            await Task.Delay(16);
        }
    }
}
