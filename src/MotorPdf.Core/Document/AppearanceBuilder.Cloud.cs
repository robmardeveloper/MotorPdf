namespace MotorPdf.Core;

/// <summary>
/// The cloudy border effect (BE /S /C, 12.5.4) of Square, Circle, Polygon and FreeText annotations. The standard only
/// says the border is "cloudy" with an intensity I from 0 to 2, so the shape is our own: circles ("bumps") centred on
/// the base outline, close enough to overlap, of which only the outer arcs are drawn. The base is Rect less RD for
/// Square and FreeText, the ellipse inscribed in it for Circle, and Vertices for Polygon.
/// </summary>
internal static partial class AppearanceBuilder
{
    /// <summary>Past this many bumps the border is drawn plain.</summary>
    internal const int MaxBumps = 10_000;

    // Our own sizes: the bump radius grows with I, and bumps are 1.5 radii apart so they overlap.
    private const double CloudRadiusBase = 3, CloudRadiusPerIntensity = 2, CloudSpacing = 1.5;

    /// <summary>Points of the polygon that stands for the ellipse of a cloudy Circle.</summary>
    private const int CloudEllipsePoints = 256;

    /// <summary>
    /// A cloud: a start point and cubic curves of six numbers each (two control points and the end point), with lines
    /// as curves whose control points lie on them. Closed back to the start.
    /// </summary>
    internal sealed record CloudOutline(double StartX, double StartY, List<double> Curves, int Bumps);

    /// <summary>The bump radius for intensity I and the border width: half the width is added so thick borders still show bumps.</summary>
    internal static double CloudRadius(double intensity, double lineWidth) =>
        CloudRadiusBase + CloudRadiusPerIntensity * intensity + lineWidth / 2;

    /// <summary>The four corners of a box, anticlockwise.</summary>
    internal static List<(double X, double Y)> BoxOutline(Rect box) =>
        [(box.X0, box.Y0), (box.X1, box.Y0), (box.X1, box.Y1), (box.X0, box.Y1)];

    /// <summary>The ellipse inscribed in a box as a fine polygon, anticlockwise.</summary>
    internal static List<(double X, double Y)> EllipseOutline(Rect box)
    {
        double cx = (box.X0 + box.X1) / 2, cy = (box.Y0 + box.Y1) / 2, rx = box.Width / 2, ry = box.Height / 2;
        var points = new List<(double, double)>(CloudEllipsePoints);
        for (int i = 0; i < CloudEllipsePoints; i++)
        {
            double a = 2 * Math.PI * i / CloudEllipsePoints;
            points.Add((cx + rx * Math.Cos(a), cy + ry * Math.Sin(a)));
        }
        return points;
    }

