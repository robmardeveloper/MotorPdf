namespace MotorPdf.Codecs.Images.Dct;

/// <summary>
/// A Huffman table from a DHT segment (ITU-T T.81 annex C). Codes up to 8 bits are found with one lookup,
/// longer ones with the MAXCODE / VALPTR procedure of figure F.16.
/// </summary>
internal sealed class JpegHuffman
{
    private const int FastBits = 8;

    private readonly ushort[] _fast = new ushort[1 << FastBits]; // (length << 8) | symbol, 0 when the code is longer
    private readonly int[] _maxCode = new int[18];
    private readonly int[] _minCode = new int[17];
    private readonly int[] _valPtr = new int[17];
    private readonly byte[] _values;

    /// <param name="counts">Number of codes of each length 1 to 16.</param>
    /// <param name="values">Symbols in code order.</param>
    public JpegHuffman(ReadOnlySpan<byte> counts, ReadOnlySpan<byte> values)
    {
        _values = values.ToArray();
        int code = 0, k = 0;
        for (int length = 1; length <= 16; length++)
        {
            int n = counts[length - 1];
            _valPtr[length] = k;
            _minCode[length] = code;
            // A broken table may declare more codes than fit in this length. The extra ones are dropped.
            n = Math.Min(n, Math.Max(0, (1 << length) - code));
            n = Math.Min(n, _values.Length - k);
            for (int i = 0; i < n; i++, code++, k++)
            {
                if (length > FastBits) continue;
                int shift = FastBits - length;
                for (int j = 0; j < 1 << shift; j++) _fast[(code << shift) + j] = (ushort)((length << 8) | _values[k]);
            }
            _maxCode[length] = n > 0 ? code - 1 : -1;
            code <<= 1;
        }
        _maxCode[17] = int.MaxValue;
    }

    /// <summary>The next symbol, or -1 when the bits are not a code of this table.</summary>
    public int Decode(ref JpegBitReader bits)
    {
        int fast = _fast[bits.Peek(FastBits)];
        if (fast != 0)
        {
            bits.Skip(fast >> 8);
            return fast & 0xFF;
        }
        for (int length = FastBits + 1; length <= 16; length++)
        {
            int code = bits.Peek(length);
            if (_maxCode[length] >= 0 && code <= _maxCode[length])
            {
                bits.Skip(length);
                int index = _valPtr[length] + code - _minCode[length];
                return (uint)index < (uint)_values.Length ? _values[index] : -1;
            }
        }
        return -1;
    }
}

/// <summary>
/// Reads the entropy-coded data of a scan: removes the stuffed zero after each 0xFF and stops at markers,
/// giving zero bits from then on, as libjpeg and other decoders do with truncated data.
/// </summary>
internal ref struct JpegBitReader(ReadOnlySpan<byte> data, int position)
{
    private readonly ReadOnlySpan<byte> _data = data;
    private uint _buffer;
    private int _count;

    /// <summary>Position of the next unread byte. While <see cref="AtMarker"/> it is the 0xFF of the marker.</summary>
    public int Position { get; private set; } = position;

    public bool AtMarker { get; private set; }

    private void Fill()
    {
        while (_count <= 24)
        {
            uint b = 0;
            if (!AtMarker && Position < _data.Length)
            {
                b = _data[Position];
                if (b == 0xFF)
                {
                    int next = Position + 1 < _data.Length ? _data[Position + 1] : -1;
                    if (next == 0x00) Position += 2;
                    else if (next == 0xFF) { Position++; continue; } // fill byte before a marker
                    else { AtMarker = true; b = 0; }
                }
                else Position++;
            }
            _buffer |= b << (24 - _count);
            _count += 8;
        }
    }

    public int Peek(int n)
    {
        if (_count < n) Fill();
        return (int)(_buffer >> (32 - n));
    }

    public void Skip(int n)
    {
        _buffer <<= n;
        _count -= n;
    }

    public int Get(int n)
    {
        if (n == 0) return 0;
        int v = Peek(n);
        Skip(n);
        return v;
    }

    /// <summary>Reads <paramref name="s"/> bits and gives them the sign of figure F.12 (EXTEND).</summary>
    public int Receive(int s)
    {
        if (s == 0) return 0;
        if (s > 16) s = 16;
        int v = Get(s);
        return v < 1 << (s - 1) ? v - (1 << s) + 1 : v;
    }

    /// <summary>Drops the buffered bits and moves past the next restart marker, if there is one.</summary>
    public void Restart()
    {
        _buffer = 0;
        _count = 0;
        AtMarker = false;
        int p = Position;
        while (p + 1 < _data.Length)
        {
            if (_data[p] == 0xFF && _data[p + 1] is >= 0xD0 and <= 0xD7) { Position = p + 2; return; }
            if (_data[p] == 0xFF && _data[p + 1] is not (0x00 or 0xFF)) { Position = p; return; } // another marker: leave it
            p++;
        }
        Position = _data.Length;
    }

    /// <summary>The position of the marker that ends the scan.</summary>
    public readonly int FindMarker()
    {
        int p = Position;
        while (p + 1 < _data.Length)
        {
            if (_data[p] == 0xFF && _data[p + 1] is not (0x00 or 0xFF) and not (>= 0xD0 and <= 0xD7)) return p;
            p++;
        }
        return _data.Length;
    }
}
