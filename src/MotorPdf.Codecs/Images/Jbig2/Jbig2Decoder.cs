using System.Buffers.Binary;
using MotorPdf.Codecs.Images.Arithmetic;

namespace MotorPdf.Codecs.Images.Jbig2;

/// <summary>
/// Decodes the segments of one page and composes the page as T.88 clause 8 describes: the page buffer,
/// the auxiliary buffers of intermediate regions, and the combination operators.
/// Segments of other pages are skipped. Broken data stops the decoding and leaves the page as it is.
/// </summary>
/// <param name="held">Bytes alive before the decoding starts: the input and its copies.</param>
internal sealed class Jbig2Decoder(DecodeLimits limits, uint? pageNumber = null, long held = 0)
{
    private readonly Dictionary<uint, Region> _regions = [];
    private readonly Dictionary<uint, SymbolDictionaryResult> _dictionaries = [];
    private readonly Dictionary<uint, HuffmanTable> _tables = [];
    private readonly Dictionary<uint, Jbig2Bitmap[]> _patterns = [];
    private readonly Jbig2Budget _budget = new(limits, held);
    private uint? _pageNumber = pageNumber;
    private int _defaultPixel;
    private bool _finished;
    private bool _heightUnknown;

    /// <summary>The limits with the memory lowered by what the decoder keeps now: input, page, symbols and regions.</summary>
    public DecodeLimits Left => _budget.Left;

    /// <summary>The page, or null if no page information segment was found.</summary>
    public Jbig2Bitmap? Page { get; private set; }

    /// <summary>A region decoded into an auxiliary buffer, waiting for a refinement to draw it (8.2, step 5 b).</summary>
    private sealed record Region(Jbig2Bitmap Bitmap, RegionInfo Info);

    private readonly record struct RegionInfo(int Width, int Height, int X, int Y, CombinationOperator Op);

