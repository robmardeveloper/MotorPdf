namespace MotorPdf.Graphics.Raster;

/// <summary>
/// Turns polylines into the filled outline of the stroke.
/// <para>
/// The stroke is built as a union of simple convex pieces: one rectangle per segment, one wedge per join and one shape
/// per cap. Every piece is emitted with the same orientation, so filling them all with the non-zero rule paints exactly
/// their union. Neighbouring pieces share their common edges point for point, so those edges cancel and leave no seam.
/// This is simpler and more robust than tracing one offset outline (no self-intersection cases to repair) and it is
/// always geometrically right.
/// </para>
/// <para>
/// The polylines can be in user space: <see cref="Emit"/> maps every point with the given matrix, so that a non-uniform
/// CTM gives elliptical round joins and slanted widths, as the PDF model requires.
/// </para>
/// </summary>
internal sealed class Stroker
{
    private readonly CoverageRasterizer _out;
    private readonly Matrix _toDevice;
    private readonly double _halfWidth;
    private readonly LineCap _cap;
    private readonly LineJoin _join;
    private readonly double _miterLimit;
    private readonly double _tolerance;
    private readonly double _epsilon;
    private readonly List<(double X, double Y)> _polygon = [];
    private readonly List<(double X, double Y)> _points = [];

    /// <param name="tolerance">Largest distance allowed between a true arc and its straight segments, in polyline units.</param>
    public Stroker(CoverageRasterizer output, in Matrix toDevice, double lineWidth, LineCap cap, LineJoin join,
        double miterLimit, double tolerance)
    {
        _out = output;
        _toDevice = toDevice;
        _halfWidth = lineWidth / 2;
        _cap = cap;
        _join = join;
        _miterLimit = double.IsFinite(miterLimit) && miterLimit >= 1 ? miterLimit : 10;
        _tolerance = tolerance > 0 && double.IsFinite(tolerance) ? tolerance : 0.1;
        _epsilon = Math.Max(_halfWidth * 1e-9, 1e-12);
    }

    public void Stroke(Polyline line)
    {
        // Drop repeated points: a segment of zero length has no direction.
        _points.Clear();
        foreach (var p in line.Points)
        {
            if (_points.Count == 0 || Distance(_points[^1], p) > _epsilon) _points.Add(p);
        }

        bool closed = line.Closed;
        if (closed && _points.Count > 1 && Distance(_points[^1], _points[0]) <= _epsilon) _points.RemoveAt(_points.Count - 1);

        if (_points.Count == 1)
        {
            Dot(_points[0], line.Direction);
            return;
        }

        if (_points.Count == 0) return;
        if (closed && _points.Count == 2)
        {
            // There and back. Drawing both segments would paint the antialiased edges twice, so the segment is drawn
            // once and each end gets what a 180 degree join gives: a half disc for round joins, nothing otherwise.
            Segment(_points[0], _points[1]);
            var d = Unit(_points[0], _points[1]);
            var cap = _join == LineJoin.Round ? LineCap.Round : LineCap.Butt;
            Cap(_points[0], (-d.X, -d.Y), cap);
            Cap(_points[1], d, cap);
            return;
        }

        int n = _points.Count;
        int segments = closed ? n : n - 1;
        for (int i = 0; i < segments; i++) Segment(_points[i], _points[(i + 1) % n]);

        if (closed)
        {
            for (int i = 0; i < n; i++) Join(_points[(i + n - 1) % n], _points[i], _points[(i + 1) % n]);
        }
        else
        {
            for (int i = 1; i < n - 1; i++) Join(_points[i - 1], _points[i], _points[i + 1]);
            var start = Unit(_points[0], _points[1]);
            var end = Unit(_points[n - 2], _points[n - 1]);
            Cap(_points[0], (-start.X, -start.Y), _cap);
            Cap(_points[n - 1], end, _cap);
        }
    }

    // ---- Pieces ----

