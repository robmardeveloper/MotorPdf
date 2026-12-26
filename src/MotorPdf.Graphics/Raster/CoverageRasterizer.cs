namespace MotorPdf.Graphics.Raster;

/// <summary>
/// Antialiased scanline rasterizer with exact area coverage.
/// <para>
/// How it works: every edge is cut at pixel borders. For each pixel it crosses, the edge adds two numbers to that pixel:
/// <c>cover</c>, the height it spans (signed by direction), and <c>area</c>, the part of that height lying to the left of
/// the edge inside the pixel. Sweeping a row from left to right and adding up <c>cover</c> gives the winding number of
/// each pixel, and <c>cover - area</c> corrects the pixels the edge actually passes through. The fill rule is applied to
/// that signed value: non-zero takes its absolute value capped at 1, even-odd folds it into 0..1.
/// </para>
/// <para>
/// Edges are stored once in device pixels and replayed band by band, so memory stays small however big the path or page.
/// Paths are always closed: a subpath that does not end where it started gets a closing edge, as filling requires.
/// </para>
/// </summary>
internal sealed class CoverageRasterizer : IPathSink, ILineTarget
{
    /// <summary>
    /// Flattening tolerance in device pixels. Chords always fall inside the curve, so a coarse tolerance shrinks
    /// every round shape: 0.2 px loses 0.8% of the area of a 20 px circle, 0.05 px about 0.2%.
    /// </summary>
    public const double Tolerance = 0.05;

    /// <summary>Coordinates are clamped to this range so that slope arithmetic never overflows.</summary>
    private const double CoordinateLimit = 1e9;

    private const int BandRows = 64;

    private double[] _segments = new double[256]; // x0 y0 x1 y1, in device pixels
    private int _segmentCount;
    private double _minX, _minY, _maxX, _maxY;
    private bool _invalid;

    private double _startX, _startY, _curX, _curY;
    private bool _hasCurrent;

    // Band accumulation buffers. Each row has Width + 1 cells: the last one collects what lies right of the band.
    private float[] _cover = [];
    private float[] _area = [];
    private int[] _rowMin = [];
    private int[] _rowMax = [];
    private byte[] _rowCoverage = [];
    private int _bandX, _bandY, _bandWidth, _bandHeight, _stride;

    public bool IsEmpty => _segmentCount == 0 || _invalid;

    /// <summary>
    /// True (the default) gives each pixel the part of it the shape covers. False paints whole pixels: every pixel the
    /// shape touches, as the scan conversion rule of PDF asks (any part of the pixel inside the shape), is fully covered
    /// and the rest is not. "Touches" means a coverage that would not round to 0, so no pixel is added to the ones the
    /// antialiased drawing paints, and the rounding noise of the sums never paints a pixel the shape does not reach.
    /// </summary>
    public bool Antialiasing { get; set; } = true;

    public void Reset()
    {
        _segmentCount = 0;
        _invalid = false;
        _hasCurrent = false;
        _minX = _minY = double.PositiveInfinity;
        _maxX = _maxY = double.NegativeInfinity;
    }

    // ---- Path input (device pixels) ----

    public void MoveTo(double x, double y)
    {
        CloseSubpath();
        _startX = _curX = x;
        _startY = _curY = y;
        _hasCurrent = true;
    }

    public void LineTo(double x, double y)
    {
        if (!_hasCurrent) { MoveTo(x, y); return; }
        AddLine(_curX, _curY, x, y);
        _curX = x;
        _curY = y;
    }

    public void CubicTo(double x1, double y1, double x2, double y2, double x3, double y3)
    {
        if (!_hasCurrent) MoveTo(x1, y1);
        Bezier.Flatten(this, _curX, _curY, x1, y1, x2, y2, x3, y3, Tolerance);
    }

    public void Close()
    {
        CloseSubpath();
        _curX = _startX;
        _curY = _startY;
    }

    private void CloseSubpath()
    {
        if (_hasCurrent && (_curX != _startX || _curY != _startY)) AddLine(_curX, _curY, _startX, _startY);
    }

