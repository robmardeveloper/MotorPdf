namespace MotorPdf.Codecs.Images.Ccitt;

/// <summary>
/// CCITTFaxDecode: Group 3 one-dimensional (K = 0), Group 3 mixed one and two-dimensional (K &gt; 0)
/// and Group 4 (K &lt; 0), with every /DecodeParms entry of ISO 32000 table 11.
/// Gives one bit per pixel. A damaged line ends the image (Group 4) or is skipped up to the next
/// end-of-line code (Group 3). Rows that were not decoded stay white.
/// </summary>
internal sealed class CcittFaxCodec : IImageCodec
{
    public string Name => "CCITTFaxDecode";

    /// <summary>What a decoded row costs besides its bytes: the array header and its reference in the list.</summary>
    private const int RowOverhead = 32;

    public DecodedImage Decode(ReadOnlySpan<byte> data, PdfDictionary? decodeParms, PdfDictionary imageDictionary, IPdfResolver resolver)
    {
        var p = CcittParameters.Read(decodeParms, imageDictionary, resolver);
        var limits = resolver.Limits;
        long height = imageDictionary.GetInteger(resolver, "Height") is long h and > 0 ? h : 0;
        int rowBytes = (p.Columns + 7) / 8;
        long knownRows = p.Rows > 0 ? p.Rows : height;
        if (knownRows > 0 && (long)p.Columns * knownRows > limits.MaxImagePixels)
            throw new PdfLimitException($"CCITT image of {p.Columns}x{knownRows} pixels is over the limit");

        // Alive at once: the input the caller keeps, the two lines of changing elements, every decoded row (an array
        // each, with its header and its place in the list) and at the end the samples.
        var budget = new MemoryBudget(limits, held: data.Length);
        budget.Take(2L * (p.Columns + 4) * sizeof(int), "CCITT line buffers");
        long rowCost = rowBytes + RowOverhead;
        long maxRows = knownRows > 0 ? knownRows : Math.Max(1, limits.MaxImagePixels / p.Columns);
        maxRows = Math.Min(maxRows, Math.Max(0, limits.MaxDecodedStreamBytes - budget.Alive) / rowCost);
        var rows = new List<byte[]>();
        new CcittDecoder(data, p, limits.Cancellation).Run(maxRows, rows);
        budget.Take(rows.Count * rowCost, "CCITT rows");

        int outRows = (int)(height > 0 ? height : p.Rows > 0 ? p.Rows : Math.Max(rows.Count, 1));
        budget.Take((long)outRows * rowBytes, "CCITT samples");
        var samples = new byte[(long)outRows * rowBytes];
        byte white = p.BlackIs1 ? (byte)0x00 : (byte)0xFF;
        samples.AsSpan().Fill(white);
        for (int y = 0; y < rows.Count && y < outRows; y++)
        {
            var row = rows[y];
            var target = samples.AsSpan(y * rowBytes, rowBytes);
            // The decoder writes 1 for black. Without BlackIs1, black is 0 in the output.
            for (int i = 0; i < rowBytes; i++) target[i] = p.BlackIs1 ? row[i] : (byte)~row[i];
        }
        return new DecodedImage
        {
            Width = p.Columns,
            Height = outRows,
            Components = 1,
            BitsPerComponent = 1,
            Samples = samples,
        };
    }
}

internal readonly record struct CcittParameters(
    int K, bool EndOfLine, bool EncodedByteAlign, int Columns, int Rows, bool EndOfBlock, bool BlackIs1, int DamagedRowsBeforeError)
{
    /// <summary>Wider than any fax and enough for every real scan, so a broken /Columns cannot ask for gigabytes per row.</summary>
    public const int MaxColumns = 1 << 20;

    public static CcittParameters Read(PdfDictionary? parms, PdfDictionary image, IPdfResolver r)
    {
        parms ??= PdfDictionary.Empty;
        long columns = parms.GetInteger(r, "Columns") ?? image.GetInteger(r, "Width") ?? 1728;
        if (columns <= 0 || columns > MaxColumns) columns = 1728;
        long rows = parms.GetInteger(r, "Rows") ?? 0;
        return new CcittParameters(
            K: (int)Math.Clamp(parms.GetInteger(r, "K") ?? 0, int.MinValue, int.MaxValue),
            EndOfLine: parms.GetBoolean(r, "EndOfLine", false),
            EncodedByteAlign: parms.GetBoolean(r, "EncodedByteAlign", false),
            Columns: (int)columns,
            Rows: rows is > 0 and <= int.MaxValue ? (int)rows : 0,
            EndOfBlock: parms.GetBoolean(r, "EndOfBlock", true),
            BlackIs1: parms.GetBoolean(r, "BlackIs1", false),
            DamagedRowsBeforeError: (int)Math.Clamp(parms.GetInteger(r, "DamagedRowsBeforeError") ?? 0, 0, int.MaxValue));
    }
}

