using System.Runtime.InteropServices;

namespace MotorPdf;

/// <summary>PDF affine matrix [a b c d e f]: x' = a*x + c*y + e, y' = b*x + d*y + f.</summary>
internal readonly record struct Matrix(double A, double B, double C, double D, double E, double F)
{
    public static readonly Matrix Identity = new(1, 0, 0, 1, 0, 0);

    /// <summary>Applies <paramref name="first"/> and then <paramref name="then"/> (PDF order: cm multiplies on the left).</summary>
    public static Matrix Multiply(in Matrix first, in Matrix then) => new(
        first.A * then.A + first.B * then.C,
        first.A * then.B + first.B * then.D,
        first.C * then.A + first.D * then.C,
        first.C * then.B + first.D * then.D,
        first.E * then.A + first.F * then.C + then.E,
        first.E * then.B + first.F * then.D + then.F);

    public (double X, double Y) Transform(double x, double y) => (A * x + C * y + E, B * x + D * y + F);

    public double Determinant => A * D - B * C;

    public bool TryInvert(out Matrix inverse)
    {
        var det = Determinant;
        if (det == 0 || !double.IsFinite(det)) { inverse = Identity; return false; }
        inverse = new(D / det, -B / det, -C / det, A / det, (C * F - D * E) / det, (B * E - A * F) / det);
        return true;
    }
}

internal readonly record struct Rect(double X0, double Y0, double X1, double Y1)
{
    public double Width => X1 - X0;
    public double Height => Y1 - Y0;

    public static Rect Normalized(double x0, double y0, double x1, double y1) =>
        new(Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1));
}

/// <summary>Receives path segments. Fonts write glyph outlines here, Core writes page paths here.</summary>
internal interface IPathSink
{
    void MoveTo(double x, double y);
    void LineTo(double x, double y);
    void CubicTo(double x1, double y1, double x2, double y2, double x3, double y3);
    void Close();
}

internal enum PathVerb : byte { MoveTo, LineTo, CubicTo, Close }

/// <summary>A path in user space. Quadratic curves (TrueType) are converted to cubics by whoever writes them.</summary>
internal sealed class PdfPath : IPathSink
{
    private readonly List<PathVerb> _verbs = [];
    private readonly List<double> _points = [];

    public IReadOnlyList<PathVerb> Verbs => _verbs;

    /// <summary>Coordinates as x,y pairs: one pair for MoveTo and LineTo, three for CubicTo, none for Close.</summary>
    public IReadOnlyList<double> Points => _points;

    public bool IsEmpty => _verbs.Count == 0;

    public void MoveTo(double x, double y) { _verbs.Add(PathVerb.MoveTo); _points.Add(x); _points.Add(y); }
    public void LineTo(double x, double y) { _verbs.Add(PathVerb.LineTo); _points.Add(x); _points.Add(y); }

    public void CubicTo(double x1, double y1, double x2, double y2, double x3, double y3)
    {
        _verbs.Add(PathVerb.CubicTo);
        _points.Add(x1); _points.Add(y1); _points.Add(x2); _points.Add(y2); _points.Add(x3); _points.Add(y3);
    }

    public void Close() => _verbs.Add(PathVerb.Close);

    public void Clear() { _verbs.Clear(); _points.Clear(); }

    /// <summary>Replays the path into another sink, transformed by <paramref name="m"/>.</summary>
    public void WriteTo(IPathSink sink, in Matrix m) =>
        Replay(CollectionsMarshal.AsSpan(_verbs), CollectionsMarshal.AsSpan(_points), sink, m);

    /// <summary>Replays verbs and their points into a sink, transformed. Also used by the cached glyph outlines.</summary>
    public static void Replay(ReadOnlySpan<PathVerb> verbs, ReadOnlySpan<double> points, IPathSink sink, in Matrix m)
    {
        int p = 0;
        foreach (var v in verbs)
        {
            switch (v)
            {
                case PathVerb.MoveTo: { var (x, y) = m.Transform(points[p], points[p + 1]); sink.MoveTo(x, y); p += 2; break; }
                case PathVerb.LineTo: { var (x, y) = m.Transform(points[p], points[p + 1]); sink.LineTo(x, y); p += 2; break; }
                case PathVerb.CubicTo:
                {
                    var (x1, y1) = m.Transform(points[p], points[p + 1]);
                    var (x2, y2) = m.Transform(points[p + 2], points[p + 3]);
                    var (x3, y3) = m.Transform(points[p + 4], points[p + 5]);
                    sink.CubicTo(x1, y1, x2, y2, x3, y3);
                    p += 6;
                    break;
                }
                default: sink.Close(); break;
            }
        }
    }
}
