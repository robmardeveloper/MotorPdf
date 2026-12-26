namespace MotorPdf.Graphics.Patterns;

/// <summary>
/// One period of a tiling pattern, drawn once into its own bitmap and then repeated over the page.
/// The bitmap covers the pattern-space rectangle from (X0, Y0) to (X0 + XStep, Y0 + YStep). Its pixels are about the
/// size of device pixels, so the repetition is sampled one to one. Copies of the cell that overlap the period from
/// the neighbouring positions are drawn too, so cells larger than the step and cells that cross the edge come out whole.
/// </summary>
internal sealed class PatternTile
{
    /// <summary>Largest tile bitmap, in pixels (16 MB). A bigger cell is drawn at a lower resolution.</summary>
    private const long MaxPixels = 4L * 1024 * 1024;

    /// <summary>Cells larger than many steps would need too many copies: past this they are left out.</summary>
    private const int MaxCopies = 4096;

    /// <summary>A pattern whose cell paints with itself would never end. Nested patterns past this depth paint nothing.</summary>
    private const int MaxDepth = 8;

    [ThreadStatic] private static int _depth;

    private readonly byte[] _pixels;
    private readonly int _width, _height;
    private readonly Matrix _deviceToTile;

    /// <summary>
    /// True when the cell painted something not fully opaque. The object painted with the pattern is then not fully
    /// opaque either, so its transfer function does not apply (11.7.5.2).
    /// </summary>
    public bool NonOpaqueCell { get; }

    private PatternTile(byte[] pixels, int width, int height, Matrix deviceToTile, bool nonOpaqueCell)
    {
        NonOpaqueCell = nonOpaqueCell;
        _pixels = pixels;
        _width = width;
        _height = height;
        _deviceToTile = deviceToTile;
    }

    /// <summary>Draws the cell. Null when the pattern cannot show: singular matrix, empty step or too deep a nesting.</summary>
    public static PatternTile? Build(TilingPaint paint, bool antialiasing = true)
    {
        var p = paint.PatternMatrix;
        double xStep = paint.XStep, yStep = paint.YStep;
        var box = paint.CellBox;
        if (!double.IsFinite(xStep) || !double.IsFinite(yStep) || xStep == 0 || yStep == 0) return null;
        if (!p.TryInvert(out var deviceToPattern)) return null;
        if (_depth >= MaxDepth) return null;

        // Device size of one step along each pattern axis.
        double sx = Math.Sqrt(p.A * p.A + p.B * p.B) * Math.Abs(xStep);
        double sy = Math.Sqrt(p.C * p.C + p.D * p.D) * Math.Abs(yStep);
        if (!double.IsFinite(sx) || !double.IsFinite(sy)) return null;
        double shrink = sx * sy > MaxPixels ? Math.Sqrt(MaxPixels / (sx * sy)) : 1;
        int width = (int)Math.Clamp(Math.Round(sx * shrink), 1, MaxPixels);
        int height = (int)Math.Clamp(Math.Round(sy * shrink), 1, MaxPixels / width);

        // Pattern space to tile pixels. A negative step flips the axis, so the period still maps onto 0..width.
        double x0 = box.X0, y0 = box.Y0;
        double kx = width / xStep, ky = height / yStep;
        var patternToTile = new Matrix(kx, 0, 0, ky, -x0 * kx, -y0 * ky);

        var device = new PageDevice(width, height, transparentBackground: true) { Antialiasing = antialiasing };
        _depth++;
        try
        {
            foreach (var (i, j) in Copies(box, x0, y0, xStep, yStep))
            {
                var shift = new Matrix(1, 0, 0, 1, i * xStep, j * yStep);
                paint.DrawCell(device, Matrix.Multiply(shift, patternToTile));
            }
        }
        finally
        {
            _depth--;
        }

        return new PatternTile(device.Pixels, width, height, Matrix.Multiply(deviceToPattern, patternToTile), device.PaintedNonOpaque);
    }

    /// <summary>The cell positions (i, j) whose box overlaps the period, in drawing order: row by row, left to right.</summary>
    private static List<(long I, long J)> Copies(Rect box, double x0, double y0, double xStep, double yStep)
    {
        var (iLo, iHi) = Range(box.X0, box.X1, x0, xStep);
        var (jLo, jHi) = Range(box.Y0, box.Y1, y0, yStep);
        var copies = new List<(long, long)>();
        if ((iHi - iLo + 1) * (jHi - jLo + 1) > MaxCopies)
        {
            // Keep the copies nearest the period, as many as allowed.
            long half = (long)Math.Sqrt(MaxCopies) / 2;
            iLo = Math.Max(iLo, -half);
            iHi = Math.Min(iHi, half);
            jLo = Math.Max(jLo, -half);
            jHi = Math.Min(jHi, half);
        }

        for (long j = jLo; j <= jHi; j++)
        for (long i = iLo; i <= iHi; i++)
            copies.Add((i, j));
        return copies;
    }

    /// <summary>The shifts n for which [lo + n·step, hi + n·step] overlaps the period between origin and origin + step.</summary>
    private static (long Lo, long Hi) Range(double lo, double hi, double origin, double step)
    {
        double pLo = Math.Min(origin, origin + step), pHi = Math.Max(origin, origin + step);
        // Overlap needs lo + n·step < pHi and hi + n·step > pLo.
        double a = (pHi - lo) / step, b = (pLo - hi) / step;
        double nMin = Math.Min(a, b), nMax = Math.Max(a, b);
        long first = (long)Math.Floor(Math.Clamp(nMin, -1e9, 1e9)), last = (long)Math.Ceiling(Math.Clamp(nMax, -1e9, 1e9));
        // Trim the ends that only touch.
        while (first <= last && !Overlaps(first)) first++;
        while (last >= first && !Overlaps(last)) last--;
        return (first, last);

        bool Overlaps(long n) => lo + n * step < pHi && hi + n * step > pLo;
    }

    /// <summary>The premultiplied colour of the pattern at the centre of device pixel (x, y).</summary>
    public void Sample(int x, int y, out byte r, out byte g, out byte b, out byte a)
    {
        var (tx, ty) = _deviceToTile.Transform(x + 0.5, y + 0.5);
        int ix = Wrap(tx, _width), iy = Wrap(ty, _height);
        int o = (iy * _width + ix) * 4;
        r = _pixels[o];
        g = _pixels[o + 1];
        b = _pixels[o + 2];
        a = _pixels[o + 3];
    }

    private static int Wrap(double v, int size)
    {
        if (!double.IsFinite(v)) return 0;
        double m = v - Math.Floor(v / size) * size;
        int i = (int)m;
        return i >= size ? size - 1 : i < 0 ? 0 : i;
    }
}