/// <summary>
/// Decodes lines as lists of changing elements, the positions where the colour changes,
/// as T.4 and T.6 describe them. Element 0 is where the first black run starts.
/// </summary>
internal ref struct CcittDecoder
{
    private const int Eol = 0b000000000001; // 12 bits

    private readonly ReadOnlySpan<byte> _data;
    private readonly CcittParameters _p;
    private readonly CancellationToken _cancellation;
    private long _bit; // position of the next bit to read
    private int[] _reference; // changing elements of the line above, closed by two sentinels
    private int[] _current;
    private int _referenceCount, _currentCount;

    public CcittDecoder(ReadOnlySpan<byte> data, CcittParameters p, CancellationToken cancellation)
    {
        _data = data;
        _p = p;
        _cancellation = cancellation;
        // A line has at most one changing element per column, plus room for the sentinels.
        _reference = new int[p.Columns + 4];
        _current = new int[p.Columns + 4];
        // The line above the first one is all white.
        _reference[0] = _reference[1] = p.Columns;
        _referenceCount = 0;
    }

    private readonly long BitsLeft => (long)_data.Length * 8 - _bit;

    /// <summary>The position of the next bit to read. JBIG2 uses it to know how many bytes an MMR bitmap took.</summary>
    public readonly long BitPosition => _bit;

    public void Run(long maxRows, List<byte[]> rows)
    {
        int damaged = 0;
        while (rows.Count < maxRows && BitsLeft > 0)
        {
            if ((rows.Count & 63) == 0) _cancellation.ThrowIfCancellationRequested();
            if (!StartLine(out bool twoDimensional)) break;

            long lineStart = _bit;
            bool ok = twoDimensional ? Decode2D() : Decode1D();
            if (!ok)
            {
                // Group 4 has no way to find the next line. Group 3 can look for the next EOL.
                if (_p.K < 0 || !SkipToNextEol(lineStart)) break;
                if (_p.DamagedRowsBeforeError > 0 && ++damaged > _p.DamagedRowsBeforeError) break;
                // The damaged line is shown as a copy of the one above, as fax machines do.
                rows.Add(Render(_reference, _referenceCount));
                continue;
            }
            damaged = 0;
            rows.Add(Render(_current, _currentCount));
            (_reference, _current) = (_current, _reference);
            _referenceCount = _currentCount;
            _reference[_referenceCount] = _reference[_referenceCount + 1] = _p.Columns;
        }
    }

    /// <summary>
    /// Reads what comes before a line: alignment, fill bits, the EOL and, for K &gt; 0, the tag bit.
    /// False at the end of the data or of the block (EOFB in Group 4, RTC in Group 3).
    /// </summary>
    private bool StartLine(out bool twoDimensional)
    {
        twoDimensional = _p.K < 0;
        if (_p.K < 0)
        {
            if (_p.EncodedByteAlign) Align();
            // EOFB is two EOL codes. One is enough to stop: nothing else may follow it.
            if (Peek(12) == Eol) return false;
            return BitsLeft > 0;
        }

        if (_p.EncodedByteAlign && !_p.EndOfLine) Align();
        int eols = 0;
        // Fill bits are zeros before an EOL. Skip them only when an EOL really follows.
        while (true)
        {
            int zeros = CountZeros(Math.Min(BitsLeft, 4096));
            if (zeros >= 11 && Peek(zeros + 1) == 1)
            {
                _bit += zeros + 1;
                eols++;
                // Six EOLs in a row (RTC) end a Group 3 image. Two are enough to know it.
                if (eols >= 2 && _p.EndOfBlock) return false;
                // With K > 0 the RTC is EOL plus the tag bit 1, six times.
                if (_p.K > 0 && Peek(13) == (1 << 12 | Eol))
                {
                    _bit++;
                    if (_p.EndOfBlock) return false;
                }
                continue;
            }
            break;
        }
        if (BitsLeft <= 0) return false;
        if (_p.K > 0)
        {
            twoDimensional = ReadBit() == 0; // tag bit: 1 means a one-dimensional line
        }
        return true;
    }

    private bool Decode1D()
    {
        _currentCount = 0;
        int a0 = 0;
        bool black = false;
        while (a0 < _p.Columns)
        {
            int run = ReadRun(black);
            if (run < 0) return false;
            a0 = Math.Min(a0 + run, _p.Columns);
            Add(a0);
            black = !black;
        }
        return true;
    }

    private bool Decode2D()
    {
        _currentCount = 0;
        int columns = _p.Columns;
        int a0 = -1;
        bool black = false;
        int refIndex = 0; // the reference search never moves left, so it starts where it stopped
        while (a0 < columns)
        {
            // b1: the first changing element on the line above, right of a0, of the colour opposite to a0's.
            // Elements at even positions start a black run, so they are the ones of interest when a0 is white.
            if (refIndex > 0) refIndex--;
            while (refIndex < _referenceCount && (_reference[refIndex] <= a0 || (refIndex & 1) != (black ? 1 : 0))) refIndex++;
            int b1 = refIndex < _referenceCount ? _reference[refIndex] : columns;
            int b2 = refIndex + 1 < _referenceCount ? _reference[refIndex + 1] : columns;

            int code = CcittTables.Modes[Peek(7)];
            if (code == 0) return false;
            _bit += code & 0xFF;
            switch ((CcittTables.Mode)(code >> 8))
            {
                case CcittTables.Mode.Pass:
                    a0 = b2;
                    break;
                case CcittTables.Mode.Horizontal:
                {
                    int start = Math.Max(a0, 0);
                    int run1 = ReadRun(black);
                    if (run1 < 0) return false;
                    int run2 = ReadRun(!black);
                    if (run2 < 0) return false;
                    int a1 = Math.Min(start + run1, columns);
                    int a2 = Math.Min(a1 + run2, columns);
                    Add(a1);
                    Add(a2);
                    a0 = a2;
                    break;
                }
                case CcittTables.Mode.Extension:
                    return false; // uncompressed mode is not supported
                default:
                {
                    int delta = (CcittTables.Mode)(code >> 8) switch
                    {
                        CcittTables.Mode.V0 => 0,
                        CcittTables.Mode.VR1 => 1,
                        CcittTables.Mode.VR2 => 2,
                        CcittTables.Mode.VR3 => 3,
                        CcittTables.Mode.VL1 => -1,
                        CcittTables.Mode.VL2 => -2,
                        _ => -3,
                    };
                    int a1 = b1 + delta;
                    if (a1 < 0 || a1 > columns || a1 < a0) return false;
                    Add(a1);
                    a0 = a1;
                    black = !black;
                    break;
                }
            }
        }
        return true;
    }

    /// <summary>Adds a changing element. Equal neighbours cancel out (a run of length zero).</summary>
    private void Add(int position)
    {
        if (_currentCount > 0 && position < _current[_currentCount - 1]) position = _current[_currentCount - 1];
        if (_currentCount >= _current.Length - 2) return;
        _current[_currentCount++] = position;
    }

    private readonly byte[] Render(int[] changes, int count)
    {
        var row = new byte[(_p.Columns + 7) / 8];
        for (int i = 0; i + 1 <= count; i += 2)
        {
            int from = changes[i];
            int to = i + 1 < count ? changes[i + 1] : _p.Columns;
            for (int x = from; x < to && x < _p.Columns; x++) row[x >> 3] |= (byte)(0x80 >> (x & 7));
        }
        return row;
    }

    /// <summary>A run of one colour: make-up codes followed by one terminating code. -1 when the bits are not a code.</summary>
    private int ReadRun(bool black)
    {
        var table = black ? CcittTables.Black : CcittTables.White;
        int total = 0;
        while (true)
        {
            if (BitsLeft <= 0) return -1;
            int entry = table[Peek(CcittTables.LookupBits)];
            if (entry == 0) return -1;
            _bit += entry & 0xFF;
            int run = entry >> 8;
            total += run;
            if (total > _p.Columns) total = _p.Columns; // keeps the sum bounded on broken data
            if (run < 64) return total;
        }
    }

    private bool SkipToNextEol(long from)
    {
        _bit = from;
        while (BitsLeft >= 12)
        {
            if (Peek(12) == Eol) return true; // StartLine consumes it
            _bit++;
        }
        return false;
    }

    private void Align() => _bit = (_bit + 7) & ~7L;

    private int ReadBit()
    {
        int b = Peek(1);
        _bit++;
        return b;
    }

    private readonly int CountZeros(long max)
    {
        int n = 0;
        while (n < max && Peek(n + 1) == 0) n++;
        return n;
    }

    /// <summary>The next <paramref name="count"/> bits (up to 24 at a time for codes, more for zero counting), zeros past the end.</summary>
    private readonly int Peek(int count)
    {
        if (count > 24)
        {
            // Only used to look at a long run of zeros followed by a one: the last bit is what matters.
            long at = _bit + count - 1;
            if (at >= (long)_data.Length * 8) return 0;
            return (_data[(int)(at >> 3)] >> (7 - (int)(at & 7))) & 1;
        }
        int value = 0;
        for (int i = 0; i < count; i++)
        {
            long at = _bit + i;
            int bit = at < (long)_data.Length * 8 ? (_data[(int)(at >> 3)] >> (7 - (int)(at & 7))) & 1 : 0;
            value = (value << 1) | bit;
        }
        return value;
    }
}
