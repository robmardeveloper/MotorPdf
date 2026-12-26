namespace MotorPdf.Codecs.Fonts;

/// <summary>
/// Interpreter for Type 1 charstrings (Adobe Type 1 Font Format, chapter 6), already decrypted. It draws the
/// glyph in font units and returns its advance width. Hints are skipped. The OtherSubrs are not run as
/// PostScript: flex (0, 1, 2) and hint replacement (3) are built in, as every renderer does, and any other
/// one gives its operands back. Limits: subroutine nesting and operators per glyph, both with
/// <see cref="PdfLimitException"/>. A malformed charstring throws <see cref="PdfFormatException"/>.
/// </summary>
internal sealed class Type1Charstring(IReadOnlyList<ReadOnlyMemory<byte>> subrs, DecodeLimits limits)
{
    public const int MaxSubrDepth = 10;
    public const int MaxOperators = 100_000;
    private const int MaxStack = 48;   // the specification says 24, some fonts go beyond it
    private const int MaxFlexPoints = 16;

    private readonly double[] _stack = new double[MaxStack];
    private readonly double[] _results = new double[MaxStack]; // what the OtherSubrs leave for pop
    private readonly List<(double X, double Y)> _flexPoints = [];
    private int _sp, _rp;
    private double _x, _y, _sbx;
    private double _width;
    private bool _open, _ended, _flex, _widthOnly;
    private int _operators;
    private IPathSink? _sink;

    /// <summary>
    /// Set when the glyph is a seac: a base and an accent, both StandardEncoding codes. The accent is moved by
    /// (Adx, Ady), already corrected for the sidebearings as the specification asks.
    /// </summary>
    public Type2Charstring.SeacRequest? Seac { get; private set; }

    /// <summary>Runs the charstring. With a null <paramref name="sink"/> it stops at hsbw or sbw, as only the width is needed.</summary>
    public double Run(ReadOnlyMemory<byte> charstring, IPathSink? sink)
    {
        _sink = sink;
        _widthOnly = sink is null;
        _sp = _rp = 0; _x = _y = _sbx = 0; _width = 0;
        _open = _ended = _flex = false; _operators = 0; Seac = null;
        _flexPoints.Clear();
        Execute(charstring.Span, 0);
        ClosePath();
        return _width;
    }

    private void Execute(ReadOnlySpan<byte> code, int depth)
    {
        if (depth > MaxSubrDepth) throw new PdfLimitException($"Charstring subroutines nested deeper than {MaxSubrDepth}.");
        int i = 0;
        while (i < code.Length && !_ended)
        {
            int b0 = code[i++];

            // ---- operands ----
            if (b0 >= 32)
            {
                double v;
                if (b0 <= 246) v = b0 - 139;
                else if (b0 <= 250) { Need(code, i, 1); v = (b0 - 247) * 256 + code[i++] + 108; }
                else if (b0 <= 254) { Need(code, i, 1); v = -(b0 - 251) * 256 - code[i++] - 108; }
                else
                {
                    // A 32-bit integer, not the 16.16 fixed of Type 2.
                    Need(code, i, 4);
                    v = (code[i] << 24) | (code[i + 1] << 16) | (code[i + 2] << 8) | code[i + 3];
                    i += 4;
                }
                Push(v);
                continue;
            }

            // ---- operators ----
            if (++_operators > MaxOperators) throw new PdfLimitException($"Charstring runs more than {MaxOperators} operators.");
            if ((_operators & 1023) == 0) limits.Cancellation.ThrowIfCancellationRequested();

            switch (b0)
            {
                case 1: case 3: // hstem vstem
                    _sp = 0;
                    break;

                case 13: // hsbw: sbx wx
                    _sbx = Arg(0);
                    _x = _sbx; _y = 0;
                    _width = Arg(1);
                    _sp = 0;
                    if (_widthOnly) _ended = true;
                    break;

                case 21: MoveBy(Arg(0), Arg(1)); _sp = 0; break; // rmoveto
                case 22: MoveBy(Arg(0), 0); _sp = 0; break;      // hmoveto
                case 4: MoveBy(0, Arg(0)); _sp = 0; break;       // vmoveto

                case 5: LineBy(Arg(0), Arg(1)); _sp = 0; break;  // rlineto
                case 6: LineBy(Arg(0), 0); _sp = 0; break;       // hlineto
                case 7: LineBy(0, Arg(0)); _sp = 0; break;       // vlineto

                case 8: // rrcurveto
                    CurveBy(Arg(0), Arg(1), Arg(2), Arg(3), Arg(4), Arg(5));
                    _sp = 0;
                    break;
                case 30: // vhcurveto: dy1 dx2 dy2 dx3
                    CurveBy(0, Arg(0), Arg(1), Arg(2), Arg(3), 0);
                    _sp = 0;
                    break;
                case 31: // hvcurveto: dx1 dx2 dy2 dy3
                    CurveBy(Arg(0), 0, Arg(1), Arg(2), 0, Arg(3));
                    _sp = 0;
                    break;

                case 9: // closepath: the current point stays where it is, as in FreeType
                    ClosePath();
                    _sp = 0;
                    break;

                case 10: // callsubr: the operands below the index stay for the subroutine
                {
                    int index = (int)Pop();
                    if (index < 0 || index >= subrs.Count) throw new PdfFormatException("Charstring calls a missing subroutine.");
                    Execute(subrs[index].Span, depth + 1);
                    break;
                }
                case 11: // return
                    return;

                case 14: // endchar
                    ClosePath();
                    _sp = 0;
                    _ended = true;
                    return;

                case 12:
                    Need(code, i, 1);
                    Escape(code[i++]);
                    break;

                default: // reserved operators: drop the operands
                    _sp = 0;
                    break;
            }
        }
    }