    /// <summary>Decodes the segments in order. JBIG2Globals go first, in the same numbering.</summary>
    public void Process(IEnumerable<Jbig2Segment> segments)
    {
        foreach (var segment in segments)
        {
            if (_finished) return;
            if (segment.Page != 0 && _pageNumber is { } page && segment.Page != page) continue;
            try
            {
                ProcessSegment(segment);
            }
            catch (Jbig2DataException)
            {
                _finished = true;
            }
            catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException)
            {
                _finished = true;
            }
        }
    }

    private void ProcessSegment(Jbig2Segment s)
    {
        switch (s.Type)
        {
            case 0:
                _dictionaries[s.Number] = SymbolDictionary.Decode(s, ReferredSymbols(s), ReferredTables(s),
                    LastReferredDictionary(s), _budget, limits);
                break;
            case 4 or 6 or 7:
                TextRegionSegment(s);
                break;
            case 16:
                _patterns[s.Number] = PatternDictionary.Decode(s, _budget, limits);
                break;
            case 20 or 22 or 23:
                HalftoneSegment(s);
                break;
            case 53:
                _tables[s.Number] = HuffmanTable.Parse(s.Source, s.Start, s.Length);
                break;
            case 36 or 38 or 39:
                GenericRegionSegment(s);
                break;
            case 40 or 42 or 43:
                RefinementSegment(s);
                break;
            case 48:
                PageInformation(s);
                break;
            case 49 or 51:
                if (s.Type == 51 || Page is not null) _finished = true;
                break;
            case 50:
                EndOfStripe(s);
                break;
            // Profiles and extensions carry nothing needed to draw the page.
        }
    }

    private void PageInformation(Jbig2Segment s)
    {
        if (Page is not null)
        {
            _finished = true;
            return;
        }
        var d = s.Data;
        if (d.Length < 19) throw new Jbig2DataException("Page information segment is too short");
        uint width = BinaryPrimitives.ReadUInt32BigEndian(d);
        uint height = BinaryPrimitives.ReadUInt32BigEndian(d[4..]);
        int flags = d[16];
        _defaultPixel = (flags >> 2) & 1;
        // An unknown height (0xFFFFFFFF) grows with the regions and the end of stripe segments.
        _heightUnknown = height == 0xFFFFFFFF;
        long knownHeight = _heightUnknown ? 0 : height;
        Jbig2Bitmap.CheckSize(width, knownHeight, _budget.Left);
        _budget.Hold((width + 7) / 8 * knownHeight);
        Page = new Jbig2Bitmap((int)width, (int)knownHeight);
        Page.Fill(_defaultPixel);
        _pageNumber ??= s.Page;
    }

    private void EndOfStripe(Jbig2Segment s)
    {
        if (Page is null || s.Length < 4) return;
        long rows = (long)BinaryPrimitives.ReadUInt32BigEndian(s.Data) + 1;
        GrowPage(rows);
    }

    private void GrowPage(long height)
    {
        if (Page is null || height <= Page.Height) return;
        // The old rows are alive while they are copied into the taller page.
        Jbig2Bitmap.CheckSize(Page.Width, height, _budget.Left);
        _budget.Hold((long)Page.Stride * (height - Page.Height));
        Page.GrowTo((int)height, _defaultPixel);
    }

    /// <summary>
    /// Keeps an intermediate region until a refinement uses it. It counts in the budget meanwhile, so regions nobody
    /// uses cannot pile up past the memory limit. A region with the number of an older one replaces it, so the old one
    /// is taken off first and only the new one counts against the limit.
    /// </summary>
    private void Keep(uint number, Jbig2Bitmap bitmap, RegionInfo info)
    {
        if (_regions.Remove(number, out var old)) _budget.Remove(old.Bitmap);
        _budget.Add(bitmap);
        _regions[number] = new Region(bitmap, info);
    }

    private RegionInfo ReadRegionInfo(ReadOnlySpan<byte> d)
    {
        if (d.Length < 17) throw new Jbig2DataException("Region segment information is too short");
        uint width = BinaryPrimitives.ReadUInt32BigEndian(d);
        uint height = BinaryPrimitives.ReadUInt32BigEndian(d[4..]);
        int x = BinaryPrimitives.ReadInt32BigEndian(d[8..]);
        int y = BinaryPrimitives.ReadInt32BigEndian(d[12..]);
        int op = d[16] & 7;
        Jbig2Bitmap.CheckSize(width, height, _budget.Left);
        _budget.Work(width, height);
        return new RegionInfo((int)width, (int)height, x, y, op > 4 ? CombinationOperator.Or : (CombinationOperator)op);
    }

    private void GenericRegionSegment(Jbig2Segment s)
    {
        var d = s.Data;
        var info = ReadRegionInfo(d);
        if (d.Length < 18) throw new Jbig2DataException("Generic region segment is too short");
        int flags = d[17];
        bool mmr = (flags & 1) != 0;
        int template = (flags >> 1) & 3;
        bool tpgdon = (flags & 8) != 0;
        int pos = 18;
        Span<sbyte> at = stackalloc sbyte[8];
        if (!mmr)
        {
            int atBytes = template == 0 ? 8 : 2;
            if (d.Length < pos + atBytes) throw new Jbig2DataException("Generic region AT flags are cut short");
            for (int i = 0; i < atBytes; i++) at[i] = (sbyte)d[pos + i];
            pos += atBytes;
        }

        int end = d.Length;
        int height = info.Height;
        if (s.UnknownLength && end >= pos + 4)
        {
            // The last four bytes hold the real number of rows (7.4.6.4).
            uint rows = BinaryPrimitives.ReadUInt32BigEndian(d[(end - 4)..]);
            height = (int)Math.Min(rows, (uint)height);
            end -= 4;
        }

        Jbig2Bitmap bitmap;
        if (mmr)
        {
            bitmap = GenericRegion.DecodeMmr(d[pos..end], info.Width, height, limits.Cancellation, out _);
        }
        else
        {
            var mq = new MqDecoder();
            mq.Start(s.Source, s.Start + pos, end - pos);
            bitmap = GenericRegion.DecodeArithmetic(mq, new MqContexts(GenericRegion.ContextCount),
                info.Width, height, template, tpgdon, at, null, limits.Cancellation);
        }

        if (s.Type == 36) Keep(s.Number, bitmap, info);
        else DrawOnPage(bitmap, info.X, info.Y, info.Op);
    }

    private void RefinementSegment(Jbig2Segment s)
    {
        var d = s.Data;
        var info = ReadRegionInfo(d);
        if (d.Length < 18) throw new Jbig2DataException("Refinement region segment is too short");
        int flags = d[17];
        int template = flags & 1;
        bool tpgron = (flags & 2) != 0;
        int pos = 18;
        Span<sbyte> at = stackalloc sbyte[4];
        if (template == 0)
        {
            if (d.Length < pos + 4) throw new Jbig2DataException("Refinement AT flags are cut short");
            for (int i = 0; i < 4; i++) at[i] = (sbyte)d[pos + i];
            pos += 4;
        }

        // 7.4.7.4: the buffer of the intermediate region referred to, or else the page under this region.
        Region? referred = null;
        foreach (uint number in s.Referred)
            if (_regions.TryGetValue(number, out var r))
            {
                referred = r;
                _regions.Remove(number);
                _budget.Remove(r.Bitmap);
                break;
            }
        Jbig2Bitmap reference;
        if (referred is not null) reference = referred.Bitmap;
        else if (Page is not null) reference = Page.Crop(info.X, info.Y, info.Width, info.Height);
        else throw new Jbig2DataException("Refinement with nothing to refine");

        var mq = new MqDecoder();
        mq.Start(s.Source, s.Start + pos, d.Length - pos);
        var bitmap = RefinementRegion.Decode(mq, new MqContexts(RefinementRegion.ContextCount),
            info.Width, info.Height, template, reference, 0, 0, tpgron, at, limits.Cancellation);

        if (s.Type == 40) Keep(s.Number, bitmap, info);
        else DrawOnPage(bitmap, info.X, info.Y, info.Op);
    }

    /// <summary>The symbols exported by the dictionaries <paramref name="s"/> refers to, in the order it refers to them.</summary>
    private List<Jbig2Bitmap> ReferredSymbols(Jbig2Segment s)
    {
        var symbols = new List<Jbig2Bitmap>();
        foreach (uint number in s.Referred)
            if (_dictionaries.TryGetValue(number, out var dictionary)) symbols.AddRange(dictionary.Exports);
        return symbols;
    }

    private List<HuffmanTable> ReferredTables(Jbig2Segment s)
    {
        var tables = new List<HuffmanTable>();
        foreach (uint number in s.Referred)
            if (_tables.TryGetValue(number, out var table)) tables.Add(table);
        return tables;
    }

    private SymbolDictionaryResult? LastReferredDictionary(Jbig2Segment s)
    {
        SymbolDictionaryResult? last = null;
        foreach (uint number in s.Referred)
            if (_dictionaries.TryGetValue(number, out var dictionary)) last = dictionary;
        return last;
    }

    private void TextRegionSegment(Jbig2Segment s)
    {
        var d = s.Data;
        var info = ReadRegionInfo(d);
        if (d.Length < 19) throw new Jbig2DataException("Text region segment is too short");
        int flags = BinaryPrimitives.ReadUInt16BigEndian(d[17..]);
        bool huffman = (flags & 1) != 0;
        bool refine = (flags & 2) != 0;
        int logStrips = (flags >> 2) & 3;
        int corner = (flags >> 4) & 3;
        bool transposed = (flags & 0x40) != 0;
        var op = (CombinationOperator)((flags >> 7) & 3);
        int defaultPixel = (flags >> 9) & 1;
        // Bits 10 to 14, a signed number: moved to the top of the int and back, the sign comes along.
        int dsOffset = (flags << 17) >> 27;
        int refinementTemplate = (flags >> 15) & 1;
        int pos = 19;
        int huffmanFlags = 0;
        if (huffman)
        {
            if (d.Length < pos + 2) throw new Jbig2DataException("Text region Huffman flags are cut short");
            huffmanFlags = BinaryPrimitives.ReadUInt16BigEndian(d[pos..]);
            pos += 2;
        }
        sbyte[] refinementAt = [-1, -1, -1, -1];
        if (refine && refinementTemplate == 0)
        {
            if (d.Length < pos + 4) throw new Jbig2DataException("Text region refinement AT flags are cut short");
            for (int i = 0; i < 4; i++) refinementAt[i] = (sbyte)d[pos + i];
            pos += 4;
        }
        if (d.Length < pos + 4) throw new Jbig2DataException("Text region segment is too short");
        long instances = BinaryPrimitives.ReadUInt32BigEndian(d[pos..]);
        pos += 4;

        var symbols = ReferredSymbols(s);
        var c = new Jbig2Coding();
        if (huffman)
        {
            // 7.4.3.1.6: the user tables come from the tables segments in this order.
            var tables = ReferredTables(s);
            int user = 0;
            HuffmanTable Select(int selection, int first, int second, int third)
            {
                int number = selection switch { 0 => first, 1 => second, 2 => third, _ => -1 };
                if (number > 0) return HuffmanTable.Standard(number);
                if (selection == 3 && user < tables.Count) return tables[user++];
                throw new Jbig2DataException("Text region with a wrong table selection");
            }
            c.Fs = Select(huffmanFlags & 3, 6, 7, 0);
            c.Ds = Select((huffmanFlags >> 2) & 3, 8, 9, 10);
            c.Dt = Select((huffmanFlags >> 4) & 3, 11, 12, 13);
            c.Rdw = Select((huffmanFlags >> 6) & 3, 14, 15, 0);
            c.Rdh = Select((huffmanFlags >> 8) & 3, 14, 15, 0);
            c.Rdx = Select((huffmanFlags >> 10) & 3, 14, 15, 0);
            c.Rdy = Select((huffmanFlags >> 12) & 3, 14, 15, 0);
            c.Rsize = ((huffmanFlags >> 14) & 1) == 0 ? HuffmanTable.Standard(1) : Select(3, 0, 0, 0);
            c.Bits = new Jbig2BitReader(s.Source, s.Start + pos, d.Length - pos);
            c.SymbolIds = HuffmanTable.FromLengths(SymbolIdCodeLengths(c.Bits, symbols.Count));
        }
        else
        {
            c.Mq = new MqDecoder();
            c.Mq.Start(s.Source, s.Start + pos, d.Length - pos);
            c.Iaid = new SymbolIdDecoder(SymbolIdDecoder.CodeLength(symbols.Count));
        }

        var p = new TextRegionParameters
        {
            Width = info.Width,
            Height = info.Height,
            Instances = instances,
            Symbols = symbols,
            Refine = refine,
            LogStrips = logStrips,
            ReferenceCorner = corner,
            Transposed = transposed,
            Operator = op,
            DefaultPixel = defaultPixel,
            DsOffset = dsOffset,
            RefinementTemplate = refinementTemplate,
            RefinementAt = refinementAt,
        };
        var bitmap = TextRegion.Decode(p, c, _budget.Left);
        if (s.Type == 4) Keep(s.Number, bitmap, info);
        else DrawOnPage(bitmap, info.X, info.Y, info.Op);
    }

    /// <summary>
    /// 7.4.3.1.7: the code lengths of the symbol IDs, themselves Huffman-coded with run codes for repeats and zeros.
    /// </summary>
    internal static int[] SymbolIdCodeLengths(Jbig2BitReader bits, int symbolCount)
    {
        Span<int> runCodeLengths = stackalloc int[35];
        for (int i = 0; i < 35; i++) runCodeLengths[i] = (int)bits.ReadBits(4);
        var runCodes = HuffmanTable.FromLengths(runCodeLengths);
        var lengths = new int[symbolCount];
        int n = 0;
        while (n < symbolCount)
        {
            int code = runCodes.Decode(bits);
            int value = 0, repeat = 1;
            if (code < 32) value = code;
            else if (code == 32)
            {
                if (n == 0) throw new Jbig2DataException("Repeat with no code length before it");
                value = lengths[n - 1];
                repeat = (int)bits.ReadBits(2) + 3;
            }
            else if (code == 33) repeat = (int)bits.ReadBits(3) + 3;
            else repeat = (int)bits.ReadBits(7) + 11;
            if (repeat > symbolCount - n) throw new Jbig2DataException("Symbol ID code lengths overrun");
            lengths.AsSpan(n, repeat).Fill(value);
            n += repeat;
        }
        bits.Align();
        return lengths;
    }

    private void HalftoneSegment(Jbig2Segment s)
    {
        var info = ReadRegionInfo(s.Data);
        // A halftone region refers to one pattern dictionary (7.4.5.2, step 2). Without it there is nothing to draw.
        Jbig2Bitmap[]? patterns = null;
        foreach (uint number in s.Referred)
            if (_patterns.TryGetValue(number, out var found)) patterns = found;
        if (patterns is null) return;
        var bitmap = HalftoneRegion.Decode(s, 17, info.Width, info.Height, patterns, _budget.Left);
        if (s.Type == 20) Keep(s.Number, bitmap, info);
        else DrawOnPage(bitmap, info.X, info.Y, info.Op);
    }

    private void DrawOnPage(Jbig2Bitmap bitmap, int x, int y, CombinationOperator op)
    {
        if (Page is null) return;
        // A page of unknown height grows with what is drawn on it.
        if (_heightUnknown) GrowPage((long)y + bitmap.Height);
        Page.Compose(bitmap, x, y, op);
    }
}
