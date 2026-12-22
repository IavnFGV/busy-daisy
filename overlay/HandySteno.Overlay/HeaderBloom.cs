namespace HandySteno.Overlay;

internal enum HeaderBloomKind { Flower, Bud, Wave, Wind }

internal static class HeaderBloom
{
    private const int Bars = RaySignShape.LogoBars;
    private const double Tail = RaySignShape.TailAngle;
    private static double Ease(double p) => RaySignShape.Smooth(p);
    private static double Mix(double a, double b, double p) => RaySignShape.Mix(a, b, p);
    private static double Angle(int i) => RaySignShape.RingAngle(Bars, i);
    private static double Crest(double a) => RaySignShape.Crest(a);

    public static HeaderBloomKind Next(HeaderBloomKind kind) => (HeaderBloomKind)(((int)kind + 1) % 4);

    /// <summary>Rays past the ring fly off; <paramref name="sources"/> gets the ring ray each came from, to keep its color.</summary>
    public static RayStroke[] Frame(HeaderBloomKind kind, double p, double time, double life, double? phase = null, List<int>? sources = null,
        double? budProgress = null)
    {
        var home = RaySignShape.Ring(Bars);
        if (p == 0) return home;
        var target = kind switch
        {
            HeaderBloomKind.Flower => Flower(time, life, sources),
            HeaderBloomKind.Bud => Bud(budProgress ?? p, time, life),
            HeaderBloomKind.Wave => Wave(phase ?? Math.Tau * time / 2.4 * life, life),
            _ => Wind(time, life)
        };
        var morph = kind == HeaderBloomKind.Bud ? Ease(p / .38) : p;
        for (var i = 0; i < home.Length; i++)
            if (kind != HeaderBloomKind.Wave || i != Bars)
                target[i] = RaySignShape.Blend(home[i], target[i], morph);
        for (var i = home.Length; i < target.Length; i++)
            target[i] = target[i] with { Opacity = target[i].Opacity * p };
        return target;
    }

    private static RayStroke Radial(double a, double inner, double outer, double width)
    {
        var mid = (inner + outer) / 2;
        return new(Math.Sin(a) * mid, -Math.Cos(a) * mid, a - Math.PI / 2, (outer - inner) / 2, width);
    }

    private static RayStroke[] Petals(double size, double y = 0, double openness = 1, bool thin = false)
    {
        var rays = new RayStroke[Bars + 1];
        for (var i = 0; i < Bars; i++)
        {
            var slot = i % 4 - 1.5;
            var direction = Tail + Math.Tau * (4 * (i / 4) + 1.5) / Bars;
            var a = direction + slot * (thin ? .19 : .145) * openness;
            var r = Radial(a, size * (1 - (.28 + .24 * Crest(a))) * .82,
                size * (1 - .10 * Math.Abs(slot)), thin ? .065 : .12);
            rays[i] = r with { Y = r.Y + y };
        }
        return rays;
    }

    private static RayStroke MovePetal(RayStroke r, double direction, double turn, double x, double y, double pivot = .34)
    {
        var pivotX = pivot * Math.Sin(direction);
        var pivotY = -pivot * Math.Cos(direction);
        var dx = r.X - pivotX;
        var dy = r.Y - pivotY;
        return r with
        {
            X = pivotX + dx * Math.Cos(turn) - dy * Math.Sin(turn) + x,
            Y = pivotY + dx * Math.Sin(turn) + dy * Math.Cos(turn) + y,
            Angle = r.Angle + turn
        };
    }

    private static RayStroke[] Flower(double time, double life, List<int>? sources)
    {
        var rays = Petals(.76, thin: true);
        rays[Bars] = Radial(Tail, .83, 1.03, .10);
        var extras = new List<RayStroke>();
        var cycle = (int)(time / 2.4);
        var local = time % 2.4;
        Depart((1 + cycle * 5) % 6, local - .18);
        if (cycle == 0) Depart(4, local - .58);
        return [.. rays, .. extras];

        void Depart(int petal, double age)
        {
            if (age <= 0 || age >= 1.35 || life == 0) return;
            var direction = Tail + Math.Tau * (petal * 4 + 1.5) / Bars;
            var loosen = Math.Clamp(age / .25, 0, 1);
            var wobble = .13 * Math.Sin(Math.Tau * loosen) * Math.Sin(Math.PI * loosen);
            var fall = Math.Clamp((age - .25) / 1.1, 0, 1);
            var sway = .15 * Math.Sin(Math.Tau * fall * 1.5) * Math.Sin(Math.PI * fall);
            var turn = wobble + .7 * fall + .17 * Math.Sin(Math.Tau * fall);
            var growth = Ease((age - .25) / .95);
            for (var j = 0; j < 4; j++)
            {
                var i = petal * 4 + j;
                var r = rays[i];
                if (age < .25)
                {
                    rays[i] = MovePetal(r, direction, wobble * life, 0, 0);
                    continue;
                }
                var falling = MovePetal(r, direction, turn, sway, .92 * fall * fall + .08 * fall, .55);
                sources?.Add(i);
                extras.Add(falling with
                {
                    Angle = falling.Angle + (j - 1.5) * .17 * fall,
                    Half = r.Half * (1 - .24 * fall),
                    Width = r.Width * (1 - .24 * fall),
                    Opacity = (1 - Ease(fall)) * life
                });
                var growing = r with { X = r.X * growth, Y = r.Y * growth, Half = r.Half * growth,
                    Width = r.Width * growth, Opacity = growth };
                rays[i] = RaySignShape.Blend(r, growing, life);
            }
        }
    }

