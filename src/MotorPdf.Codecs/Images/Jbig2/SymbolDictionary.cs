using System.Buffers.Binary;
using MotorPdf.Codecs.Images.Arithmetic;

namespace MotorPdf.Codecs.Images.Jbig2;

/// <summary>The symbols a dictionary exports, and the contexts it keeps for the next dictionary (E.3.8).</summary>
internal sealed class SymbolDictionaryResult(List<Jbig2Bitmap> exports, MqContexts? genericContexts, MqContexts? refinementContexts)
{
    public List<Jbig2Bitmap> Exports { get; } = exports;
    public MqContexts? GenericContexts { get; } = genericContexts;
    public MqContexts? RefinementContexts { get; } = refinementContexts;
}

/// <summary>
/// Counts what one stream keeps and does, so that many small pieces cannot add up to more than one big image may take.
/// Kept: the input the stream was read from, the page, the symbols, the patterns and the intermediate regions waiting
/// for a refinement, in memory, and the last three in pixels too.
/// Done: the area of every region decoded, so a few bytes cannot ask for minutes of decoding.
/// Broken data can declare millions of symbols or regions, and each one costs memory and time.
/// A bitmap that lives only while one region is decoded is checked against <see cref="Left"/>, what the kept ones leave.
/// </summary>
/// <param name="held">Bytes alive before the decoding starts: the input and its copies.</param>
internal sealed class Jbig2Budget(DecodeLimits limits, long held = 0)
{
    private long _bytes = held;
    private long _pixels;
    private long _work;

    /// <summary>The limits with <see cref="DecodeLimits.MaxDecodedStreamBytes"/> lowered by what is kept now.</summary>
    public DecodeLimits Left => Less(limits, _bytes);

    /// <summary><paramref name="limits"/> with <paramref name="bytes"/> less of memory, for a buffer alive meanwhile.</summary>
    public static DecodeLimits Less(DecodeLimits limits, long bytes) =>
        limits with { MaxDecodedStreamBytes = limits.MaxDecodedStreamBytes - bytes };

    /// <summary>Counts memory kept that is not a symbol: the page, which also grows with each stripe.</summary>
    public void Hold(long bytes)
    {
        _bytes += bytes;
        if (_bytes > limits.MaxDecodedStreamBytes) throw new PdfLimitException("JBIG2 page and kept bitmaps take more memory than the limit");
    }

    public void Add(Jbig2Bitmap bitmap)
    {
        // The bitmap and the object around it.
        _bytes += bitmap.Data.Length + 64;
        if (_bytes > limits.MaxDecodedStreamBytes) throw new PdfLimitException("JBIG2 symbols, patterns and regions take more memory than the limit");
        // Each one at least one pixel, so that empty symbols count too.
        _pixels += (long)bitmap.Width * bitmap.Height + 1;
        if (_pixels > limits.MaxImagePixels) throw new PdfLimitException("JBIG2 symbols, patterns and regions have more pixels than the limit");
    }

    /// <summary>Gives back what <see cref="Add"/> counted, when an intermediate region is used or replaced.</summary>
    public void Remove(Jbig2Bitmap bitmap)
    {
        _bytes -= bitmap.Data.Length + 64;
        _pixels -= (long)bitmap.Width * bitmap.Height + 1;
    }

    /// <summary>
    /// Counts a region of <paramref name="width"/> x <paramref name="height"/> about to be decoded. All the regions of a
    /// stream together may cover four times the largest image, the same margin text and halftone regions have inside.
    /// </summary>
    public void Work(long width, long height)
    {
        _work += width * height;
        if (_work > 4 * limits.MaxImagePixels) throw new PdfLimitException("JBIG2 regions cover too many pixels in total");
    }
}

