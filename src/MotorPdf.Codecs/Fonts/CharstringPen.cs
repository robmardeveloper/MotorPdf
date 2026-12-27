namespace MotorPdf.Codecs.Fonts;

/// <summary>
/// What the Type 1 and Type 2 charstring interpreters share: the current point and the open subpath, drawn with
/// relative moves, lines and curves into an <see cref="IPathSink"/>, and the reading of numbers.
/// </summary>
internal sealed class CharstringPen
{
    private bool _open;

    /// <summary>The current point, in font units.</summary>
    public double X, Y;

    /// <summary>Where the path goes. Null when only the width is wanted.</summary>
    public IPathSink? Sink { get; private set; }

    /// <summary>Starts a new glyph at the origin.</summary>
    public void Reset(IPathSink? sink)
    {
        Sink = sink;
        X = Y = 0;
        _open = false;
    }

    public void MoveBy(double dx, double dy)
    {
        ClosePath();
        X += dx; Y += dy;
        Sink?.MoveTo(X, Y);
        _open = true;
    }

    public void LineBy(double dx, double dy)
    {
        EnsureOpen();
        X += dx; Y += dy;
        Sink?.LineTo(X, Y);
    }

    public void CurveBy(double dxa, double dya, double dxb, double dyb, double dxc, double dyc)
    {
        EnsureOpen();
        double x1 = X + dxa, y1 = Y + dya;
        double x2 = x1 + dxb, y2 = y1 + dyb;
        X = x2 + dxc; Y = y2 + dyc;
        Sink?.CubicTo(x1, y1, x2, y2, X, Y);
    }

    /// <summary>A drawing operator without a moveto starts at the current point, as FreeType does.</summary>
    public void EnsureOpen()
    {
        if (_open) return;
        Sink?.MoveTo(X, Y);
        _open = true;
    }

    public void ClosePath()
    {
        if (!_open) return;
        Sink?.Close();
        _open = false;
    }

    /// <summary>
    /// Reads the number that starts with byte <paramref name="b0"/> (32 to 255) and moves <paramref name="i"/> past
    /// it. The five-byte form is a 32-bit integer in Type 1 and a 16.16 fixed number in Type 2.
    /// </summary>
    public static double Operand(ReadOnlySpan<byte> code, ref int i, int b0, bool fixed1616)
    {
        if (b0 <= 246) return b0 - 139;
        if (b0 <= 250) { Need(code, i, 1); return (b0 - 247) * 256 + code[i++] + 108; }
        if (b0 <= 254) { Need(code, i, 1); return -(b0 - 251) * 256 - code[i++] - 108; }
        Need(code, i, 4);
        int v = (code[i] << 24) | (code[i + 1] << 16) | (code[i + 2] << 8) | code[i + 3];
        i += 4;
        return fixed1616 ? v / 65536.0 : v;
    }

    public static void Need(ReadOnlySpan<byte> code, int i, int count)
    {
        if (i + count > code.Length) throw new PdfFormatException("Charstring ends in the middle of a number.");
    }
}
