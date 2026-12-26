namespace MotorPdf.Codecs.Fonts;

/// <summary>
/// Interpreter for Type 2 charstrings (Adobe Technical Note 5177). It draws the glyph in font units and
/// returns its advance width. Hints are skipped (only counted, as hintmask needs the count).
/// Limits: subroutine nesting (10, as in the specification) and operators per glyph, both with
/// <see cref="PdfLimitException"/>. A malformed charstring throws <see cref="PdfFormatException"/>.
/// </summary>
internal sealed class Type2Charstring(
    IReadOnlyList<ReadOnlyMemory<byte>> globalSubrs,
    IReadOnlyList<ReadOnlyMemory<byte>> localSubrs,
    double defaultWidthX,
    double nominalWidthX,
    DecodeLimits limits)
{
    public const int MaxSubrDepth = 10;
    public const int MaxOperators = 100_000;
    private const int MaxStack = 48;

    private readonly double[] _stack = new double[MaxStack];
    private readonly double[] _transient = new double[32];
    private int _sp;
    private double _x, _y;
    private int _stems;
    private bool _widthDone;
    private double _width;
    private bool _open;
    private bool _ended;
    private int _operators;
    private IPathSink? _sink;
    private Random? _random;

    public readonly record struct SeacRequest(double Adx, double Ady, int BaseCode, int AccentCode);

    /// <summary>Set when the glyph ended with the seac form of endchar.</summary>
    public SeacRequest? Seac { get; private set; }

    /// <summary>Runs the charstring. <paramref name="sink"/> can be null to read only the width.</summary>
    public double Run(ReadOnlyMemory<byte> charstring, IPathSink? sink)
    {
        _sink = sink;
        _sp = 0; _x = _y = 0; _stems = 0; _widthDone = false; _width = defaultWidthX;
        _open = false; _ended = false; _operators = 0; Seac = null;
        Execute(charstring.Span, 0);
        ClosePath();
        return _width;
    }

    private static int Bias(int count) => count < 1240 ? 107 : count < 33900 ? 1131 : 32768;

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
                    Need(code, i, 4);
                    v = ((code[i] << 24) | (code[i + 1] << 16) | (code[i + 2] << 8) | code[i + 3]) / 65536.0;
                    i += 4;
                }
                Push(v);
                continue;
            }
            if (b0 == 28)
            {
                Need(code, i, 2);
                Push((short)((code[i] << 8) | code[i + 1]));
                i += 2;
                continue;
            }

            // ---- operators ----
            if (++_operators > MaxOperators) throw new PdfLimitException($"Charstring runs more than {MaxOperators} operators.");
            if ((_operators & 1023) == 0) limits.Cancellation.ThrowIfCancellationRequested();

            switch (b0)
            {
                case 1: case 3: case 18: case 23: // hstem vstem hstemhm vstemhm
                    TakeWidth(_sp % 2 == 1);
                    _stems += _sp / 2;
                    _sp = 0;
                    break;

                case 19: case 20: // hintmask cntrmask: implicit vstem from the operands, then the mask bytes
                    TakeWidth(_sp % 2 == 1);
                    _stems += _sp / 2;
                    _sp = 0;
                    i += (_stems + 7) / 8;
                    break;

                case 21: // rmoveto
                    TakeWidth(_sp > 2);
                    // Extra operands past the width are an error in the font. Like FreeType and pdf.js, the move
                    // takes the last ones, which are the ones the operator pops.
                    MoveBy(Arg(_sp - 2), Arg(_sp - 1));
                    _sp = 0;
                    break;
                case 22: // hmoveto
                    TakeWidth(_sp > 1);
                    MoveBy(Arg(_sp - 1), 0);
                    _sp = 0;
                    break;
                case 4: // vmoveto
                    TakeWidth(_sp > 1);
                    MoveBy(0, Arg(_sp - 1));
                    _sp = 0;
                    break;

                case 5: // rlineto
                    for (int k = 0; k + 1 < _sp; k += 2) LineBy(_stack[k], _stack[k + 1]);
                    _sp = 0;
                    break;
                case 6: case 7: // hlineto vlineto: alternate directions
                {
                    bool horizontal = b0 == 6;
                    for (int k = 0; k < _sp; k++, horizontal = !horizontal)
                        if (horizontal) LineBy(_stack[k], 0); else LineBy(0, _stack[k]);
                    _sp = 0;
                    break;
                }

                case 8: // rrcurveto
                    for (int k = 0; k + 5 < _sp; k += 6)
                        CurveBy(_stack[k], _stack[k + 1], _stack[k + 2], _stack[k + 3], _stack[k + 4], _stack[k + 5]);
                    _sp = 0;
                    break;
                case 24: // rcurveline
                {
                    int k = 0;
                    for (; k + 5 < _sp - 2; k += 6)
                        CurveBy(_stack[k], _stack[k + 1], _stack[k + 2], _stack[k + 3], _stack[k + 4], _stack[k + 5]);
                    if (k + 1 < _sp) LineBy(_stack[k], _stack[k + 1]);
                    _sp = 0;
                    break;
                }
                case 25: // rlinecurve
                {
                    int k = 0;
                    for (; k + 1 < _sp - 6; k += 2) LineBy(_stack[k], _stack[k + 1]);
                    if (k + 5 < _sp)
                        CurveBy(_stack[k], _stack[k + 1], _stack[k + 2], _stack[k + 3], _stack[k + 4], _stack[k + 5]);
                    _sp = 0;
                    break;
                }
                case 26: // vvcurveto: dx1? {dya dxb dyb dyc}+
                {
                    int k = 0;
                    double dx1 = 0;
                    if (_sp % 2 == 1) dx1 = _stack[k++];
                    for (; k + 3 < _sp; k += 4, dx1 = 0)
                        CurveBy(dx1, _stack[k], _stack[k + 1], _stack[k + 2], 0, _stack[k + 3]);
                    _sp = 0;
                    break;
                }
                case 27: // hhcurveto: dy1? {dxa dxb dyb dxc}+
                {
                    int k = 0;
                    double dy1 = 0;
                    if (_sp % 2 == 1) dy1 = _stack[k++];
                    for (; k + 3 < _sp; k += 4, dy1 = 0)
                        CurveBy(_stack[k], dy1, _stack[k + 1], _stack[k + 2], _stack[k + 3], 0);
                    _sp = 0;
                    break;
                }
                case 30: case 31: // vhcurveto hvcurveto: alternate start tangents, optional last extra coordinate
                {
                    bool horizontal = b0 == 31;
                    for (int k = 0; k + 3 < _sp; k += 4, horizontal = !horizontal)
                    {
                        double last = k + 5 == _sp ? _stack[k + 4] : 0;
                        if (horizontal) CurveBy(_stack[k], 0, _stack[k + 1], _stack[k + 2], last, _stack[k + 3]);
                        else CurveBy(0, _stack[k], _stack[k + 1], _stack[k + 2], _stack[k + 3], last);
                    }
                    _sp = 0;
                    break;
                }

                case 10: case 29: // callsubr callgsubr
                {
                    var subrs = b0 == 10 ? localSubrs : globalSubrs;
                    int index = (int)Pop() + Bias(subrs.Count);
                    if (index < 0 || index >= subrs.Count) throw new PdfFormatException("Charstring calls a missing subroutine.");
                    Execute(subrs[index].Span, depth + 1);
                    break;
                }
                case 11: // return
                    return;

                case 14: // endchar
                    TakeWidth(_sp == 1 || _sp == 5);
                    // Four operands left: the old seac accent form, drawn by the font (it knows the glyph names).
                    if (_sp >= 4)
                        Seac = new SeacRequest(_stack[_sp - 4], _stack[_sp - 3], (int)_stack[_sp - 2], (int)_stack[_sp - 1]);
                    _sp = 0;
                    ClosePath();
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
            case 35: // flex: two curves, 12 operands plus fd
                if (_sp >= 12)
                {
                    CurveBy(_stack[0], _stack[1], _stack[2], _stack[3], _stack[4], _stack[5]);
                    CurveBy(_stack[6], _stack[7], _stack[8], _stack[9], _stack[10], _stack[11]);
                }
                _sp = 0;
                break;
            case 34: // hflex
                if (_sp >= 7)
                {
                    double y0 = _y;
                    CurveBy(_stack[0], 0, _stack[1], _stack[2], _stack[3], 0);
                    CurveBy(_stack[4], 0, _stack[5], y0 - _y, _stack[6], 0);
                }
                _sp = 0;
                break;
            case 36: // hflex1: the second curve ends back at the starting height
                if (_sp >= 9)
                {
                    double dy = _stack[1] + _stack[3] + _stack[7];
                    CurveBy(_stack[0], _stack[1], _stack[2], _stack[3], _stack[4], 0);
                    CurveBy(_stack[5], 0, _stack[6], _stack[7], _stack[8], -dy);
                }
                _sp = 0;
                break;
            case 37: // flex1: the last operand is dx or dy, whichever axis moved more, and the other one returns to 0
                if (_sp >= 11)
                {
                    double dx = 0, dy = 0;
                    for (int k = 0; k < 10; k += 2) { dx += _stack[k]; dy += _stack[k + 1]; }
                    bool horizontal = Math.Abs(dx) > Math.Abs(dy);
                    double ex = horizontal ? _stack[10] : -dx;
                    double ey = horizontal ? -dy : _stack[10];
                    CurveBy(_stack[0], _stack[1], _stack[2], _stack[3], _stack[4], _stack[5]);
                    CurveBy(_stack[6], _stack[7], _stack[8], _stack[9], ex, ey);
                }
                _sp = 0;
                break;

            // ---- arithmetic and storage ----
            case 3: { double b = Pop(), a = Pop(); Push(a != 0 && b != 0 ? 1 : 0); break; } // and
            case 4: { double b = Pop(), a = Pop(); Push(a != 0 || b != 0 ? 1 : 0); break; } // or
            case 5: Push(Pop() == 0 ? 1 : 0); break;                                          // not
            case 9: Push(Math.Abs(Pop())); break;                                             // abs
            case 10: { double b = Pop(), a = Pop(); Push(a + b); break; }                     // add
            case 11: { double b = Pop(), a = Pop(); Push(a - b); break; }                     // sub
            case 12: { double b = Pop(), a = Pop(); Push(b == 0 ? 0 : a / b); break; }        // div
            case 14: Push(-Pop()); break;                                                     // neg
            case 15: { double b = Pop(), a = Pop(); Push(a == b ? 1 : 0); break; }            // eq
            case 18: Pop(); break;                                                            // drop
            case 20: { int k = (int)Pop(); double v = Pop(); if ((uint)k < 32) _transient[k] = v; break; } // put
            case 21: { int k = (int)Pop(); Push((uint)k < 32 ? _transient[k] : 0); break; }  // get
            case 22: // ifelse
            {
                double v2 = Pop(), v1 = Pop(), s2 = Pop(), s1 = Pop();
                Push(v1 <= v2 ? s1 : s2);
                break;
            }
            case 23: Push((_random ??= new Random(5177)).NextDouble() + double.Epsilon); break; // random
            case 24: { double b = Pop(), a = Pop(); Push(a * b); break; }                     // mul
            case 26: { double a = Pop(); Push(a > 0 ? Math.Sqrt(a) : 0); break; }             // sqrt
            case 27: { double a = Pop(); Push(a); Push(a); break; }                           // dup
            case 28: { double b = Pop(), a = Pop(); Push(b); Push(a); break; }                // exch
            case 29: // index
            {
                int k = (int)Pop();
                if (k < 0) k = 0;
                if (k >= _sp) throw new PdfFormatException("Charstring index out of the stack.");
                Push(_stack[_sp - 1 - k]);
                break;
            }
            case 30: // roll
            {
                int j = (int)Pop(), n = (int)Pop();
                if (n <= 0 || n > _sp) throw new PdfFormatException("Charstring roll out of the stack.");
                j %= n;
                if (j < 0) j += n;
                var part = _stack.AsSpan(_sp - n, n);
                var copy = part.ToArray();
                for (int k = 0; k < n; k++) part[(k + j) % n] = copy[k];
                break;
            }
            default: // dotsection (0) and reserved operators
                _sp = 0;
                break;
        }
    }

    // ---------------- helpers ----------------

    private void TakeWidth(bool hasExtraOperand)
    {
        if (_widthDone) return;
        _widthDone = true;
        if (hasExtraOperand && _sp > 0)
        {
            _width = nominalWidthX + _stack[0];
            // Drop the width so the remaining operands start at index 0.
            Array.Copy(_stack, 1, _stack, 0, _sp - 1);
            _sp--;
        }
    }

    private double Arg(int k) => (uint)k < (uint)_sp ? _stack[k] : throw new PdfFormatException("Charstring operator without its operands.");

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
        ClosePath();
        _x += dx; _y += dy;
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
        // A drawing operator without a moveto starts at the current point, as FreeType does.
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