    /// <summary>Adds one edge in device pixels. Used directly by the stroker, which emits closed polygons.</summary>
    public void AddLine(double x0, double y0, double x1, double y1)
    {
        if (!double.IsFinite(x0) || !double.IsFinite(y0) || !double.IsFinite(x1) || !double.IsFinite(y1))
        {
            // A path with a non-finite point has no meaningful shape. Dropping only that edge would leave the outline
            // open and smear the winding across whole rows, so the whole path is dropped.
            _invalid = true;
            return;
        }

        x0 = Math.Clamp(x0, -CoordinateLimit, CoordinateLimit);
        y0 = Math.Clamp(y0, -CoordinateLimit, CoordinateLimit);
        x1 = Math.Clamp(x1, -CoordinateLimit, CoordinateLimit);
        y1 = Math.Clamp(y1, -CoordinateLimit, CoordinateLimit);

        if (_segmentCount * 4 + 4 > _segments.Length) Array.Resize(ref _segments, _segments.Length * 2);
        int i = _segmentCount * 4;
        _segments[i] = x0; _segments[i + 1] = y0; _segments[i + 2] = x1; _segments[i + 3] = y1;
        _segmentCount++;

        _minX = Math.Min(_minX, Math.Min(x0, x1));
        _maxX = Math.Max(_maxX, Math.Max(x0, x1));
        _minY = Math.Min(_minY, Math.Min(y0, y1));
        _maxY = Math.Max(_maxY, Math.Max(y0, y1));
    }

    /// <summary>The edges of the path, closed, in device pixels: x0, y0, x1, y1 for each one.</summary>
    public ReadOnlySpan<double> Edges
    {
        get
        {
            CloseSubpath();
            _hasCurrent = false;
            return _segments.AsSpan(0, _segmentCount * 4);
        }
    }

    /// <summary>Pixels the path can touch, limited to <paramref name="limit"/>.</summary>
    public PixelBox Bounds(PixelBox limit)
    {
        CloseSubpath();
        _hasCurrent = false;
        if (IsEmpty) return PixelBox.Empty;
        var box = new PixelBox((int)Math.Floor(_minX), (int)Math.Floor(_minY), (int)Math.Ceiling(_maxX), (int)Math.Ceiling(_maxY));
        return box.Intersect(limit);
    }

    // ---- Rendering ----

    /// <summary>Computes the coverage of every pixel inside <paramref name="limit"/> and hands it to the sink row by row.</summary>
    public void Render(FillRule rule, PixelBox limit, ICoverageSink sink)
    {
        var box = Bounds(limit);
        if (box.IsEmpty) return;

        _bandX = box.X0;
        _bandWidth = box.Width;
        _stride = _bandWidth + 1;
        EnsureBuffers();

        for (int y = box.Y0; y < box.Y1; y += BandRows)
        {
            _bandY = y;
            _bandHeight = Math.Min(BandRows, box.Y1 - y);
            Array.Fill(_rowMin, int.MaxValue, 0, _bandHeight);
            Array.Fill(_rowMax, -1, 0, _bandHeight);

            double top = _bandY, bottom = _bandY + _bandHeight;
            for (int s = 0; s < _segmentCount; s++)
            {
                int i = s * 4;
                double y0 = _segments[i + 1], y1 = _segments[i + 3];
                if ((y0 <= top && y1 <= top) || (y0 >= bottom && y1 >= bottom)) continue;
                AddEdge(_segments[i] - _bandX, y0 - _bandY, _segments[i + 2] - _bandX, y1 - _bandY);
            }

            SweepBand(rule, sink);
        }
    }

    private void EnsureBuffers()
    {
        int cells = _stride * BandRows;
        if (_cover.Length < cells)
        {
            _cover = new float[cells];
            _area = new float[cells];
        }

        if (_rowMin.Length < BandRows)
        {
            _rowMin = new int[BandRows];
            _rowMax = new int[BandRows];
        }

        if (_rowCoverage.Length < _stride) _rowCoverage = new byte[_stride];
    }

    /// <summary>Adds an edge given in band coordinates: clips it to the band rows and to the band columns.</summary>
    private void AddEdge(double x0, double y0, double x1, double y1)
    {
        double h = _bandHeight;
        if (y0 == y1) return;

        // Clip to the rows of the band. Rows outside do not need this edge: winding is counted along each row.
        double dx = x1 - x0, dy = y1 - y0;
        double tA = (0 - y0) / dy, tB = (h - y0) / dy;
        double tMin = Math.Max(0, Math.Min(tA, tB)), tMax = Math.Min(1, Math.Max(tA, tB));
        if (tMin >= tMax) return;

        double ax = tMin == 0 ? x0 : x0 + tMin * dx, ay = tMin == 0 ? y0 : y0 + tMin * dy;
        double bx = tMax == 1 ? x1 : x0 + tMax * dx, by = tMax == 1 ? y1 : y0 + tMax * dy;
        ay = Math.Clamp(ay, 0, h);
        by = Math.Clamp(by, 0, h);

        // Cut at the left and right borders. Parts outside are pressed against the border: an edge left of the band
        // still covers the whole row to its right, and one right of it lands in the extra column and is never shown.
        double w = _bandWidth;
        Span<double> cuts = stackalloc double[4];
        int n = 0;
        cuts[n++] = 0;
        if (ax != bx)
        {
            double t0 = (0 - ax) / (bx - ax), t1 = (w - ax) / (bx - ax);
            if (t0 > 0 && t0 < 1) cuts[n++] = t0;
            if (t1 > 0 && t1 < 1) cuts[n++] = t1;
            if (n == 3 && cuts[1] > cuts[2]) (cuts[1], cuts[2]) = (cuts[2], cuts[1]);
        }

        cuts[n++] = 1;
        double px = ax, py = ay;
        for (int k = 1; k < n; k++)
        {
            double t = cuts[k];
            double qx = t == 1 ? bx : ax + t * (bx - ax);
            double qy = t == 1 ? by : ay + t * (by - ay);
            WalkRows(Math.Clamp(px, 0, w), py, Math.Clamp(qx, 0, w), qy);
            px = qx;
            py = qy;
        }
    }