    private void Segment((double X, double Y) a, (double X, double Y) b)
    {
        var d = Unit(a, b);
        double nx = -d.Y * _halfWidth, ny = d.X * _halfWidth;
        Begin();
        Add(a.X + nx, a.Y + ny);
        Add(b.X + nx, b.Y + ny);
        Add(b.X - nx, b.Y - ny);
        Add(a.X - nx, a.Y - ny);
        Emit();
    }

    private void Join((double X, double Y) prev, (double X, double Y) p, (double X, double Y) next)
    {
        var d0 = Unit(prev, p);
        var d1 = Unit(p, next);
        double cross = d0.X * d1.Y - d0.Y * d1.X;
        double dot = d0.X * d1.X + d0.Y * d1.Y;
        if (Math.Abs(cross) < 1e-12 && dot > 0) return; // straight on: the rectangles already meet

        // The join fills the gap on the outer side of the turn.
        double side = cross > 0 ? -1 : 1;
        double n0x = -d0.Y * side, n0y = d0.X * side;
        double n1x = -d1.Y * side, n1y = d1.X * side;
        double ax = p.X + n0x * _halfWidth, ay = p.Y + n0y * _halfWidth;
        double bx = p.X + n1x * _halfWidth, by = p.Y + n1y * _halfWidth;

        switch (_join)
        {
            case LineJoin.Round:
            {
                // Arc from a to b around p, on the outer side (the side d0 - d1 points to).
                double start = Math.Atan2(n0y, n0x);
                double sweep = Math.Atan2(n1y, n1x) - start;
                if (sweep > Math.PI) sweep -= 2 * Math.PI;
                if (sweep < -Math.PI) sweep += 2 * Math.PI;
                double mid = start + sweep / 2;
                if (Math.Cos(mid) * (d0.X - d1.X) + Math.Sin(mid) * (d0.Y - d1.Y) < 0) sweep -= Math.Sign(sweep) * 2 * Math.PI;
                Begin();
                Add(p.X, p.Y);
                Arc(p, start, sweep);
                Emit();
                break;
            }

            case LineJoin.Miter when dot > -1 + 1e-12:
            {
                // Miter length / line width = 1 / sin(phi / 2), phi being the angle between the segments.
                double cosHalfTurn = Math.Sqrt((1 + dot) / 2);
                if (1 / cosHalfTurn <= _miterLimit)
                {
                    double k = _halfWidth / (1 + dot);
                    Begin();
                    Add(p.X, p.Y);
                    Add(ax, ay);
                    Add(p.X + (n0x + n1x) * k, p.Y + (n0y + n1y) * k);
                    Add(bx, by);
                    Emit();
                    break;
                }

                goto default;
            }

            default:
                Begin();
                Add(p.X, p.Y);
                Add(ax, ay);
                Add(bx, by);
                Emit();
                break;
        }
    }

    /// <param name="outward">Unit direction pointing away from the line.</param>
    private void Cap((double X, double Y) p, (double X, double Y) outward, LineCap cap)
    {
        double nx = -outward.Y * _halfWidth, ny = outward.X * _halfWidth;
        switch (cap)
        {
            case LineCap.Square:
            {
                double ex = outward.X * _halfWidth, ey = outward.Y * _halfWidth;
                Begin();
                Add(p.X + nx, p.Y + ny);
                Add(p.X - nx, p.Y - ny);
                Add(p.X - nx + ex, p.Y - ny + ey);
                Add(p.X + nx + ex, p.Y + ny + ey);
                Emit();
                break;
            }

            case LineCap.Round:
            {
                // Half disc from +n through the outward direction to -n.
                double start = Math.Atan2(ny, nx);
                double mid = start - Math.PI / 2;
                double sweep = Math.Cos(mid) * outward.X + Math.Sin(mid) * outward.Y > 0 ? -Math.PI : Math.PI;
                Begin();
                Arc(p, start, sweep);
                Emit();
                break;
            }
        }
    }

