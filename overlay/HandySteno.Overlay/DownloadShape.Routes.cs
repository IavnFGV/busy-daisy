namespace HandySteno.Overlay;

internal sealed partial class DownloadShape
{
    private static Route VesselRoute(double a, Ray home)
    {
        var sweep = ((a % Tau + Tau) % Tau) - Math.PI;
        var direction = Side(sweep);
        var orbit = sweep - direction * Math.Min(Math.Abs(sweep), .21);
        var radius = Length(home.X, home.Y);
        var points = new List<Sample> { Point(Math.PI) };
        if (orbit != 0)
            for (var i = 1; i <= 80; i++) Append(points, Point(Math.PI + orbit * i / 80));
        var dock = points[^1];
        var forward = Point(Math.PI + orbit + direction * .001);
        var lead = (Math.Abs(sweep) < .04 ? .15 : .095) / Length(forward.X - dock.X, forward.Y - dock.Y);
        var x1 = dock.X + (forward.X - dock.X) * lead;
        var y1 = dock.Y + (forward.Y - dock.Y) * lead;
        var x2 = home.X * (1 - .057 / radius);
        var y2 = home.Y * (1 - .057 / radius);
        for (var i = 1; i <= 40; i++)
        {
            var p = i / 40.0;
            var q = 1 - p;
            Append(points, new(
                q * q * q * dock.X + 3 * q * q * p * x1 + 3 * q * p * p * x2 + p * p * p * home.X,
                q * q * q * dock.Y + 3 * q * q * p * y1 + 3 * q * p * p * y2 + p * p * p * home.Y, 0, 0));
        }
        Headings(points, home.A, Math.PI);
        return new(points.ToArray());

        static Sample Point(double turn)
        {
            var north = Math.Min(turn, Tau - turn);
            var r = .689 + .079 * Ease(Clamp((.55 - north) / .55));
            return new(r * Math.Sin(turn), -r * Math.Cos(turn), 0, 0);
        }
    }

    private static Route TopRoute(Ray home, double turn)
    {
        const double join = .46, radius = .70;
        var side = Side(turn);
        var north = Math.Abs(turn);
        var atJoin = Orbit(join);
        var curveStart = 0.0;
        if (north < join)
        {
            var low = 0.0;
            var high = 1.0;
            for (var i = 0; i < 32; i++)
            {
                var mid = (low + high) / 2;
                var point = Bend(mid);
                if (Math.Atan2(Math.Abs(point.X), -point.Y) > north) low = mid;
                else high = mid;
            }
            curveStart = north < 1e-8 ? 1 : high;
        }
        var points = new List<Sample> { new(home.X, home.Y, 0, 0) };
        Append(points, north >= join ? Orbit(north) : Bend(curveStart), 1e-8);
        var approach = points[^1].Distance;
        if (north >= join)
            for (var i = 1; i <= 96; i++) Append(points, Orbit(Lerp(north, join, i / 96.0)), 1e-8);
        for (var i = 0; i <= 64; i++) Append(points, Bend(Lerp(curveStart, 1, i / 64.0)), 1e-8);
        Headings(points, Math.PI / 2, null);
        return new(points.ToArray(), approach);

        Sample Orbit(double a) => new(side * radius * Math.Sin(a), -radius * Math.Cos(a), 0, 0);
        Sample Bend(double p)
        {
            var q = 1 - p;
            return new(q * q * q * atJoin.X + 3 * q * q * p * (atJoin.X - side * .15),
                q * q * q * atJoin.Y + 3 * q * q * p * (atJoin.Y - .074) - 3 * q * p * p * .85 + p * p * p * TopGate, 0, 0);
        }
    }

