namespace MotorPdf.Codecs.Images.Dct;

/// <summary>
/// A JPEG decoder for the processes PDF uses (ITU-T T.81): baseline and extended sequential (SOF0, SOF1)
/// and progressive (SOF2), all with Huffman coding, 8 or 12-bit samples, up to four components,
/// restart intervals and the DNL marker. Lossless and arithmetic-coded JPEG are rejected.
/// <para>
/// Coefficients of every scan are kept per component and turned into samples at the end,
/// so baseline and progressive files share the same path.
/// </para>
/// </summary>
internal sealed class JpegDecoder
{
    internal static ReadOnlySpan<byte> ZigZag =>
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5,
        12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51,
        58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
    ];

    internal sealed class Component
    {
        public int Id, H, V, QuantTable;
        public int BlocksPerLine, BlocksPerColumn; // including the blocks that pad the last MCU
        public int UsedBlocksPerLine, UsedBlocksPerColumn; // only the blocks that hold image samples
        public short[] Coefficients = []; // 64 per block, in zig-zag order
        public int DcPredictor;
        public int DcTable, AcTable;
    }

    private readonly byte[] _d;
    private readonly DecodeLimits _limits;
    private readonly MemoryBudget _budget;
    private long _coefficientBytes;
    private readonly int _fallbackHeight;
    private readonly ushort[][] _quant = new ushort[4][];
    private readonly JpegHuffman?[] _dc = new JpegHuffman?[4];
    private readonly JpegHuffman?[] _ac = new JpegHuffman?[4];
    private int _restartInterval;
    private bool _progressive;
    private int _maxH, _maxV, _mcusPerLine, _mcusPerColumn;
    private int _eobRun;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public int Precision { get; private set; } = 8;
    public Component[] Components { get; private set; } = [];

    /// <summary>Transform flag of the Adobe APP14 segment, or null when the file has none.</summary>
    public int? AdobeTransform { get; private set; }
    public bool HasJfif { get; private set; }

    /// <param name="fallbackHeight">Height to use when the frame says 0 and no DNL marker gives it (the image /Height).</param>
    /// <param name="budget">Counts the copy of the data, the coefficients and each plane while it is alive.</param>
    public JpegDecoder(ReadOnlySpan<byte> data, MemoryBudget budget, int fallbackHeight)
    {
        budget.Take(data.Length, "JPEG data");
        _d = data.ToArray();
        _budget = budget;
        _limits = budget.Limits;
        _fallbackHeight = fallbackHeight;
        for (int i = 0; i < 4; i++) _quant[i] = new ushort[64];
    }

    public void Decode()
    {
        int p = FindStart();
        bool frameSeen = false;
        while (p + 1 < _d.Length)
        {
            if (_d[p] != 0xFF) { p++; continue; } // garbage between segments
            int marker = _d[p + 1];
            p += 2;
            if (marker is 0xFF) { p--; continue; } // fill bytes
            if (marker is 0x00 or 0x01 or (>= 0xD0 and <= 0xD8)) continue; // no length
            if (marker == 0xD9) break; // EOI

            if (p + 2 > _d.Length) break;
            int length = (_d[p] << 8) | _d[p + 1];
            if (length < 2) break;
            int end = Math.Min(p + length, _d.Length);
            var segment = _d.AsSpan(p + 2, end - p - 2);
            switch (marker)
            {
                case 0xC0 or 0xC1 or 0xC2:
                    if (frameSeen) break; // only the first frame counts
                    ReadFrame(segment, marker == 0xC2);
                    frameSeen = true;
                    break;
                case 0xC3 or (>= 0xC5 and <= 0xC7) or (>= 0xC9 and <= 0xCB) or (>= 0xCD and <= 0xCF):
                    throw new PdfFormatException($"JPEG process SOF{marker - 0xC0} (lossless, hierarchical or arithmetic) is not supported");
                case 0xC4: ReadHuffmanTables(segment); break;
                case 0xDB: ReadQuantTables(segment); break;
                case 0xDD: _restartInterval = segment.Length >= 2 ? (segment[0] << 8) | segment[1] : 0; break;
                case 0xE0: HasJfif |= segment.StartsWith("JFIF\0"u8); break;
                case 0xEE:
                    if (segment.Length >= 12 && segment.StartsWith("Adobe"u8)) AdobeTransform = segment[11];
                    break;
                case 0xDA:
                    if (!frameSeen) throw new PdfFormatException("JPEG scan before the frame header");
                    end = ReadScan(segment, end);
                    break;
            }
            p = end;
        }
        if (!frameSeen) throw new PdfFormatException("JPEG data has no frame header");
    }

    private int FindStart()
    {
        for (int i = 0; i + 1 < _d.Length; i++)
            if (_d[i] == 0xFF && _d[i + 1] == 0xD8) return i;
        throw new PdfFormatException("JPEG data has no start of image marker");
    }

    private void ReadFrame(ReadOnlySpan<byte> s, bool progressive)
    {
        if (s.Length < 6) throw new PdfFormatException("JPEG frame header too short");
        _progressive = progressive;
        Precision = s[0];
        if (Precision is not (8 or 12)) throw new PdfFormatException($"JPEG sample precision {Precision} is not supported");
        int height = (s[1] << 8) | s[2];
        Width = (s[3] << 8) | s[4];
        int count = s[5];
        if (Width == 0 || count is < 1 or > 4 || s.Length < 6 + 3 * count)
            throw new PdfFormatException("JPEG frame header is not valid");
        if (height == 0) height = FindDnl() ?? _fallbackHeight;
        if (height <= 0) throw new PdfFormatException("JPEG height is unknown");
        Height = height;
        if ((long)Width * Height > _limits.MaxImagePixels)
            throw new PdfLimitException($"JPEG image of {Width}x{Height} pixels is over the limit");

        Components = new Component[count];
        for (int i = 0; i < count; i++)
        {
            int at = 6 + 3 * i;
            int h = s[at + 1] >> 4, v = s[at + 1] & 15;
            if (h is < 1 or > 4 || v is < 1 or > 4) throw new PdfFormatException("JPEG sampling factor is not valid");
            Components[i] = new Component { Id = s[at], H = h, V = v, QuantTable = s[at + 2] & 3 };
        }
        _maxH = Components.Max(c => c.H);
        _maxV = Components.Max(c => c.V);
        _mcusPerLine = (Width + 8 * _maxH - 1) / (8 * _maxH);
        _mcusPerColumn = (Height + 8 * _maxV - 1) / (8 * _maxV);

        long total = 0;
        foreach (var c in Components)
        {
            c.BlocksPerLine = _mcusPerLine * c.H;
            c.BlocksPerColumn = _mcusPerColumn * c.V;
            c.UsedBlocksPerLine = (int)((((long)Width * c.H + _maxH - 1) / _maxH + 7) / 8);
            c.UsedBlocksPerColumn = (int)((((long)Height * c.V + _maxV - 1) / _maxV + 7) / 8);
            total += (long)c.BlocksPerLine * c.BlocksPerColumn * 64 * 2;
        }
        // A second frame header replaces the coefficients of the first one.
        _budget.Give(_coefficientBytes);
        _coefficientBytes = 0;
        _budget.Take(total, "JPEG coefficients");
        _coefficientBytes = total;
        foreach (var c in Components) c.Coefficients = new short[(long)c.BlocksPerLine * c.BlocksPerColumn * 64];
    }

    private int? FindDnl()
    {
        for (int i = 0; i + 5 < _d.Length; i++)
            if (_d[i] == 0xFF && _d[i + 1] == 0xDC) return (_d[i + 4] << 8) | _d[i + 5];
        return null;
    }

    private void ReadHuffmanTables(ReadOnlySpan<byte> s)
    {
        int p = 0;
        while (p + 17 <= s.Length)
        {
            int tc = s[p] >> 4, th = s[p] & 3;
            var counts = s.Slice(p + 1, 16);
            int n = 0;
            foreach (var c in counts) n += c;
            p += 17;
            if (n > 256 || p + n > s.Length) return;
            var table = new JpegHuffman(counts, s.Slice(p, n));
            if (tc == 0) _dc[th] = table; else _ac[th] = table;
            p += n;
        }
    }

    private void ReadQuantTables(ReadOnlySpan<byte> s)
    {
        int p = 0;
        while (p < s.Length)
        {
            int pq = s[p] >> 4, tq = s[p] & 3;
            p++;
            int size = pq == 0 ? 64 : 128;
            if (p + size > s.Length) return;
            var q = _quant[tq];
            for (int i = 0; i < 64; i++) q[i] = pq == 0 ? s[p + i] : (ushort)((s[p + 2 * i] << 8) | s[p + 2 * i + 1]);
            p += size;
        }
    }

    // ---------------------------------------------------------------- scans

    /// <summary>Decodes one scan and gives the position of the marker that follows its data.</summary>
    private int ReadScan(ReadOnlySpan<byte> s, int dataStart)
    {
        if (s.Length < 1) return dataStart;
        int count = s[0];
        if (count is < 1 or > 4 || s.Length < 1 + 2 * count + 3) return dataStart;
        var scan = new Component[count];
        for (int i = 0; i < count; i++)
        {
            int id = s[1 + 2 * i];
            var c = Array.Find(Components, x => x.Id == id);
            if (c is null) return dataStart;
            c.DcTable = s[2 + 2 * i] >> 4 & 3;
            c.AcTable = s[2 + 2 * i] & 3;
            scan[i] = c;
        }
        int at = 1 + 2 * count;
        int ss = s[at], se = s[at + 1], ah = s[at + 2] >> 4, al = s[at + 2] & 15;
        if (!_progressive) { ss = 0; se = 63; ah = 0; al = 0; }
        if (ss > 63 || se > 63 || ss > se || al > 13) return dataStart;

        var bits = new JpegBitReader(_d, dataStart);
        foreach (var c in scan) c.DcPredictor = 0;
        _eobRun = 0;

        BlockDecoder decode = !_progressive ? DecodeBaseline
            : ss == 0 ? (ah == 0 ? DecodeDcFirst : DecodeDcRefine)
            : (ah == 0 ? DecodeAcFirst : DecodeAcRefine);

        int restartsLeft = _restartInterval;
        bool ok = true;
        if (count == 1)
        {
            // A scan of one component goes block by block over the blocks that hold samples, not by MCU.
            var c = scan[0];
            for (int row = 0; row < c.UsedBlocksPerColumn && ok; row++)
            {
                _limits.Cancellation.ThrowIfCancellationRequested();
                for (int col = 0; col < c.UsedBlocksPerLine && ok; col++)
                {
                    if (_restartInterval > 0 && restartsLeft-- == 0) { Restart(ref bits, scan); restartsLeft = _restartInterval - 1; }
                    ok = decode(c, (row * c.BlocksPerLine + col) * 64, ref bits, ss, se, al);
                }
            }
        }
        else
        {
            for (int my = 0; my < _mcusPerColumn && ok; my++)
            {
                _limits.Cancellation.ThrowIfCancellationRequested();
                for (int mx = 0; mx < _mcusPerLine && ok; mx++)
                {
                    if (_restartInterval > 0 && restartsLeft-- == 0) { Restart(ref bits, scan); restartsLeft = _restartInterval - 1; }
                    foreach (var c in scan)
                        for (int v = 0; v < c.V && ok; v++)
                            for (int h = 0; h < c.H && ok; h++)
                                ok = decode(c, ((my * c.V + v) * c.BlocksPerLine + mx * c.H + h) * 64, ref bits, ss, se, al);
                }
            }
        }
        return bits.FindMarker();
    }

    private void Restart(ref JpegBitReader bits, Component[] scan)
    {
        bits.Restart();
        foreach (var c in scan) c.DcPredictor = 0;
        _eobRun = 0;
    }

    private delegate bool BlockDecoder(Component c, int block, ref JpegBitReader bits, int ss, int se, int al);

    private bool DecodeBaseline(Component c, int block, ref JpegBitReader bits, int ss, int se, int al)
    {
        var dc = _dc[c.DcTable];
        var ac = _ac[c.AcTable];
        if (dc is null || ac is null) return false;
        var coef = c.Coefficients;
        int t = dc.Decode(ref bits);
        if (t < 0) return false;
        c.DcPredictor += bits.Receive(t);
        coef[block] = (short)c.DcPredictor;
        for (int k = 1; k < 64;)
        {
            int rs = ac.Decode(ref bits);
            if (rs < 0) return false;
            int r = rs >> 4, size = rs & 15;
            if (size == 0)
            {
                if (r < 15) break; // end of block
                k += 16;
                continue;
            }
            k += r;
            if (k > 63) break;
            coef[block + k] = (short)bits.Receive(size);
            k++;
        }
        return true;
    }

    private bool DecodeDcFirst(Component c, int block, ref JpegBitReader bits, int ss, int se, int al)
    {
        var dc = _dc[c.DcTable];
        if (dc is null) return false;
        int t = dc.Decode(ref bits);
        if (t < 0) return false;
        c.DcPredictor += bits.Receive(t);
        c.Coefficients[block] = (short)(c.DcPredictor << al);
        return true;
    }

    private static bool DecodeDcRefine(Component c, int block, ref JpegBitReader bits, int ss, int se, int al)
    {
        if (bits.Get(1) != 0) c.Coefficients[block] |= (short)(1 << al);
        return true;
    }

    private bool DecodeAcFirst(Component c, int block, ref JpegBitReader bits, int ss, int se, int al)
    {
        if (_eobRun > 0) { _eobRun--; return true; }
        var ac = _ac[c.AcTable];
        if (ac is null) return false;
        var coef = c.Coefficients;
        for (int k = ss; k <= se;)
        {
            int rs = ac.Decode(ref bits);
            if (rs < 0) return false;
            int r = rs >> 4, size = rs & 15;
            if (size == 0)
            {
                if (r < 15)
                {
                    _eobRun = (1 << r) - 1;
                    if (r > 0) _eobRun += bits.Get(r);
                    break;
                }
                k += 16;
                continue;
            }
            k += r;
            if (k > 63) break;
            coef[block + k] = (short)(bits.Receive(size) * (1 << al));
            k++;
        }
        return true;
    }

    /// <summary>Successive approximation of AC coefficients (G.1.2.3), in the order libjpeg's decoder uses.</summary>
    private bool DecodeAcRefine(Component c, int block, ref JpegBitReader bits, int ss, int se, int al)
    {
        var coef = c.Coefficients;
        int p1 = 1 << al, m1 = -1 << al;
        int k = ss;
        if (_eobRun <= 0)
        {
            var ac = _ac[c.AcTable];
            if (ac is null) return false;
            for (; k <= se; k++)
            {
                int rs = ac.Decode(ref bits);
                if (rs < 0) return false;
                int r = rs >> 4, size = rs & 15;
                int value = 0;
                if (size != 0)
                {
                    value = bits.Get(1) != 0 ? p1 : m1; // size is always 1 here
                }
                else if (r != 15)
                {
                    _eobRun = 1 << r;
                    if (r > 0) _eobRun += bits.Get(r);
                    break;
                }
                // Skip r coefficients that are still zero, refining the non-zero ones met on the way.
                while (k <= se)
                {
                    ref short here = ref coef[block + k];
                    if (here != 0) Refine(ref here, ref bits, p1, m1);
                    else
                    {
                        if (r == 0) break;
                        r--;
                    }
                    k++;
                }
                if (value != 0 && k <= se) coef[block + k] = (short)value;
            }
        }
        if (_eobRun > 0)
        {
            for (; k <= se; k++)
            {
                ref short here = ref coef[block + k];
                if (here != 0) Refine(ref here, ref bits, p1, m1);
            }
            _eobRun--;
        }
        return true;
    }

    private static void Refine(ref short coefficient, ref JpegBitReader bits, int p1, int m1)
    {
        if (bits.Get(1) != 0 && (coefficient & p1) == 0)
            coefficient = (short)(coefficient + (coefficient >= 0 ? p1 : m1));
    }

    // ---------------------------------------------------------------- samples

    /// <summary>
    /// Dequantizes and transforms every block of a component into a plane of 8-bit samples. The plane counts in the
    /// budget until the caller gives it back.
    /// </summary>
    public byte[] ComponentPlane(Component c, out int stride)
    {
        stride = c.BlocksPerLine * 8;
        long size = (long)stride * c.BlocksPerColumn * 8;
        _budget.Take(size, "JPEG component plane");
        var plane = new byte[size];
        var q = _quant[c.QuantTable];
        Span<float> block = stackalloc float[64];
        Span<byte> output = stackalloc byte[64];
        for (int by = 0; by < c.UsedBlocksPerColumn; by++)
        {
            _limits.Cancellation.ThrowIfCancellationRequested();
            for (int bx = 0; bx < c.UsedBlocksPerLine; bx++)
            {
                int at = (by * c.BlocksPerLine + bx) * 64;
                for (int k = 0; k < 64; k++) block[ZigZag[k]] = c.Coefficients[at + k] * q[k];
                JpegIdct.Transform(block, output, Precision);
                for (int y = 0; y < 8; y++)
                    output.Slice(y * 8, 8).CopyTo(plane.AsSpan((by * 8 + y) * stride + bx * 8, 8));
            }
        }
        return plane;
    }
}
