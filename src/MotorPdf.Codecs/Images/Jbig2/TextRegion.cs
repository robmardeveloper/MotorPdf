using MotorPdf.Codecs.Images.Arithmetic;

namespace MotorPdf.Codecs.Images.Jbig2;

/// <summary>
/// Where the values of a text region, or of a symbol dictionary, come from: the arithmetic decoder and the integer
/// procedures of annex A, or the bit reader and the Huffman tables of annex B. A symbol dictionary shares its own
/// with the text regions that build its aggregate symbols (6.5.8.2).
/// </summary>
internal sealed class Jbig2Coding
{
    // Arithmetic coding.
    public MqDecoder? Mq;
    public readonly IntegerDecoder Iaai = new(), Iadh = new(), Iads = new(), Iadt = new(), Iadw = new(), Iaex = new(),
        Iafs = new(), Iait = new(), Iardh = new(), Iardw = new(), Iardx = new(), Iardy = new(), Iari = new();
    public SymbolIdDecoder? Iaid;

    // Huffman coding.
    public Jbig2BitReader? Bits;
    public HuffmanTable? Fs, Ds, Dt, Rdw, Rdh, Rdx, Rdy, Rsize;

    /// <summary>The symbol ID codes, or null for fixed codes of <see cref="IdBits"/> bits.</summary>
    public HuffmanTable? SymbolIds;
    public int IdBits;

    /// <summary>The contexts of refinement, shared by every refined symbol of the segment.</summary>
    public MqContexts Gr = new(RefinementRegion.ContextCount);

    public bool Huffman => Bits is not null;

    public int Value(IntegerDecoder ia, HuffmanTable? table) =>
        Bits is { } bits ? table!.Decode(bits) : ia.Decode(Mq!);

    public bool TryValue(IntegerDecoder ia, HuffmanTable? table, out int value) =>
        Bits is { } bits ? table!.TryDecode(bits, out value) : ia.TryDecode(Mq!, out value);

    public int SymbolId()
    {
        if (Bits is not { } bits) return Iaid!.Decode(Mq!);
        if (SymbolIds is { } codes) return codes.Decode(bits);
        return (int)bits.ReadBits(IdBits);
    }

    /// <summary>
    /// Refines <paramref name="reference"/> into a bitmap of the given size (6.3). With Huffman coding the
    /// refinement is arithmetic-coded in <paramref name="size"/> bytes that start on a byte boundary.
    /// </summary>
    public Jbig2Bitmap Refine(int width, int height, int template, ReadOnlySpan<sbyte> at, Jbig2Bitmap reference,
        int dx, int dy, long size, CancellationToken cancellation)
    {
        if (Bits is not { } bits)
            return RefinementRegion.Decode(Mq!, Gr, width, height, template, reference, dx, dy, false, at, cancellation);
        bits.Align();
        int start = bits.BytePosition;
        var mq = new MqDecoder();
        mq.Start(bits.Source, start, (int)Math.Min(size, bits.End - start));
        var bitmap = RefinementRegion.Decode(mq, Gr, width, height, template, reference, dx, dy, false, at, cancellation);
        bits.SkipBytes(size);
        return bitmap;
    }
}

/// <summary>The parameters of the text region decoding procedure (table 9).</summary>
internal sealed class TextRegionParameters
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required long Instances { get; init; }
    public required IReadOnlyList<Jbig2Bitmap> Symbols { get; init; }
    public bool Refine { get; init; }
    public int LogStrips { get; init; }

    /// <summary>0 bottom left, 1 top left, 2 bottom right, 3 top right.</summary>
    public int ReferenceCorner { get; init; } = 1;
    public bool Transposed { get; init; }
    public CombinationOperator Operator { get; init; }
    public int DefaultPixel { get; init; }
    public int DsOffset { get; init; }
    public int RefinementTemplate { get; init; }
    public sbyte[] RefinementAt { get; init; } = [-1, -1, -1, -1];
}

