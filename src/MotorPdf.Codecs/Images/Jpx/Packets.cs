namespace MotorPdf.Codecs.Images.Jpx;

/// <summary>
/// Reads the bits of packet headers (B.10.1). After a 0xFF byte the next one holds only seven bits.
/// Past the end it reads zeros, so a truncated header ends the packet instead of failing.
/// </summary>
internal sealed class HeaderBits(byte[] data, int start, int end)
{
    private int _buffer;
    private int _bits;
    private bool _afterFF;

    public int Position { get; set; } = start;
    public int End => end;
    public byte[] Data => data;

    public int Bit()
    {
        if (_bits == 0)
        {
            _buffer = Position < end ? data[Position] : 0;
            Position++;
            _bits = _afterFF ? 7 : 8;
            _afterFF = _buffer == 0xFF;
        }
        _bits--;
        return (_buffer >> _bits) & 1;
    }

    public int Bits(int n)
    {
        int v = 0;
        for (int i = 0; i < n; i++) v = (v << 1) | Bit();
        return v;
    }

    /// <summary>Ends the header at a byte boundary. A header that ends on 0xFF is followed by one more byte.</summary>
    public void Align()
    {
        _bits = 0;
        if (_afterFF) Position++;
        _afterFF = false;
    }

    /// <summary>Skips a marker of <paramref name="length"/> bytes if the data has it here (SOP or EPH).</summary>
    public void SkipMarker(int marker, int length)
    {
        if (Position + 1 < end && data[Position] == 0xFF && data[Position + 1] == (marker & 0xFF)) Position += length;
    }
}

/// <summary>
/// A tag tree (B.10.2): a quad tree of minimum values over a grid of code-blocks, decoded bit by bit and only as
/// far as each question needs.
/// </summary>
internal sealed class TagTree
{
    private readonly int[] _value;
    private readonly int[] _low;
    private readonly int[] _parent;
    private readonly int _width;

    public TagTree(int width, int height)
    {
        _width = width;
        var parents = new List<int>();
        var levels = new List<(int Start, int W, int H)>();
        int w = width, h = height, start = 0;
        do
        {
            levels.Add((start, w, h));
            start += w * h;
            if (w == 1 && h == 1) break;
            w = (w + 1) / 2;
            h = (h + 1) / 2;
        }
        while (true);
        _value = new int[start];
        _low = new int[start];
        _parent = new int[start];
        Array.Fill(_value, int.MaxValue);
        for (int l = 0; l < levels.Count; l++)
        {
            var (s, lw, lh) = levels[l];
            for (int y = 0; y < lh; y++)
            for (int x = 0; x < lw; x++)
                _parent[s + y * lw + x] = l + 1 < levels.Count ? levels[l + 1].Start + (y / 2) * levels[l + 1].W + x / 2 : -1;
        }
    }

    /// <summary>Reads bits until it knows whether the value of leaf (x, y) is below <paramref name="threshold"/>.</summary>
    public bool Below(HeaderBits bits, int x, int y, int threshold)
    {
        Span<int> path = stackalloc int[34];
        int depth = 0;
        for (int n = y * _width + x; n >= 0; n = _parent[n]) path[depth++] = n;
        int low = 0;
        for (int k = depth - 1; k >= 0; k--)
        {
            int n = path[k];
            if (low > _low[n]) _low[n] = low;
            else low = _low[n];
            while (low < threshold && low < _value[n])
            {
                if (bits.Bit() != 0) _value[n] = low;
                else low++;
            }
            _low[n] = low;
        }
        return _value[path[0]] < threshold;
    }

    /// <summary>Reads the whole value of leaf (x, y).</summary>
    public int Value(HeaderBits bits, int x, int y)
    {
        int threshold = 1;
        while (!Below(bits, x, y, threshold))
        {
            threshold++;
            if (threshold > 64) break; // damaged data: no sensible value is this large
        }
        return _value[y * _width + x] == int.MaxValue ? threshold : _value[y * _width + x];
    }
}