    /// <summary>
    /// The cloud around a closed outline, or null when the outline is odd and the border should be drawn plain: fewer
    /// than 3 points, a number that is not finite, a side of length 0 (a repeated vertex), an area of almost 0, sides
    /// that cross, or more than <see cref="MaxBumps"/> bumps. A last point equal to the first only closes the outline
    /// and is dropped. With <paramref name="pinCorners"/> a bump is centred on every vertex and the others are spread
    /// evenly along each side. Without it (the ellipse) they are spread evenly along the whole outline.
    /// </summary>
    internal static CloudOutline? Cloud(List<(double X, double Y)> outline, bool pinCorners, double radius)
    {
        if (!double.IsFinite(radius) || radius <= 0) return null;
        var p = new List<(double X, double Y)>(outline);
        if (p.Count > 1 && p[^1] == p[0]) p.RemoveAt(p.Count - 1);
        if (p.Count < 3 || p.Exists(q => !double.IsFinite(q.X) || !double.IsFinite(q.Y))) return null;

        int n = p.Count;
        double perimeter = 0, area = 0;
        for (int i = 0; i < n; i++)
        {
            var (a, b) = (p[i], p[(i + 1) % n]);
            perimeter += Distance(a, b);
            area += a.X * b.Y - b.X * a.Y;
        }
        area /= 2;
        if (!double.IsFinite(perimeter) || !double.IsFinite(area)) return null;
        for (int i = 0; i < n; i++)
            if (Distance(p[i], p[(i + 1) % n]) <= perimeter * 1e-6) return null;
        if (Math.Abs(area) <= perimeter * perimeter * 1e-6) return null;
        if (area < 0) p.Reverse();

        // How many bumps, before anything is built: a huge outline must not allocate them.
        double spacing = CloudSpacing * radius;
        double count = 0;
        if (pinCorners)
            for (int i = 0; i < n; i++) count += Math.Max(1, Math.Ceiling(Distance(p[i], p[(i + 1) % n]) / spacing));
        else count = Math.Max(3, Math.Ceiling(perimeter / spacing));
        if (count > MaxBumps) return null;
        if (Crosses(p)) return null;

        var (centres, concave) = PlaceBumps(p, pinCorners, perimeter, spacing, (int)count);

        // Where each bump meets the next, on the outer side.
        int m = centres.Count;
        var meet = new (double X, double Y)[m];
        for (int i = 0; i < m; i++)
        {
            var (a, b) = (centres[i], centres[(i + 1) % m]);
            double d = Distance(a, b);
            if (d <= 0 || d >= 2 * radius) return null;
            double ux = (b.X - a.X) / d, uy = (b.Y - a.Y) / d;
            double h = Math.Sqrt(radius * radius - d * d / 4);
            meet[i] = ((a.X + b.X) / 2 + h * uy, (a.Y + b.Y) / 2 - h * ux);
        }

        var curves = new List<double>(m * 12);
        for (int i = 0; i < m; i++)
        {
            var start = meet[(i + m - 1) % m];
            var end = meet[i];
            var c = centres[i];
            if (concave[i])
            {
                // At an inward corner the neighbours cover this bump: join them straight, as a curve along the line.
                double dx = (end.X - start.X) / 3, dy = (end.Y - start.Y) / 3;
                curves.AddRange([start.X + dx, start.Y + dy, end.X - dx, end.Y - dy, end.X, end.Y]);
                continue;
            }
            double a0 = Math.Atan2(start.Y - c.Y, start.X - c.X), a1 = Math.Atan2(end.Y - c.Y, end.X - c.X);
            double sweep = a1 - a0;
            while (sweep <= 0) sweep += 2 * Math.PI;
            while (sweep > 2 * Math.PI) sweep -= 2 * Math.PI;
            Arc(curves, c.X, c.Y, radius, a0, sweep);
        }
        var first = meet[m - 1];
        return new CloudOutline(first.X, first.Y, curves, m);
    }

