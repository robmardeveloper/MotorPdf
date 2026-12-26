using MotorPdf.Codecs.Images.Arithmetic;

namespace MotorPdf.Codecs.Images.Jpx;

/// <summary>A run of coding passes of one code-block that the coder ended together: its bytes and how many passes it holds.</summary>
internal sealed class Segment
{
    public readonly List<byte> Bytes = [];
    public int Passes;
}

/// <summary>
/// Decodes the coding passes of one code-block (ISO 15444-1, annex D): significance propagation, magnitude
/// refinement and cleanup, bit plane by bit plane, with all the code-block styles.
/// <para>
/// Magnitudes are kept with one extra bit below the last decoded plane, set to one half: a coefficient whose
/// lower planes were not sent is placed in the middle of its interval, as other decoders do.
/// </para>
/// </summary>
internal sealed class BlockDecoder
{
    public const int Bypass = 1, Reset = 2, TermAll = 4, Causal = 8, SegSymbols = 32;

    private const int CtxRun = 17, CtxUniform = 18, ContextCount = 19;

    // Flags of each sample.
    private const byte Sig = 1, Neg = 2, Visited = 4, Refined = 8;

    // Zero coding contexts (table D.1) by orientation, from the counts of significant neighbours:
    // index h * 15 + v * 5 + d, with h and v up to 2 and d up to 4.
    private static readonly byte[][] ZeroContexts = BuildZeroContexts();

    private readonly MqDecoder _mq = new(ContextCount);
    private readonly RawBitReader _raw = new();
    private byte[] _flags = new byte[64];
    private int[] _mag = new int[64];
    private int _w, _h, _stride;
    private bool _causal;
    private byte[] _zc = ZeroContexts[0];

    private static byte[][] BuildZeroContexts()
    {
        var tables = new byte[4][];
        for (int o = 0; o < 4; o++)
        {
            var t = tables[o] = new byte[45];
            for (int h = 0; h <= 2; h++)
            for (int v = 0; v <= 2; v++)
            for (int d = 0; d <= 4; d++)
                t[h * 15 + v * 5 + d] = (byte)Context(o, h, v, d);
        }
        return tables;

        static int Context(int orientation, int h, int v, int d)
        {
            if (orientation == 3)
            {
                int hv = h + v;
                if (d >= 3) return 8;
                if (d == 2) return hv >= 1 ? 7 : 6;
                if (d == 1) return hv >= 2 ? 5 : hv == 1 ? 4 : 3;
                return hv >= 2 ? 2 : hv == 1 ? 1 : 0;
            }
            // HL is the table of LL and LH with the horizontal and vertical counts swapped.
            if (orientation == 1) (h, v) = (v, h);
            if (h == 2) return 8;
            if (h == 1) return v >= 1 ? 7 : d >= 1 ? 6 : 5;
            if (v == 2) return 4;
            if (v == 1) return 3;
            return d >= 2 ? 2 : d;
        }
    }

    /// <summary>
    /// Decodes a code-block of <paramref name="width"/> by <paramref name="height"/> samples.
    /// <paramref name="orientation"/> is 0 LL, 1 HL, 2 LH, 3 HH. <paramref name="topPlane"/> is the bit plane of the
    /// first cleanup pass. Afterwards <see cref="Value"/> gives each sample.
    /// </summary>
    public void Decode(List<Segment> segments, int width, int height, int orientation, int style, int topPlane)
    {
        _w = width;
        _h = height;
        _stride = width + 2;
        int size = _stride * (height + 2);
        if (_flags.Length < size)
        {
            _flags = new byte[size];
            _mag = new int[size];
        }
        else
        {
            Array.Clear(_flags, 0, size);
            Array.Clear(_mag, 0, size);
        }
        _causal = (style & Causal) != 0;
        _zc = ZeroContexts[orientation];
        ResetContexts();

        int plane = topPlane;
        int type = 2; // the first pass is a cleanup pass
        int pass = 0;
        foreach (var segment in segments)
        {
            if (segment.Passes == 0) continue;
            var data = segment.Bytes.ToArray();
            bool started = false, raw = false;
            for (int i = 0; i < segment.Passes; i++, pass++)
            {
                if (plane < 0) return;
                bool rawPass = (style & Bypass) != 0 && pass >= 10 && type != 2;
                if (!started || rawPass != raw)
                {
                    // A segment uses one coder. Start it at its first pass.
                    if (rawPass) _raw.Start(data, 0, data.Length);
                    else _mq.Start(data, 0, data.Length);
                    started = true;
                    raw = rawPass;
                }
                switch (type)
                {
                    case 0: SignificancePass(plane, rawPass); break;
                    case 1: RefinementPass(plane, rawPass); break;
                    default: CleanupPass(plane, (style & SegSymbols) != 0); break;
                }
                if ((style & Reset) != 0) ResetContexts();
                if (type == 2)
                {
                    plane--;
                    type = 0;
                }
                else
                {
                    type++;
                }
            }
        }
    }

    /// <summary>The decoded value of sample (x, y), with the extra half bit: twice the coefficient, plus or minus one if it is not zero.</summary>
    public int Value(int x, int y)
    {
        int i = (y + 1) * _stride + x + 1;
        int m = _mag[i];
        return (_flags[i] & Neg) != 0 ? -m : m;
    }

    private void ResetContexts()
    {
        for (int i = 0; i < ContextCount; i++) _mq.SetContext(i, 0);
        _mq.SetContext(0, 4);
        _mq.SetContext(CtxRun, 3);
        _mq.SetContext(CtxUniform, 46);
    }

    private static bool IsSig(byte f) => (f & Sig) != 0;

