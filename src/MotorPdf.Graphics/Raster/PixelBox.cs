namespace MotorPdf.Graphics.Raster;

/// <summary>A rectangle of whole pixels. X1 and Y1 are exclusive.</summary>
internal readonly record struct PixelBox(int X0, int Y0, int X1, int Y1)
{
    public static readonly PixelBox Empty = new(0, 0, 0, 0);

    public int Width => X1 - X0;
    public int Height => Y1 - Y0;
    public bool IsEmpty => X1 <= X0 || Y1 <= Y0;

    public PixelBox Intersect(PixelBox other)
    {
        var r = new PixelBox(Math.Max(X0, other.X0), Math.Max(Y0, other.Y0), Math.Min(X1, other.X1), Math.Min(Y1, other.Y1));
        return r.IsEmpty ? Empty : r;
    }

    public bool Contains(int x, int y) => x >= X0 && x < X1 && y >= Y0 && y < Y1;
}

/// <summary>Receives one row of antialiased coverage, 0 to 255 per pixel, starting at device pixel (x, y).</summary>
internal interface ICoverageSink
{
    void Row(int y, int x, ReadOnlySpan<byte> coverage);
}

/// <summary>Receives the straight segments produced by flattening curves.</summary>
internal interface ILineTarget
{
    void LineTo(double x, double y);
}

internal static class Bezier
{
    /// <summary>Most curves need far fewer. The cap keeps a broken or huge curve from producing millions of segments.</summary>
    public const int MaxSegments = 1000;

    /// <summary>
    /// Replaces the cubic from (x0, y0) by straight segments no further than <paramref name="tolerance"/> from the curve.
    /// The error of n equal steps is at most 3/4 of the largest second difference of the control points divided by n².
    /// </summary>
    public static void Flatten<T>(T target, double x0, double y0, double x1, double y1, double x2, double y2, double x3, double y3,
        double tolerance) where T : ILineTarget
    {
        double ddx = Math.Max(Math.Abs(x0 - 2 * x1 + x2), Math.Abs(x1 - 2 * x2 + x3));
        double ddy = Math.Max(Math.Abs(y0 - 2 * y1 + y2), Math.Abs(y1 - 2 * y2 + y3));
        double dd = Math.Sqrt(ddx * ddx + ddy * ddy);
        int n = 1;
        if (double.IsFinite(dd) && tolerance > 0)
        {
            double steps = Math.Ceiling(Math.Sqrt(0.75 * dd / tolerance));
            n = steps >= MaxSegments ? MaxSegments : Math.Max(1, (int)steps);
        }

        for (int i = 1; i < n; i++)
        {
            double t = (double)i / n, u = 1 - t;
            double b0 = u * u * u, b1 = 3 * u * u * t, b2 = 3 * u * t * t, b3 = t * t * t;
            target.LineTo(b0 * x0 + b1 * x1 + b2 * x2 + b3 * x3, b0 * y0 + b1 * y1 + b2 * y2 + b3 * y3);
        }

        target.LineTo(x3, y3);
    }

    /// <summary>Largest stretch the matrix applies to any direction (its largest singular value).</summary>
    public static double MaxScale(in Matrix m)
    {
        double s = m.A * m.A + m.B * m.B + m.C * m.C + m.D * m.D;
        double det = m.Determinant;
        double disc = Math.Max(0, s * s - 4 * det * det);
        return Math.Sqrt((s + Math.Sqrt(disc)) / 2);
    }
}
