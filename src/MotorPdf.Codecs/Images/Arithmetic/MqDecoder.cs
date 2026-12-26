namespace MotorPdf.Codecs.Images.Arithmetic;

/// <summary>
/// A set of contexts for the MQ decoder: each one keeps a state index of the probability table and the value of
/// its more probable symbol. A decoder can use several sets on the same data (JBIG2 has one for the generic
/// region, one for refinement and one for each integer), and a set can be copied to keep it for later.
/// </summary>
internal sealed class MqContexts
{
    internal readonly byte[] State;
    internal readonly byte[] Mps;

    /// <summary>A set of <paramref name="count"/> contexts, all in state 0 with 0 as the more probable symbol.</summary>
    public MqContexts(int count)
    {
        State = new byte[count];
        Mps = new byte[count];
    }

    private MqContexts(byte[] state, byte[] mps)
    {
        State = state;
        Mps = mps;
    }

    public int Count => State.Length;

    /// <summary>Sets the state (0 to 46) and the more probable symbol (0 or 1) of one context.</summary>
    public void Set(int cx, int state, int mps = 0)
    {
        State[cx] = (byte)state;
        Mps[cx] = (byte)mps;
    }

    /// <summary>Puts every context back in state 0 with 0 as the more probable symbol.</summary>
    public void Reset()
    {
        Array.Clear(State);
        Array.Clear(Mps);
    }

    /// <summary>An independent copy with the same states.</summary>
    public MqContexts Clone() => new((byte[])State.Clone(), (byte[])Mps.Clone());
}

/// <summary>
/// The MQ arithmetic decoder shared by JPEG 2000 (ISO 15444-1, annex C) and JBIG2 (ITU T.88, annex E).
/// Past the end of the data it reads 0xFF bytes, as both standards ask.
/// </summary>
internal sealed class MqDecoder
{
    // Probability estimation table (C.2 in 15444-1, E.1 in T.88): Qe, next state after an MPS, next state after
    // an LPS, and whether an LPS swaps the more probable symbol.
    private static readonly ushort[] Qe =
    [
        0x5601, 0x3401, 0x1801, 0x0AC1, 0x0521, 0x0221, 0x5601, 0x5401, 0x4801, 0x3801, 0x3001, 0x2401,
        0x1C01, 0x1601, 0x5601, 0x5401, 0x5101, 0x4801, 0x3801, 0x3401, 0x3001, 0x2801, 0x2401, 0x2201,
        0x1C01, 0x1801, 0x1601, 0x1401, 0x1201, 0x1101, 0x0AC1, 0x09C1, 0x08A1, 0x0521, 0x0441, 0x02A1,
        0x0221, 0x0141, 0x0111, 0x0085, 0x0049, 0x0025, 0x0015, 0x0009, 0x0005, 0x0001, 0x5601,
    ];

    private static readonly byte[] NextMps =
    [
        1, 2, 3, 4, 5, 38, 7, 8, 9, 10, 11, 12, 13, 29, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24,
        25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 44, 45, 45, 46,
    ];

    private static readonly byte[] NextLps =
    [
        1, 6, 9, 12, 29, 33, 6, 14, 14, 14, 17, 18, 20, 21, 14, 14, 15, 16, 17, 18, 19, 19, 20, 21,
        22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 46,
    ];

    private static readonly bool[] Switch =
    [
        true, false, false, false, false, false, true, false, false, false, false, false, false, false, true, false,
        false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, false,
        false, false, false, false, false, false, false, false, false, false, false, false, false, false, false,
    ];

    private readonly MqContexts _own;
    private byte[] _data = [];
    private int _end;
    private int _pos;
    private uint _c;
    private uint _a;
    private int _ct;

    /// <summary>A decoder with its own set of <paramref name="contexts"/> contexts, used by <see cref="Decode(int)"/>.</summary>
    public MqDecoder(int contexts = 0) => _own = new MqContexts(contexts);

    /// <summary>The decoder's own contexts.</summary>
    public MqContexts Contexts => _own;

    /// <summary>Sets the state and the more probable symbol of one of the decoder's own contexts.</summary>
    public void SetContext(int cx, int state, int mps = 0) => _own.Set(cx, state, mps);

    /// <summary>Starts decoding <paramref name="length"/> bytes of <paramref name="data"/> from <paramref name="start"/> (INITDEC).</summary>
    public void Start(byte[] data, int start, int length)
    {
        _data = data;
        _pos = start;
        _end = start + length;
        _c = (uint)ByteAt(_pos) << 16;
        ByteIn();
        _c <<= 7;
        _ct -= 7;
        _a = 0x8000;
    }

    /// <summary>The byte the decoder is reading in the data.</summary>
    public int Position => _pos;

    private int ByteAt(int i) => i < _end ? _data[i] : 0xFF;

    private void ByteIn()
    {
        if (ByteAt(_pos) == 0xFF)
        {
            int next = ByteAt(_pos + 1);
            if (next > 0x8F)
            {
                // A marker: the data has ended. Feed ones from now on and stay here.
                _c += 0xFF00;
                _ct = 8;
            }
            else
            {
                _pos++;
                _c += (uint)next << 9;
                _ct = 7;
            }
        }
        else
        {
            _pos++;
            _c += (uint)ByteAt(_pos) << 8;
            _ct = 8;
        }
    }

    /// <summary>Decodes one binary decision in context <paramref name="cx"/> of the decoder's own set.</summary>
    public int Decode(int cx) => Decode(_own, cx);

    /// <summary>Decodes one binary decision in context <paramref name="cx"/> of <paramref name="contexts"/>.</summary>
    public int Decode(MqContexts contexts, int cx)
    {
        var state = contexts.State;
        var mps = contexts.Mps;
        int index = state[cx];
        uint qe = Qe[index];
        int d;
        _a -= qe;
        if ((_c >> 16) < qe)
        {
            // The lower part of the interval: the LPS sub-interval, unless the exchange makes it the MPS one.
            if (_a < qe)
            {
                d = mps[cx];
                state[cx] = NextMps[index];
            }
            else
            {
                d = 1 - mps[cx];
                if (Switch[index]) mps[cx] ^= 1;
                state[cx] = NextLps[index];
            }
            _a = qe;
            Renormalize();
        }
        else
        {
            _c -= qe << 16;
            if ((_a & 0x8000) != 0) return mps[cx];
            if (_a < qe)
            {
                d = 1 - mps[cx];
                if (Switch[index]) mps[cx] ^= 1;
                state[cx] = NextLps[index];
            }
            else
            {
                d = mps[cx];
                state[cx] = NextMps[index];
            }
            Renormalize();
        }
        return d;
    }

    private void Renormalize()
    {
        do
        {
            if (_ct == 0) ByteIn();
            _a <<= 1;
            _c <<= 1;
            _ct--;
        }
        while ((_a & 0x8000) == 0);
    }
}