    /// <summary>True when the row below <paramref name="y"/> must be treated as not significant (vertically causal mode).</summary>
    private bool BelowHidden(int y) => _causal && (y & 3) == 3;

    private int ZeroContext(int i, int y)
    {
        var f = _flags;
        int s = _stride;
        bool below = !BelowHidden(y);
        int h = (f[i - 1] & Sig) + (f[i + 1] & Sig);
        int v = (f[i - s] & Sig) + (below ? f[i + s] & Sig : 0);
        int d = (f[i - s - 1] & Sig) + (f[i - s + 1] & Sig) + (below ? (f[i + s - 1] & Sig) + (f[i + s + 1] & Sig) : 0);
        return _zc[h * 15 + v * 5 + d];
    }

    private static int Contribution(byte f) => (f & Sig) == 0 ? 0 : (f & Neg) != 0 ? -1 : 1;

    private int DecodeSign(int i, int y)
    {
        var f = _flags;
        int s = _stride;
        int h = Math.Clamp(Contribution(f[i - 1]) + Contribution(f[i + 1]), -1, 1);
        int v = Math.Clamp(Contribution(f[i - s]) + (BelowHidden(y) ? 0 : Contribution(f[i + s])), -1, 1);
        // Table D.3: the context from the two contributions, and a bit that flips the decoded sign.
        int cx, flip = 0;
        if (h == 0)
        {
            cx = v == 0 ? 9 : 10;
            if (v < 0) flip = 1;
        }
        else
        {
            cx = 12 + h * v; // v equal to h gives 13, opposite gives 11, zero gives 12
            if (h < 0) flip = 1;
        }
        return _mq.Decode(cx) ^ flip;
    }

    private void BecomeSignificant(int i, int plane, int negative)
    {
        _flags[i] |= (byte)(Sig | (negative != 0 ? Neg : 0));
        _mag[i] = 3 << plane;
    }

    private void SignificancePass(int plane, bool raw)
    {
        for (int y0 = 0; y0 < _h; y0 += 4)
        {
            int y1 = Math.Min(y0 + 4, _h);
            for (int x = 0; x < _w; x++)
            {
                for (int y = y0; y < y1; y++)
                {
                    int i = (y + 1) * _stride + x + 1;
                    if (IsSig(_flags[i])) continue;
                    int cx = ZeroContext(i, y);
                    if (cx == 0) continue;
                    _flags[i] |= Visited;
                    int bit = raw ? _raw.Bit() : _mq.Decode(cx);
                    if (bit == 0) continue;
                    int negative = raw ? _raw.Bit() : DecodeSign(i, y);
                    BecomeSignificant(i, plane, negative);
                }
            }
        }
    }

    private void RefinementPass(int plane, bool raw)
    {
        var f = _flags;
        int s = _stride;
        for (int y0 = 0; y0 < _h; y0 += 4)
        {
            int y1 = Math.Min(y0 + 4, _h);
            for (int x = 0; x < _w; x++)
            {
                for (int y = y0; y < y1; y++)
                {
                    int i = (y + 1) * s + x + 1;
                    if ((f[i] & (Sig | Visited)) != Sig) continue;
                    int bit;
                    if (raw)
                    {
                        bit = _raw.Bit();
                    }
                    else
                    {
                        int cx = 16;
                        if ((f[i] & Refined) == 0)
                        {
                            bool below = !BelowHidden(y);
                            int any = (f[i - 1] | f[i + 1] | f[i - s] | f[i - s - 1] | f[i - s + 1]
                                | (below ? f[i + s] | f[i + s - 1] | f[i + s + 1] : 0)) & Sig;
                            cx = any != 0 ? 15 : 14;
                        }
                        bit = _mq.Decode(cx);
                    }
                    _mag[i] += bit != 0 ? 1 << plane : -(1 << plane);
                    f[i] |= Refined;
                }
            }
        }
    }

    private void CleanupPass(int plane, bool segSymbols)
    {
        for (int y0 = 0; y0 < _h; y0 += 4)
        {
            int y1 = Math.Min(y0 + 4, _h);
            for (int x = 0; x < _w; x++)
            {
                int y = y0;
                if (y1 - y0 == 4 && RunPossible(x, y0))
                {
                    // Run mode: one decision says whether any of the four samples becomes significant.
                    if (_mq.Decode(CtxRun) == 0) continue;
                    int first = _mq.Decode(CtxUniform) << 1;
                    first |= _mq.Decode(CtxUniform);
                    y = y0 + first;
                    int i = (y + 1) * _stride + x + 1;
                    BecomeSignificant(i, plane, DecodeSign(i, y));
                    y++;
                }
                for (; y < y1; y++)
                {
                    int i = (y + 1) * _stride + x + 1;
                    if ((_flags[i] & (Sig | Visited)) != 0) continue;
                    if (_mq.Decode(ZeroContext(i, y)) == 0) continue;
                    BecomeSignificant(i, plane, DecodeSign(i, y));
                }
            }
        }
        // The next plane starts with no sample visited.
        int size = _stride * (_h + 2);
        for (int i = 0; i < size; i++) _flags[i] &= unchecked((byte)~Visited);
        if (segSymbols)
        {
            for (int k = 0; k < 4; k++) _mq.Decode(CtxUniform); // 1010, only there to find errors
        }
    }

    /// <summary>True when the four samples of the column are not significant, not visited, and have no significant neighbour.</summary>
    private bool RunPossible(int x, int y0)
    {
        for (int y = y0; y < y0 + 4; y++)
        {
            int i = (y + 1) * _stride + x + 1;
            if ((_flags[i] & (Sig | Visited)) != 0) return false;
            if (ZeroContext(i, y) != 0) return false;
        }
        return true;
    }
}