    private static RayStroke[] Bud(double p, double time, double life)
    {
        var opening = Ease((p - .38) / .62);
        var sway = .07 * Math.Sin(Math.Tau * time / 2.4) * life * opening;
        var rays = Petals(.32, -.08, .42);
        var open = Petals(.77, -.31);
        for (var i = 0; i < Bars; i++)
        {
            var next = RaySignShape.Blend(rays[i], open[i], opening);
            rays[i] = next with { X = next.X + sway, Angle = next.Angle + sway * .5 };
        }
        rays[Bars] = new(sway * .45, Mix(.28, .54, opening), Math.PI / 2 - sway,
            Mix(.15, .37, opening), .10);
        return rays;
    }

    private static RayStroke[] Wave(double phase, double life)
    {
        var rays = new RayStroke[Bars + 1];
        for (var i = 0; i < Bars; i++)
        {
            var behind = (Tail + phase - Angle(i) + Math.Tau) % Math.Tau;
            var wave = Math.Exp(-Math.Pow(behind - .55, 2) / .36) * life;
            rays[i] = Radial(Angle(i), 1 - (.15 + .19 * Crest(Angle(i))) * (1 + .26 * wave),
                1 + .075 * wave, .10);
        }
        rays[Bars] = Radial(Tail + phase, 1.12, 1.26, .10);
        return rays;
    }

    private static RayStroke[] Wind(double time, double life)
    {
        var rays = RaySignShape.Ring(Bars);
        var breeze = .24 + .12 * Math.Sin(Math.Tau * time / 2.4) * life;
        for (var i = 0; i < Bars; i++)
        {
            var r = rays[i];
            var tilt = breeze * (1 + .28 * Math.Sin(Angle(i) - Math.Tau * time / 2.4) * life);
            rays[i] = r with { Angle = r.Angle + tilt, Half = r.Half * (1 + .12 * Math.Sin(3 * Angle(i)) * life) };
        }
        rays[Bars] = rays[Bars] with { Angle = rays[Bars].Angle + breeze };
        return rays;
    }
}

internal sealed class HeaderBloomMotion
{
    private const double Transition = .6;
    private static double Duration(HeaderBloomKind kind) => kind == HeaderBloomKind.Flower ? 2 : 2 * SignLife.Lap;
    private HeaderBloomKind next = HeaderBloomKind.Flower;
    private HeaderBloomKind kind;
    private bool hovered;
    private double time;
    private RayStroke[]? previous;
    private int[] previousSources = [];
    private readonly List<int> sources = [];
    private double progressFrom;

    public IReadOnlyList<int> Sources => sources;
    public bool Moving => hovered || previous != null;
    public double Progress => RaySignShape.Mix(progressFrom, hovered ? 1 : 0, Blend);
    internal HeaderBloomKind Kind => kind;
    private double Blend => RaySignShape.Smooth(time / Transition);

    public void Enter(bool allowed = true)
    {
        if (!allowed) { Reset(); return; }
        if (hovered) return;
        BeginNext();
        hovered = true;
    }

    private void Capture()
    {
        var progress = Progress;
        previous = Frame();
        previousSources = [.. sources];
        progressFrom = progress;
        time = 0;
    }

    private void BeginNext()
    {
        Capture();
        kind = next;
        next = HeaderBloom.Next(next);
    }

    public void Leave()
    {
        if (!hovered) return;
        Capture();
        hovered = false;
    }

    public void Advance(double seconds, bool allowed = true)
    {
        if (!allowed) { Reset(); return; }
        seconds = Math.Max(0, seconds);
        while (hovered && time + seconds >= Duration(kind))
        {
            seconds -= Duration(kind) - time;
            time = Duration(kind);
            BeginNext();
        }
        time += seconds;
        if (time >= Transition) previous = null;
        if (!Moving) Reset();
    }

    public RayStroke[] Frame()
    {
        sources.Clear();
        var rays = hovered
            ? HeaderBloom.Frame(kind, 1, time, 1, sources: sources, budProgress: Blend)
            : RaySignShape.Ring(RaySignShape.LogoBars);
        if (previous == null || Blend >= 1) return rays;
        var blend = Blend;
        var count = RaySignShape.LogoBars + 1;
        for (var i = 0; i < count; i++)
            rays[i] = RaySignShape.Blend(previous[i], rays[i], blend);
        for (var i = count; i < rays.Length; i++)
            rays[i] = rays[i] with { Opacity = rays[i].Opacity * blend };
        sources.AddRange(previousSources);
        return [.. rays, .. previous.Skip(count).Select(r => r with { Opacity = r.Opacity * (1 - blend) })];
    }

    public void Reset()
    {
        hovered = false;
        previous = null;
        previousSources = [];
        sources.Clear();
        time = progressFrom = 0;
    }
}