    /// <summary>
    /// The centre of each bump, and whether it sits on an inward corner. With <paramref name="pinCorners"/> one bump is
    /// on every vertex and the rest spread along each side, without it they are spread along the whole outline.
    /// </summary>
    private static (List<(double X, double Y)> Centres, List<bool> Concave) PlaceBumps(List<(double X, double Y)> p,
        bool pinCorners, double perimeter, double spacing, int count)
    {
        int n = p.Count;
        var centres = new List<(double X, double Y)>(count);
        var concave = new List<bool>(count);
        if (pinCorners)
        {
            for (int i = 0; i < n; i++)
            {
                var (a, b) = (p[i], p[(i + 1) % n]);
                int steps = (int)Math.Max(1, Math.Ceiling(Distance(a, b) / spacing));
                for (int k = 0; k < steps; k++)
                {
                    double t = (double)k / steps;
                    centres.Add((a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y)));
                    // A corner that turns right on an anticlockwise outline points inwards.
                    concave.Add(k == 0 && Cross(p[(i + n - 1) % n], a, b) < 0);
                }
            }
        }
        else
        {
            int total = count, side = 0;
            double step = perimeter / total, walked = 0, sideLength = Distance(p[0], p[1]);
            for (int k = 0; k < total; k++)
            {
                double at = k * step;
                while (walked + sideLength < at && side < n - 1)
                {
                    walked += sideLength;
                    side++;
                    sideLength = Distance(p[side], p[(side + 1) % n]);
                }
                var (a, b) = (p[side], p[(side + 1) % n]);
                double t = Math.Clamp((at - walked) / sideLength, 0, 1);
                centres.Add((a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y)));
                concave.Add(false);
            }
        }
        return (centres, concave);
    }

    /// <summary>An anticlockwise arc as cubic curves of at most a quarter turn each.</summary>
    private static void Arc(List<double> curves, double cx, double cy, double r, double from, double sweep)
    {
        int pieces = Math.Max(1, (int)Math.Ceiling(sweep / (Math.PI / 2) - 1e-9));
        double delta = sweep / pieces, k = 4.0 / 3 * Math.Tan(delta / 4);
        for (int i = 0; i < pieces; i++)
        {
            double t0 = from + i * delta, t1 = t0 + delta;
            double c0 = Math.Cos(t0), s0 = Math.Sin(t0), c1 = Math.Cos(t1), s1 = Math.Sin(t1);
            curves.AddRange([
                cx + r * (c0 - k * s0), cy + r * (s0 + k * c0),
                cx + r * (c1 + k * s1), cy + r * (s1 - k * c1),
                cx + r * c1, cy + r * s1,
            ]);
        }
    }

    private static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));

    /// <summary>Positive when a, b, c turn left.</summary>
    private static double Cross((double X, double Y) a, (double X, double Y) b, (double X, double Y) c) =>
        (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    /// <summary>True if two sides that are not neighbours touch or cross. Quadratic, but there are at most <see cref="MaxBumps"/> sides.</summary>
    private static bool Crosses(List<(double X, double Y)> p)
    {
        int n = p.Count;
        for (int i = 0; i < n; i++)
        {
            var (a, b) = (p[i], p[(i + 1) % n]);
            double ax0 = Math.Min(a.X, b.X), ax1 = Math.Max(a.X, b.X), ay0 = Math.Min(a.Y, b.Y), ay1 = Math.Max(a.Y, b.Y);
            for (int j = i + 2; j < n; j++)
            {
                if (i == 0 && j == n - 1) continue;
                var (c, d) = (p[j], p[(j + 1) % n]);
                if (Math.Max(c.X, d.X) < ax0 || Math.Min(c.X, d.X) > ax1 || Math.Max(c.Y, d.Y) < ay0 || Math.Min(c.Y, d.Y) > ay1) continue;
                if (SegmentsMeet(a, b, c, d)) return true;
            }
        }
        return false;
    }

    private static bool SegmentsMeet((double X, double Y) a, (double X, double Y) b, (double X, double Y) c, (double X, double Y) d)
    {
        double d1 = Cross(c, d, a), d2 = Cross(c, d, b), d3 = Cross(a, b, c), d4 = Cross(a, b, d);
        if (((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0))) return true;
        return (d1 == 0 && Within(c, d, a)) || (d2 == 0 && Within(c, d, b)) || (d3 == 0 && Within(a, b, c)) || (d4 == 0 && Within(a, b, d));
    }

    /// <summary>For a point on the line through a and b: whether it lies between them.</summary>
    private static bool Within((double X, double Y) a, (double X, double Y) b, (double X, double Y) q) =>
        q.X >= Math.Min(a.X, b.X) && q.X <= Math.Max(a.X, b.X) && q.Y >= Math.Min(a.Y, b.Y) && q.Y <= Math.Max(a.Y, b.Y);

    /// <summary>Fills the cloud with IC and strokes it with the border, with round joins so the cusps stay inside.</summary>
    private static void WriteCloud(ContentWriter w, CloudOutline cloud, BorderStyle border, string? stroke, string? fill)
    {
        w.Line("q");
        if (stroke is not null)
        {
            border.Write(w, stroke);
            w.Line("1 j");
        }
        if (fill is not null) w.Line(fill);
        w.Op("m", cloud.StartX, cloud.StartY);
        var c = cloud.Curves;
        for (int i = 0; i + 5 < c.Count; i += 6) w.Op("c", c[i], c[i + 1], c[i + 2], c[i + 3], c[i + 4], c[i + 5]);
        w.Line("h");
        w.Line(stroke is null ? "f" : fill is null ? "S" : "B");
        w.Line("Q");
    }

    private readonly partial struct Shape
    {
        /// <summary>The intensity of a cloudy border (BE /S /C), from 0 to 2, or null when the border is plain.</summary>
        private double? CloudIntensity()
        {
            if (annot.GetDictionary(file, "BE") is not { } be || be.GetName(file, "S") != "C") return null;
            return be.GetNumber(file, "I") is double i && double.IsFinite(i) ? Math.Clamp(i, 0, 2) : 0;
        }

        /// <summary>
        /// The base box of a cloud: Rect less RD, but at least <paramref name="reach"/> in from each side, so the bumps
        /// and their stroke stay inside Rect. Null when nothing is left.
        /// </summary>
        private Rect? CloudBox(double reach)
        {
            var d = Numbers("RD", 4);
            bool valid = d is { Count: >= 4 } && !d.Exists(v => v < 0) && d[0] + d[2] < rect.Width && d[1] + d[3] < rect.Height;
            double left = Math.Max(valid ? d![0] : 0, reach), top = Math.Max(valid ? d![1] : 0, reach);
            double right = Math.Max(valid ? d![2] : 0, reach), bottom = Math.Max(valid ? d![3] : 0, reach);
            var box = new Rect(rect.X0 + left, rect.Y0 + bottom, rect.X1 - right, rect.Y1 - top);
            return box.Width > 0 && box.Height > 0 ? box : null;
        }

        /// <summary>A cloudy Square or Circle. False when the border is plain or the cloud cannot be made.</summary>
        private bool CloudyClosed(ContentWriter w, bool ellipse, BorderStyle border, string? stroke, string? fill)
        {
            if (CloudIntensity() is not double intensity) return false;
            double radius = CloudRadius(intensity, border.Width);
            if (CloudBox(radius + (stroke is null ? 0 : border.Width / 2)) is not { } box) return false;
            var outline = ellipse ? EllipseOutline(box) : BoxOutline(box);
            if (Cloud(outline, pinCorners: !ellipse, radius) is not { } cloud) return false;
            WriteCloud(w, cloud, border, stroke, fill);
            return true;
        }

        /// <summary>A cloudy Polygon: the bumps go outwards from Vertices. False when the border is plain or the outline is odd.</summary>
        private bool CloudyPolygon(ContentWriter w, BorderStyle border, string? stroke, string? fill)
        {
            if (CloudIntensity() is not double intensity) return false;
            // Every number must be there and finite, in pairs: a broken entry leaves the border plain.
            if (file.Resolve(annot.GetRaw("Vertices")) is not PdfArray raw || raw.Count > MaxCoordinates) return false;
            var v = Numbers("Vertices", MaxCoordinates);
            if (v is null || v.Count != raw.Count || v.Count % 2 != 0) return false;
            var outline = new List<(double X, double Y)>(v.Count / 2);
            for (int i = 0; i + 1 < v.Count; i += 2) outline.Add((v[i], v[i + 1]));
            if (Cloud(outline, pinCorners: true, CloudRadius(intensity, border.Width)) is not { } cloud) return false;
            WriteCloud(w, cloud, border, stroke, fill);
            return true;
        }

        /// <summary>The cloud of a free text annotation and the box its text goes in, or null for a plain border.</summary>
        private (CloudOutline Cloud, Rect Box)? CloudyFreeText(BorderStyle border, bool stroked)
        {
            if (CloudIntensity() is not double intensity) return null;
            double radius = CloudRadius(intensity, border.Width);
            if (CloudBox(radius + (stroked ? border.Width / 2 : 0)) is not { } box) return null;
            return Cloud(BoxOutline(box), pinCorners: true, radius) is { } cloud ? (cloud, box) : null;
        }
    }
}