/// <summary>The text region decoding procedure (T.88, 6.4): symbol instances placed strip by strip.</summary>
internal static class TextRegion
{
    public static Jbig2Bitmap Decode(TextRegionParameters p, Jbig2Coding c, DecodeLimits limits)
    {
        var cancellation = limits.Cancellation;
        var region = new Jbig2Bitmap(p.Width, p.Height);
        if (p.DefaultPixel != 0) region.Fill(1);
        // A refined instance lives together with the region.
        limits = Jbig2Budget.Less(limits, region.Data.Length);
        int strips = 1 << p.LogStrips;
        bool right = (p.ReferenceCorner & 2) != 0;
        bool bottom = (p.ReferenceCorner & 1) == 0;

        long stripT = -(long)c.Value(c.Iadt, c.Dt) * strips;
        long firstS = 0;
        long instances = 0;
        // The pixels drawn so far, each instance at least one. Real text draws about the area of its region, so four
        // times the largest image is far more than any page needs, and stops a count of instances made up by broken data.
        long work = 0;
        while (instances < p.Instances)
        {
            stripT += (long)c.Value(c.Iadt, c.Dt) * strips;
            long curS = 0;
            for (bool first = true; ; first = false)
            {
                cancellation.ThrowIfCancellationRequested();
                if (first)
                {
                    firstS += c.Value(c.Iafs, c.Fs);
                    curS = firstS;
                }
                else
                {
                    if (!c.TryValue(c.Iads, c.Ds, out int ds)) break;
                    curS += ds + p.DsOffset;
                }

                long curT = strips == 1 ? 0 : c.Huffman ? c.Bits!.ReadBits(p.LogStrips) : c.Iait.Decode(c.Mq!);
                long t = stripT + curT;
                int id = c.SymbolId();
                if ((uint)id >= (uint)p.Symbols.Count) throw new Jbig2DataException("Symbol ID out of range");
                var bitmap = p.Symbols[id];
                bool refine = p.Refine && (c.Huffman ? c.Bits!.ReadBit() : c.Iari.Decode(c.Mq!)) != 0;
                if (refine) bitmap = RefineInstance(p, c, bitmap, limits);

                int w = bitmap.Width, h = bitmap.Height;
                work += (long)w * h + 1;
                if (work > 4 * limits.MaxImagePixels) throw new PdfLimitException("JBIG2 text region draws too many symbols");
                if (!p.Transposed && right) curS += w - 1;
                else if (p.Transposed && bottom) curS += h - 1;
                long s = curS;

                // The reference corner of the instance goes to (S, T), or to (T, S) when transposed.
                long x = p.Transposed ? t : s;
                long y = p.Transposed ? s : t;
                if (right) x -= w - 1;
                if (bottom) y -= h - 1;
                if (x > int.MinValue && x < int.MaxValue && y > int.MinValue && y < int.MaxValue)
                    region.Compose(bitmap, (int)x, (int)y, p.Operator);

                if (!p.Transposed && !right) curS += w - 1;
                else if (p.Transposed && !bottom) curS += h - 1;
                instances++;
            }
        }
        return region;
    }

    private static Jbig2Bitmap RefineInstance(TextRegionParameters p, Jbig2Coding c, Jbig2Bitmap original, DecodeLimits limits)
    {
        // 6.4.11, table 12.
        int rdw = c.Value(c.Iardw, c.Rdw);
        int rdh = c.Value(c.Iardh, c.Rdh);
        int rdx = c.Value(c.Iardx, c.Rdx);
        int rdy = c.Value(c.Iardy, c.Rdy);
        long size = 0;
        if (c.Huffman)
        {
            size = c.Rsize!.Decode(c.Bits!);
            c.Bits!.Align();
        }
        long width = (long)original.Width + rdw, height = (long)original.Height + rdh;
        if (width < 0 || height < 0) throw new Jbig2DataException("Refined symbol of negative size");
        Jbig2Bitmap.CheckSize(width, height, limits);
        long dx = (rdw >> 1) + (long)rdx, dy = (rdh >> 1) + (long)rdy;
        if (dx is < int.MinValue or > int.MaxValue || dy is < int.MinValue or > int.MaxValue)
            throw new Jbig2DataException("Refinement offset out of range");
        return c.Refine((int)width, (int)height, p.RefinementTemplate, p.RefinementAt, original, (int)dx, (int)dy, size,
            limits.Cancellation);
    }
}