/// <summary>The symbol dictionary segment (T.88, 7.4.2) and its decoding procedure (6.5).</summary>
internal static class SymbolDictionary
{
    /// <param name="inputs">The symbols exported by the dictionaries this one refers to, in order (SDINSYMS).</param>
    /// <param name="tables">The tables segments this one refers to, in order.</param>
    /// <param name="previous">The last dictionary referred to, whose contexts may be used again.</param>
    public static SymbolDictionaryResult Decode(Jbig2Segment s, List<Jbig2Bitmap> inputs, List<HuffmanTable> tables,
        SymbolDictionaryResult? previous, Jbig2Budget budget, DecodeLimits limits)
    {
        var cancellation = limits.Cancellation;
        var d = s.Data;
        var (huffman, refAgg, contextUsed, contextRetained, template, refinementTemplate, at, refinementAt, exportCount, newCount, pos)
            = ReadHeader(d);
        int flags = BinaryPrimitives.ReadUInt16BigEndian(d);
        int dhSelection = (flags >> 2) & 3;
        int dwSelection = (flags >> 4) & 3;
        int bmSizeSelection = (flags >> 6) & 1;
        int aggInstSelection = (flags >> 7) & 1;

        var c = new Jbig2Coding();
        HuffmanTable? dh = null, dw = null, bmSize = null, aggInst = null;
        if (huffman)
        {
            // 7.4.2.1.6: the user tables come from the tables segments in this order.
            int user = 0;
            HuffmanTable User() => user < tables.Count ? tables[user++] : throw new Jbig2DataException("Missing tables segment");
            dh = dhSelection switch { 0 => HuffmanTable.Standard(4), 1 => HuffmanTable.Standard(5), 3 => User(), _ => throw Wrong() };
            dw = dwSelection switch { 0 => HuffmanTable.Standard(2), 1 => HuffmanTable.Standard(3), 3 => User(), _ => throw Wrong() };
            bmSize = bmSizeSelection == 0 ? HuffmanTable.Standard(1) : User();
            aggInst = aggInstSelection == 0 ? HuffmanTable.Standard(1) : User();
            c.Bits = new Jbig2BitReader(s.Source, s.Start + pos, d.Length - pos);
            // Table 17: the tables of the aggregate text regions.
            c.Fs = HuffmanTable.Standard(6);
            c.Ds = HuffmanTable.Standard(8);
            c.Dt = HuffmanTable.Standard(11);
            c.Rdw = c.Rdh = c.Rdx = c.Rdy = HuffmanTable.Standard(15);
            c.Rsize = HuffmanTable.Standard(1);
        }
        else
        {
            c.Mq = new MqDecoder();
            c.Mq.Start(s.Source, s.Start + pos, d.Length - pos);
        }

        // E.3.8: the contexts of the last dictionary referred to, or fresh ones.
        bool reuse = contextUsed && previous?.GenericContexts is not null;
        var gb = reuse ? previous!.GenericContexts!.Clone() : new MqContexts(GenericRegion.ContextCount);
        if (refAgg)
            c.Gr = reuse && previous!.RefinementContexts is { } gr ? gr.Clone() : new MqContexts(RefinementRegion.ContextCount);

        // 6.5.8.2.3: the symbol codes do not change while this dictionary is decoded.
        long total = inputs.Count + newCount;
        int codeLength = SymbolIdDecoder.CodeLength(total);
        if (refAgg)
        {
            if (huffman) c.IdBits = Math.Max(codeLength, 1);
            else c.Iaid = new SymbolIdDecoder(codeLength);
            if (c.IdBits > SymbolIdDecoder.MaxCodeLength) throw new Jbig2DataException("Too many symbols");
        }

        // SDINSYMS followed by the new symbols as they are decoded.
        var symbols = new List<Jbig2Bitmap>(inputs);
        var widths = new List<int>();
        long height = 0;
        long classes = 0;
        while (symbols.Count - inputs.Count < newCount)
        {
            cancellation.ThrowIfCancellationRequested();
            // Each height class has at least one symbol: more classes than symbols means the data is broken.
            if (++classes > newCount) throw new Jbig2DataException("Height classes with no symbols");
            height += c.Value(c.Iadh, dh);
            if (height is < 0 or > int.MaxValue) throw new Jbig2DataException("Height class of wrong height");
            long width = 0, totalWidth = 0;
            int firstInClass = symbols.Count;
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!c.TryValue(c.Iadw, dw, out int deltaWidth)) break;
                if (symbols.Count - inputs.Count >= newCount) throw new Jbig2DataException("More symbols than the dictionary declares");
                width += deltaWidth;
                totalWidth += width;
                if (width is < 0 or > int.MaxValue || totalWidth > int.MaxValue)
                    throw new Jbig2DataException("Symbol of wrong width");
                if (huffman && !refAgg)
                {
                    widths.Add((int)width);
                    symbols.Add(null!);
                    continue;
                }
                Jbig2Bitmap.CheckSize(width, height, budget.Left);
                var bitmap = refAgg
                    ? DecodeAggregate(c, symbols, (int)width, (int)height, refinementTemplate, refinementAt, aggInst, limits)
                    : GenericRegion.DecodeArithmetic(c.Mq!, gb, (int)width, (int)height, template, false, at, null, cancellation);
                budget.Add(bitmap);
                symbols.Add(bitmap);
            }

