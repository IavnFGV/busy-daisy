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
            if (value) { breeze.Calm(); played.Calm(); }
        }
    }

    // The place that is being played makes its own light wind; it moves too slowly to be measured by speed like the hand.
    private const double PlayedPower = .35;
    // Do not skip frames to save work: without a new picture WPF leaves the rhythm of the monitor, 10 and 31 ms by turns.
    private readonly Breeze played = new();
    internal Func<bool>? IsPlaying { get; set; }

    private double Wind(double x) => Both(x, HandX, X(PlaybackTime), BreezeRadius);
    private double Both(double x, double hand, double knob, double radius) =>
        Math.Clamp(breeze.At(x - hand, x, radius) + played.At(x - knob, x, radius), -1, 1);

    /// <summary>The recording plays: the grass and the signs near the played place sway.</summary>
    internal void Rustle()
    {
        if (sheltered || !Animate || !IsLoaded || !IsVisible || !started || zoomOwner?.WindowState == WindowState.Minimized || IsPlaying?.Invoke() != true) return;
        played.Hold(PlayedPower, Now);
        Tick(true);
    }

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