    private static (TopDrop[], double, int) MakeTopIntro()
    {
        var drops = Drops.Select(drop =>
        {
            var home = drop.Home;
            var turn = Round(Math.Atan2(home.X, -home.Y) * Count / Tau);
            var sweep = Math.Abs(Math.Atan2(Math.Sin(drop.A - Angles[Tail]), Math.Cos(drop.A - Angles[Tail])));
            return new TopDrop(drop, turn, 1.41 + .25 * sweep / Math.PI, TopRoute(home, turn * Tau / Count));
        }).ToArray();
        var order = drops.OrderBy(drop => Math.Abs(drop.Turn)).ThenBy(drop => drop.Turn).ToArray();
        const int capacity = Count * 11 / 12;
        for (var i = 0; i < Count; i++)
        {
            var drop = order[i];
            drop.Enter = Lerp(1.785, 2.705, (double)i / (Count - 1));
            drop.Join = drop.Enter - (drop.Route.Length - drop.Route.Approach) / TopSpeed;
            var surface = FillEdge(Clamp(1 - (double)i / capacity));
            drop.Land = drop.Enter + (surface - TopHalf - TopWidth / 2 - TopGate) / TopSpeed;
        }
        return (drops, order[^1].Land, capacity);
    }

    private static Ray? TopRay(TopDrop drop, double time)
    {
        if (time < drop.Depart || time >= drop.Land) return null;
        if (time >= drop.Enter) return new(0, TopGate + TopSpeed * (time - drop.Enter), Math.PI / 2, TopHalf, TopWidth);
        const double ramp = .020;
        var route = drop.Route;
        var duration = drop.Join - drop.Depart;
        var cruise = (route.Approach - TopSpeed * ramp / 2) / (duration - ramp / 2);
        var age = time - drop.Depart;
        var accel = Math.Max(0, age - duration + ramp);
        var distance = time >= drop.Join ? route.Length - TopSpeed * (drop.Enter - time)
            : cruise * age + (TopSpeed - cruise) * accel * accel / (2 * ramp);
        return AtDistance(route, distance, TopHalf, TopWidth);
    }

    private static int Side(double sign) => sign < 0 ? -1 : 1;

    private static void Append(List<Sample> points, Sample next, double threshold = -1)
    {
        var last = points[^1];
        var step = Length(next.X - last.X, next.Y - last.Y);
        if (step > threshold) points.Add(next with { Distance = last.Distance + step });
    }

    private static void Headings(List<Sample> points, double end, double? heading)
    {
        for (var i = 0; i < points.Count; i++)
        {
            var from = points[Math.Max(0, i - 1)];
            var to = points[Math.Min(i + 1, points.Count - 1)];
            var tangent = i == points.Count - 1 ? end : Math.Atan2(to.Y - from.Y, to.X - from.X);
            heading = heading is { } before ? before + Turn(before, tangent) : tangent;
            points[i] = points[i] with { A = heading.Value };
        }
    }

    private static Ray AtDistance(Route route, double distance, double half, double width)
    {
        var points = route.Points;
        var low = 0;
        var high = points.Length - 1;
        while (high - low > 1)
        {
            var mid = (high + low) / 2;
            if (points[mid].Distance <= distance) low = mid;
            else high = mid;
        }
        var a = points[low];
        var b = points[high];
        var step = Clamp((distance - a.Distance) / (b.Distance - a.Distance));
        return new(Lerp(a.X, b.X, step), Lerp(a.Y, b.Y, step), Lerp(a.A, b.A, step), half, width);
    }

    private static Ray FlightRay(Route route, double p) => AtDistance(route, route.Length * Lerp(p, Ease(p), .42), DropHalf, DropWidth);

    private static bool Clear(Flight first, Flight second)
    {
        const double clearance = DropWidth + 2 * DropHalf;
        var speed = 1.21 * (first.Route.Length / (first.Arrive - first.Start) +
            second.Route.Length / (second.Arrive - second.Start));
        for (var time = second.Start; time < first.Arrive;)
        {
            var a = FlightRay(first.Route, first.Progress(time));
            var b = FlightRay(second.Route, second.Progress(time));
            var spare = Length(a.X - b.X, a.Y - b.Y) - clearance;
            if (spare < .002) return false;
            time += spare / speed;
        }
        return true;
    }

    private static void DrawDrop(Drawing drawing, Drop drop, double p)
    {
        var opacity = Ease(Clamp(p / .16)) * (1 - Dock(p));
        var tint = Mix(drawing.At(Angles[Tail]), drawing.At(drop.A), Ease(p));
        drawing.Stroke(FlightRay(drop.Route, p), tint, opacity, 0);
    }
}