    private void Escape(int op)
    {
        switch (op)
        {
            case 0: case 1: case 2: // dotsection vstem3 hstem3
                _sp = 0;
                break;

            case 6: // seac: asb adx ady bchar achar
            {
                double asb = Arg(0);
                Seac = new Type2Charstring.SeacRequest(Arg(1) + _sbx - asb, Arg(2), (int)Arg(3), (int)Arg(4));
                _sp = 0;
                ClosePath();
                _ended = true;
                break;
            }

            case 7: // sbw: sbx sby wx wy
                _sbx = Arg(0);
                _x = _sbx; _y = Arg(1);
                _width = Arg(2);
                _sp = 0;
                if (_widthOnly) _ended = true;
                break;

            case 12: { double b = Pop(), a = Pop(); Push(b == 0 ? 0 : a / b); break; } // div

            case 16: CallOtherSubr(); break;

            case 17: // pop: a result of the last OtherSubr, 0 when there is none
                Push(_rp > 0 ? _results[--_rp] : 0);
                break;

            case 33: // setcurrentpoint
            {
                double y = Pop(), x = Pop();
                _x = x; _y = y;
                break;
            }

            default:
                _sp = 0;
                break;
        }
    }

    /// <summary>
    /// callothersubr: othersubr# and n on top, the n arguments below. Flex is the sequence "1 callothersubr",
    /// seven moves each followed by "2 callothersubr" (the reference point and six curve points), and
    /// "0 callothersubr", which draws two curves and leaves the end point for "pop pop setcurrentpoint".
    /// </summary>
    private void CallOtherSubr()
    {
        int number = (int)Pop();
        int n = (int)Pop();
        if (n < 0 || n > _sp) throw new PdfFormatException("callothersubr with more arguments than the stack holds.");
        var args = _stack.AsSpan(_sp - n, n);
        _rp = 0;

        switch (number)
        {
            case 0: // end of flex
                if (_flexPoints.Count >= 7)
                {
                    var p = _flexPoints;
                    EnsureOpen();
                    _sink?.CubicTo(p[1].X, p[1].Y, p[2].X, p[2].Y, p[3].X, p[3].Y);
                    _sink?.CubicTo(p[4].X, p[4].Y, p[5].X, p[5].Y, p[6].X, p[6].Y);
                    _x = p[6].X; _y = p[6].Y;
                }
                _flex = false;
                _flexPoints.Clear();
                // pop gives x first, then y.
                _results[_rp++] = _y;
                _results[_rp++] = _x;
                break;
            case 1: // start of flex
                _flex = true;
                _flexPoints.Clear();
                break;
            case 2: // a flex point: the current point after the last move
                if (_flex && _flexPoints.Count < MaxFlexPoints) _flexPoints.Add((_x, _y));
                break;
            case 3: // hint replacement: give back 3, so "pop callsubr" runs Subrs 3, which only returns
                _results[_rp++] = 3;
                break;
            default: // unknown: the arguments come back, the last one first
                foreach (double a in args) _results[_rp++] = a;
                break;
        }
        _sp -= n;
    }

    // ---------------- helpers ----------------

    private double Arg(int k) => k < _sp ? _stack[k] : throw new PdfFormatException("Charstring operator without its operands.");

    private void Push(double v)
    {
        if (_sp >= MaxStack) throw new PdfFormatException("Charstring stack overflow.");
        _stack[_sp++] = v;
    }

    private double Pop() => _sp > 0 ? _stack[--_sp] : throw new PdfFormatException("Charstring stack underflow.");

    private static void Need(ReadOnlySpan<byte> code, int i, int count)
    {
        if (i + count > code.Length) throw new PdfFormatException("Charstring ends in the middle of a number.");
    }

    private void MoveBy(double dx, double dy)
    {
        _x += dx; _y += dy;
        if (_flex) return; // inside flex a move only sets the next point
        ClosePath();
        _sink?.MoveTo(_x, _y);
        _open = true;
    }

    private void LineBy(double dx, double dy)
    {
        EnsureOpen();
        _x += dx; _y += dy;
        _sink?.LineTo(_x, _y);
    }

    private void CurveBy(double dxa, double dya, double dxb, double dyb, double dxc, double dyc)
    {
        EnsureOpen();
        double x1 = _x + dxa, y1 = _y + dya;
        double x2 = x1 + dxb, y2 = y1 + dyb;
        _x = x2 + dxc; _y = y2 + dyc;
        _sink?.CubicTo(x1, y1, x2, y2, _x, _y);
    }

    private void EnsureOpen()
    {
        if (_open) return;
        _sink?.MoveTo(_x, _y);
        _open = true;
    }

    private void ClosePath()
    {
        if (!_open) return;
        _sink?.Close();
        _open = false;
    }
}