    /// <summary>A zero-length subpath: a disc for round caps, a square for square caps, nothing for butt caps.</summary>
    private void Dot((double X, double Y) p, (double X, double Y) direction)
    {
        switch (_cap)
        {
            case LineCap.Round:
                Begin();
                Arc(p, 0, 2 * Math.PI);
                Emit();
                break;
            case LineCap.Square:
            {
                double dx = direction.X * _halfWidth, dy = direction.Y * _halfWidth;
                double nx = -dy, ny = dx;
                Begin();
                Add(p.X - dx + nx, p.Y - dy + ny);
                Add(p.X + dx + nx, p.Y + dy + ny);
                Add(p.X + dx - nx, p.Y + dy - ny);
                Add(p.X - dx - nx, p.Y - dy - ny);
                Emit();
                break;
            }
        }
    }

    // ---- Polygon output ----

    private void Begin() => _polygon.Clear();

    private void Add(double x, double y) => _polygon.Add((x, y));

    /// <summary>
    /// Points on the arc of radius half width, both ends included, with steps small enough for the tolerance.
    /// The inner points sit slightly outside the circle so that the polygon has the area of the true arc: without that,
    /// small round dots (dotted lines) would come out several percent too light. The two ends stay exactly on the circle
    /// so that they meet the neighbouring pieces.
    /// </summary>
    private void Arc((double X, double Y) c, double start, double sweep)
    {
        double r = _halfWidth;
        // Arcs are often small (caps and joins of thin lines), so they get a finer tolerance than curves.
        double tolerance = _tolerance / 4;
        double step = r > tolerance ? 2 * Math.Acos(1 - tolerance / r) : Math.PI / 2;
        // At least one point every 45 degrees, so that even a tiny dot is a proper polygon.
        double minimum = Math.Ceiling(Math.Abs(sweep) / (Math.PI / 4));
        int n = (int)Math.Clamp(Math.Max(Math.Ceiling(Math.Abs(sweep) / step), minimum), 2, 1000);
        // Fan of n triangles around the centre: the two end points at r, the others at R. Its area,
        // sin(a)/2 * (2rR + (n-2)R²), must equal the sector area n*a*r²/2. Solving for R:
        double angle = Math.Abs(sweep) / n;
        double k = angle > 1e-9 ? n * angle / Math.Sin(angle) : n;
        double outer = n == 2 ? r * k / 2 : r * (Math.Sqrt(1 + (n - 2) * k) - 1) / (n - 2);
        for (int i = 0; i <= n; i++)
        {
            double a = start + sweep * i / n;
            double radius = i == 0 || i == n ? r : outer;
            Add(c.X + radius * Math.Cos(a), c.Y + radius * Math.Sin(a));
        }
    }

    /// <summary>Sends the polygon to the rasterizer in device space, always with positive orientation.</summary>
    private void Emit()
    {
        int n = _polygon.Count;
        if (n < 3) return;
        double area = 0;
        for (int i = 0; i < n; i++)
        {
            var a = _polygon[i];
            var b = _polygon[(i + 1) % n];
            area += a.X * b.Y - b.X * a.Y;
        }

        if (area == 0 || !double.IsFinite(area)) return;
        bool reverse = area < 0;
        for (int k = 0; k < n; k++)
        {
            var a = _polygon[reverse ? n - 1 - k : k];
            var b = _polygon[reverse ? (2 * n - 2 - k) % n : (k + 1) % n];
            var (x0, y0) = _toDevice.Transform(a.X, a.Y);
            var (x1, y1) = _toDevice.Transform(b.X, b.Y);
            _out.AddLine(x0, y0, x1, y1);
        }
    }

    private static (double X, double Y) Unit((double X, double Y) a, (double X, double Y) b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, len = Math.Sqrt(dx * dx + dy * dy);
        return len > 0 ? (dx / len, dy / len) : (1, 0);
    }

    private static double Distance((double X, double Y) a, (double X, double Y) b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