            if (huffman && !refAgg) CollectiveBitmap(c.Bits!, bmSize!, symbols, widths, firstInClass, inputs.Count,
                (int)totalWidth, (int)height, budget, limits);
        }

        var exports = Exports(c, symbols, exportCount, cancellation);
        return new SymbolDictionaryResult(exports, contextRetained ? gb : null, contextRetained && refAgg ? c.Gr : null);
    }

    /// <summary>The flags, the AT pixels and the symbol counts at the start of the segment (7.4.2.1).</summary>
    private readonly record struct Header(bool Huffman, bool RefAgg, bool ContextUsed, bool ContextRetained, int Template,
        int RefinementTemplate, sbyte[] At, sbyte[] RefinementAt, long ExportCount, long NewCount, int DataStart);

    private static Header ReadHeader(ReadOnlySpan<byte> d)
    {
        if (d.Length < 2) throw new Jbig2DataException("Symbol dictionary segment is too short");
        int flags = BinaryPrimitives.ReadUInt16BigEndian(d);
        bool huffman = (flags & 1) != 0;
        bool refAgg = (flags & 2) != 0;
        bool contextUsed = (flags & 0x100) != 0;
        bool contextRetained = (flags & 0x200) != 0;
        int template = (flags >> 10) & 3;
        int refinementTemplate = (flags >> 12) & 1;
        int pos = 2;

        var at = new sbyte[8];
        if (!huffman)
        {
            int count = template == 0 ? 8 : 2;
            if (d.Length < pos + count) throw new Jbig2DataException("Symbol dictionary AT flags are cut short");
            for (int i = 0; i < count; i++) at[i] = (sbyte)d[pos + i];
            pos += count;
        }
        sbyte[] refinementAt = [-1, -1, -1, -1];
        if (refAgg && refinementTemplate == 0)
        {
            if (d.Length < pos + 4) throw new Jbig2DataException("Symbol dictionary refinement AT flags are cut short");
            for (int i = 0; i < 4; i++) refinementAt[i] = (sbyte)d[pos + i];
            pos += 4;
        }
        if (d.Length < pos + 8) throw new Jbig2DataException("Symbol dictionary segment is too short");
        long exportCount = BinaryPrimitives.ReadUInt32BigEndian(d[pos..]);
        long newCount = BinaryPrimitives.ReadUInt32BigEndian(d[(pos + 4)..]);
        return new Header(huffman, refAgg, contextUsed, contextRetained, template, refinementTemplate, at, refinementAt,
            exportCount, newCount, pos + 8);
    }

    private static Jbig2DataException Wrong() => new("Symbol dictionary with a reserved table selection");

    /// <summary>6.5.8.2: a symbol made of other symbols, refined or put together.</summary>
    private static Jbig2Bitmap DecodeAggregate(Jbig2Coding c, List<Jbig2Bitmap> symbols, int width, int height,
        int refinementTemplate, sbyte[] refinementAt, HuffmanTable? aggInst, DecodeLimits limits)
    {
        int instances = c.Value(c.Iaai, aggInst);
        if (instances > 1)
        {
            var p = new TextRegionParameters
            {
                Width = width,
                Height = height,
                Instances = instances,
                Symbols = symbols,
                Refine = true,
                ReferenceCorner = 1,
                Operator = CombinationOperator.Or,
                RefinementTemplate = refinementTemplate,
                RefinementAt = refinementAt,
            };
            return TextRegion.Decode(p, c, limits);
        }
        if (instances != 1) throw new Jbig2DataException("Aggregate symbol with no instances");

        // 6.5.8.2.2: one symbol refined, with only the values that are not known decoded.
        int id = c.SymbolId();
        if ((uint)id >= (uint)symbols.Count || symbols[id] is not { } reference)
            throw new Jbig2DataException("Symbol ID out of range");
        int rdx = c.Value(c.Iardx, c.Rdx);
        int rdy = c.Value(c.Iardy, c.Rdy);
        long size = 0;
        if (c.Huffman)
        {
            size = c.Rsize!.Decode(c.Bits!);
            c.Bits!.Align();
        }
        return c.Refine(width, height, refinementTemplate, refinementAt, reference, rdx, rdy, size, limits.Cancellation);
    }

    /// <summary>6.5.9: the symbols of a height class side by side in one bitmap, MMR-coded or stored as they are.</summary>
    private static void CollectiveBitmap(Jbig2BitReader bits, HuffmanTable bmSize, List<Jbig2Bitmap> symbols, List<int> widths,
        int first, int inputCount, int totalWidth, int height, Jbig2Budget budget, DecodeLimits limits)
    {
        int size = bmSize.Decode(bits);
        bits.Align();
        if (size < 0) throw new Jbig2DataException("Collective bitmap of negative size");
        Jbig2Bitmap.CheckSize(totalWidth, height, budget.Left);
        int start = bits.BytePosition;
        Jbig2Bitmap collective;
        if (size == 0)
        {
            collective = new Jbig2Bitmap(totalWidth, height);
            if (collective.Data.Length > bits.End - start) throw new Jbig2DataException("Collective bitmap is cut short");
            bits.Source.AsSpan(start, collective.Data.Length).CopyTo(collective.Data);
            bits.SkipBytes(collective.Data.Length);
        }
        else
        {
            int length = Math.Min(size, bits.End - start);
            collective = GenericRegion.DecodeMmr(bits.Source.AsSpan(start, length), totalWidth, height, limits.Cancellation, out _);
            bits.SkipBytes(size);
        }

        int x = 0;
        for (int i = first; i < symbols.Count; i++)
        {
            int w = widths[i - inputCount];
            var symbol = collective.Crop(x, 0, w, height);
            budget.Add(symbol);
            symbols[i] = symbol;
            x += w;
        }
    }

    /// <summary>6.5.10: runs of symbols that are exported or not, starting with the ones that are not.</summary>
    private static List<Jbig2Bitmap> Exports(Jbig2Coding c, List<Jbig2Bitmap> symbols, long exportCount, CancellationToken cancellation)
    {
        var exports = new List<Jbig2Bitmap>((int)Math.Min(exportCount, symbols.Count));
        var table = c.Huffman ? HuffmanTable.Standard(1) : null;
        int index = 0;
        bool exported = false;
        // Each symbol starts at most two runs: one empty and one not.
        for (int runs = 0; index < symbols.Count; runs++, exported = !exported)
        {
            cancellation.ThrowIfCancellationRequested();
            if (runs > 2 * symbols.Count + 1) throw new Jbig2DataException("Export flags never end");
            int run = c.Value(c.Iaex, table);
            if (run < 0 || run > symbols.Count - index) throw new Jbig2DataException("Export run out of range");
            if (exported) exports.AddRange(symbols.GetRange(index, run));
            index += run;
        }
        return exports;
    }
}