    /// <summary>Splits an edge (already inside the band) at every row border.</summary>
    private void WalkRows(double x0, double y0, double x1, double y1)
    {
        if (y0 == y1) return;
        bool down = y1 > y0;
        double dxdy = (x1 - x0) / (y1 - y0);
        double xa = x0, ya = y0;
        while (true)
        {
            int row = down ? (int)Math.Floor(ya) : (int)Math.Ceiling(ya) - 1;
            row = Math.Clamp(row, 0, _bandHeight - 1);
            double border = down ? row + 1 : row;
            bool last = down ? y1 <= border : y1 >= border;
            double yb = last ? y1 : border;
            double xb = last ? x1 : x0 + (yb - y0) * dxdy;
            WalkCells(row, xa, ya - row, xb, yb - row);
            if (last) return;
            xa = xb;
            ya = yb;
        }
    }

    /// <summary>Splits a piece of edge inside one row at every column border and records each part.</summary>
    private void WalkCells(int row, double xa, double ya, double xb, double yb)
    {
        if (ya == yb) return;
        double dx = xb - xa;
        if (dx == 0)
        {
            int c = CellOf(xa);
            AddCell(row, c, xa - c, ya, xb - c, yb);
            return;
        }

        double cx = xa, cy = ya;
        while (true)
        {
            double next = dx > 0 ? Math.Floor(cx) + 1 : Math.Ceiling(cx) - 1;
            bool last = dx > 0 ? xb <= next : xb >= next;
            double nx = last ? xb : next;
            double ny = last ? yb : ya + (nx - xa) * (yb - ya) / dx;
            int c = CellOf((cx + nx) * 0.5);
            AddCell(row, c, cx - c, cy, nx - c, ny);
            if (last) return;
            cx = nx;
            cy = ny;
        }
    }

    private int CellOf(double x) => Math.Clamp((int)Math.Floor(x), 0, _bandWidth);

    private void AddCell(int row, int cell, double fx0, double fy0, double fx1, double fy1)
    {
        double dy = fy1 - fy0;
        int i = row * _stride + cell;
        _cover[i] += (float)dy;
        _area[i] += (float)(dy * (Math.Clamp(fx0, 0, 1) + Math.Clamp(fx1, 0, 1)) * 0.5);
        if (cell < _rowMin[row]) _rowMin[row] = cell;
        if (cell > _rowMax[row]) _rowMax[row] = cell;
    }

    private void SweepBand(FillRule rule, ICoverageSink sink)
    {
        for (int r = 0; r < _bandHeight; r++)
        {
            int first = _rowMin[r], lastCell = _rowMax[r];
            if (lastCell < 0) continue;

            int rowStart = r * _stride;
            int end = Math.Min(lastCell, _bandWidth - 1);
            float winding = 0;
            for (int x = first; x <= lastCell; x++)
            {
                int i = rowStart + x;
                float value = winding + _cover[i] - _area[i];
                winding += _cover[i];
                _cover[i] = 0;
                _area[i] = 0;
                if (x <= end) _rowCoverage[x] = ToCoverage(value, rule, Antialiasing);
            }

            if (first <= end) sink.Row(_bandY + r, _bandX + first, _rowCoverage.AsSpan(first, end - first + 1));
        }
    }

    private static byte ToCoverage(float winding, FillRule rule, bool antialiasing)
    {
        float a = Math.Abs(winding);
        if (rule == FillRule.EvenOdd)
        {
            a %= 2;
            if (a > 1) a = 2 - a;
        }
        else if (a > 1)
        {
            a = 1;
        }

        var coverage = (byte)(a * 255 + 0.5f);
        return antialiasing || coverage == 0 ? coverage : (byte)255;
    }
}
