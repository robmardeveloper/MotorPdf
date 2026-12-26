namespace MotorPdf.Graphics.Raster;

/// <summary>A subpath after flattening: straight segments only.</summary>
internal sealed class Polyline
{
    public List<(double X, double Y)> Points { get; } = [];

    /// <summary>Closed with h (or by a dash that covers it): the stroker joins the last segment to the first instead of capping.</summary>
    public bool Closed { get; set; }

    /// <summary>Direction used for the caps of a subpath of zero length (a dot), so that square caps line up with the path.</summary>
    public (double X, double Y) Direction { get; set; } = (1, 0);

    public void Add(double x, double y) => Points.Add((x, y));
}

/// <summary>Collects a <see cref="PdfPath"/> as polylines, flattening curves with the given tolerance.</summary>
internal sealed class PolylineBuilder(double tolerance) : IPathSink, ILineTarget
{
    private readonly List<Polyline> _result = [];
    private Polyline? _current;
    private bool _hasSegment;
    private double _startX, _startY, _curX, _curY;
    private bool _hasPoint;
    private bool _hasDirection;
    private bool _justClosed;

    public static List<Polyline> Build(PdfPath path, in Matrix m, double tolerance)
    {
        var b = new PolylineBuilder(tolerance);
        path.WriteTo(b, m);
        return b.Finish();
    }

    public void MoveTo(double x, double y)
    {
        EndSubpath();
        _justClosed = false;
        _startX = _curX = x;
        _startY = _curY = y;
        _hasPoint = true;
    }

    public void LineTo(double x, double y)
    {
        _justClosed = false;
        Begin();
        _current!.Add(x, y);
        _hasSegment = true;
        SetDirection(x, y);
        _curX = x;
        _curY = y;
    }

    public void CubicTo(double x1, double y1, double x2, double y2, double x3, double y3)
    {
        _justClosed = false;
        Begin();
        // A curve whose end points coincide still has a direction (towards its first distinct control point).
        SetDirection(x1, y1);
        SetDirection(x2, y2);
        SetDirection(x3, y3);
        Bezier.Flatten(this, _curX, _curY, x1, y1, x2, y2, x3, y3, tolerance);
    }

    public void Close()
    {
        // A second h in a row adds nothing (it must not turn into a dot).
        if (!_hasPoint || _justClosed) return;
        Begin();
        _current!.Closed = true;
        _hasSegment = true;
        EndSubpath();
        // After h the current point is the start of the closed subpath, so a following l starts a new one there.
        _curX = _startX;
        _curY = _startY;
        _hasPoint = true;
        _justClosed = true;
    }

    public List<Polyline> Finish()
    {
        EndSubpath();
        return _result;
    }

    private void Begin()
    {
        if (_current is not null) return;
        if (!_hasPoint) { _startX = _curX; _startY = _curY; _hasPoint = true; }
        _current = new Polyline();
        _current.Add(_curX, _curY);
        _startX = _curX;
        _startY = _curY;
    }

    private void SetDirection(double x, double y)
    {
        if (_current is null || _hasDirection) return;
        double dx = x - _curX, dy = y - _curY, len = Math.Sqrt(dx * dx + dy * dy);
        if (len > 0 && double.IsFinite(len))
        {
            _current.Direction = (dx / len, dy / len);
            _hasDirection = true;
        }
    }

    private void EndSubpath()
    {
        // A lone m paints nothing. "m l" to the same point, or "m h", is a zero-length subpath and gets caps.
        if (_current is not null && _hasSegment) _result.Add(_current);
        _current = null;
        _hasSegment = false;
        _hasDirection = false;
    }
}
