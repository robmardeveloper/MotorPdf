using System.Buffers.Binary;
using System.Text;

namespace MotorPdf.Codecs.Tests;

/// <summary>Big-endian byte writer for building font programs inside the tests.</summary>
internal sealed class Bytes
{
    private readonly List<byte> _b = [];
    public int Length => _b.Count;
    public Bytes U8(int v) { _b.Add((byte)v); return this; }
    public Bytes U16(int v) { _b.Add((byte)(v >> 8)); _b.Add((byte)v); return this; }
    public Bytes I16(int v) => U16((ushort)(short)v);
    public Bytes U32(long v) { U16((int)(v >> 16) & 0xFFFF); return U16((int)v & 0xFFFF); }
    public Bytes Raw(byte[] data) { _b.AddRange(data); return this; }
    public Bytes Tag(string t) => Raw(Encoding.ASCII.GetBytes(t));
    public Bytes Pad4() { while (_b.Count % 4 != 0) _b.Add(0); return this; }
    public byte[] ToArray() => _b.ToArray();
}

/// <summary>
/// A small TrueType font: unitsPerEm 2000, glyphs given as raw glyf entries.
/// </summary>
internal static class TrueTypeBuilder
{
    public const int UnitsPerEm = 2000;

    /// <summary>A simple glyph from contours of (x, y, onCurve) points, coordinates as 16-bit deltas.</summary>
    public static byte[] SimpleGlyph(params (int X, int Y, bool On)[][] contours)
    {
        var points = contours.SelectMany(c => c).ToArray();
        var g = new Bytes().I16(contours.Length)
            .I16(points.Min(p => p.X)).I16(points.Min(p => p.Y)).I16(points.Max(p => p.X)).I16(points.Max(p => p.Y));
        int end = -1;
        foreach (var c in contours) g.U16(end += c.Length);
        g.U16(0); // no instructions
        foreach (var p in points) g.U8(p.On ? 1 : 0);
        int last = 0;
        foreach (var p in points) { g.I16(p.X - last); last = p.X; }
        last = 0;
        foreach (var p in points) { g.I16(p.Y - last); last = p.Y; }
        return g.ToArray();
    }

    /// <summary>A composite glyph. Each part: glyph, dx, dy, optional uniform scale.</summary>
    public static byte[] CompositeGlyph(params (int Glyph, int Dx, int Dy, double? Scale)[] parts)
    {
        var g = new Bytes().I16(-1).I16(0).I16(0).I16(0).I16(0);
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            int flags = 0x1 | 0x2; // words, xy offsets
            if (p.Scale is not null) flags |= 0x8;
            if (i < parts.Length - 1) flags |= 0x20;
            g.U16(flags).U16(p.Glyph).I16(p.Dx).I16(p.Dy);
            if (p.Scale is { } s) g.I16((int)Math.Round(s * 16384));
        }
        return g.ToArray();
    }

    /// <summary>
    /// Builds the font. <paramref name="advances"/> gives one advance per glyph, and each glyph's left side bearing
    /// is its xMin, as in a well made font.
    /// </summary>
    public static byte[] Build(byte[][] glyphs, int[] advances, byte[] cmap, params (string Tag, byte[] Data)[] extraTables) =>
        Build(glyphs, advances, [.. glyphs.Select(g => g.Length >= 10 ? (int)BinaryPrimitives.ReadInt16BigEndian(g.AsSpan(2)) : 0)],
            advances.Length, cmap, extraTables);

    /// <summary>
    /// Builds the font with the given left side bearings. The first <paramref name="numberOfHMetrics"/> glyphs get a
    /// long metric (advance and bearing), the rest only a bearing. Bearings fewer than glyphs leave hmtx short.
    /// </summary>
    public static byte[] Build(byte[][] glyphs, int[] advances, int[] bearings, int numberOfHMetrics, byte[] cmap,
        params (string Tag, byte[] Data)[] extraTables)
    {
        var glyf = new Bytes();
        var loca = new Bytes();
        foreach (var g in glyphs)
        {
            loca.U32(glyf.Length);
            glyf.Raw(g).Pad4();
        }
        loca.U32(glyf.Length);

        var head = new Bytes().U32(0x00010000).U32(0).U32(0).U32(0x5F0F3CF5).U16(0).U16(UnitsPerEm)
            .U32(0).U32(0).U32(0).U32(0) // created, modified
            .I16(0).I16(0).I16(0).I16(0).U16(0).U16(8).I16(2)
            .I16(1)  // indexToLocFormat: long
            .I16(0);
        var maxp = new Bytes().U32(0x00005000).U16(glyphs.Length);
        var hhea = new Bytes().U32(0x00010000);
        for (int i = 0; i < 15; i++) hhea.U16(0);
        hhea.U16(numberOfHMetrics); // offset 34
        var hmtx = new Bytes();
        for (int i = 0; i < numberOfHMetrics; i++) hmtx.U16(advances[i]).I16(i < bearings.Length ? bearings[i] : 0);
        for (int i = numberOfHMetrics; i < bearings.Length; i++) hmtx.I16(bearings[i]);

        var tables = new (string Tag, byte[] Data)[]
        {
            ("cmap", cmap), ("glyf", glyf.ToArray()), ("head", head.ToArray()), ("hhea", hhea.ToArray()),
            ("hmtx", hmtx.ToArray()), ("loca", loca.ToArray()), ("maxp", maxp.ToArray()),
        };
        tables = [.. tables, .. extraTables];
        var font = new Bytes().U32(0x00010000).U16(tables.Length).U16(0).U16(0).U16(0);
        int offset = 12 + tables.Length * 16;
        foreach (var (tag, data) in tables)
        {
            font.Tag(tag).U32(0).U32(offset).U32(data.Length);
            offset += (data.Length + 3) & ~3;
        }
        foreach (var (_, data) in tables) font.Raw(data).Pad4();
        return font.ToArray();
    }

    /// <summary>
    /// cmap with (3,1) format 4 [first..last] to glyphs 1.., (1,0) format 0 with byte 'A' to glyph 1,
    /// and (3,10) format 12 with one code to one glyph.
    /// </summary>
    public static byte[] Cmap(int first, int last, int bigCode, int bigGlyph)
    {
        var f4 = new Bytes().U16(4).U16(0).U16(0).U16(4).U16(4).U16(1).U16(0)
            .U16(last).U16(0xFFFF)          // end codes
            .U16(0)                         // reserved pad
            .U16(first).U16(0xFFFF)         // start codes
            .I16(1 - first).I16(1)          // deltas
            .U16(0).U16(0);                 // range offsets
        var f4b = f4.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(f4b.AsSpan(2), (ushort)f4b.Length);

        var f0 = new Bytes().U16(0).U16(262).U16(0);
        for (int i = 0; i < 256; i++) f0.U8(i == 'A' ? 1 : 0);

        var f12 = new Bytes().U16(12).U16(0).U32(28).U32(0).U32(1).U32(bigCode).U32(bigCode).U32(bigGlyph);

        var subtables = new (int P, int E, byte[] D)[] { (1, 0, f0.ToArray()), (3, 1, f4b), (3, 10, f12.ToArray()) };
        var cmap = new Bytes().U16(0).U16(subtables.Length);
        int offset = 4 + subtables.Length * 8;
        foreach (var (p, e, d) in subtables) { cmap.U16(p).U16(e).U32(offset); offset += d.Length; }
        foreach (var (_, _, d) in subtables) cmap.Raw(d);
        return cmap.ToArray();
    }
}

/// <summary>A small bare CFF font (name-keyed) with local and global subroutines.</summary>
internal static class CffBuilder
{
    /// <summary>Encodes charstring numbers and operators. Strings are operator names, numbers are operands.</summary>
    public static byte[] Cs(params object[] items)
    {
        var b = new Bytes();
        foreach (var item in items)
        {
            switch (item)
            {
                case byte raw: b.U8(raw); break; // a raw byte, such as a hintmask
                case int v when v is >= -107 and <= 107: b.U8(v + 139); break;
                case int v: b.U8(28).I16(v); break;
                case double d: b.U8(255).U32((long)Math.Round(d * 65536)); break;
                case string op: b.Raw(Operators[op]); break;
            }
        }
        return b.ToArray();
    }

    private static readonly Dictionary<string, byte[]> Operators = new()
    {
        ["hstem"] = [1], ["vstem"] = [3], ["vmoveto"] = [4], ["rlineto"] = [5], ["hlineto"] = [6], ["vlineto"] = [7],
        ["rrcurveto"] = [8], ["callsubr"] = [10], ["return"] = [11], ["endchar"] = [14], ["hstemhm"] = [18],
        ["hintmask"] = [19], ["rmoveto"] = [21], ["hmoveto"] = [22], ["vstemhm"] = [23], ["rcurveline"] = [24],
        ["rlinecurve"] = [25], ["vvcurveto"] = [26], ["hhcurveto"] = [27], ["callgsubr"] = [29],
        ["vhcurveto"] = [30], ["hvcurveto"] = [31],
        ["flex"] = [12, 35], ["hflex"] = [12, 34], ["hflex1"] = [12, 36], ["flex1"] = [12, 37],
        ["add"] = [12, 10], ["mul"] = [12, 24], ["exch"] = [12, 28], ["dup"] = [12, 27], ["put"] = [12, 20], ["get"] = [12, 21],
    };

    public static byte[] Index(IReadOnlyList<byte[]> items)
    {
        var b = new Bytes().U16(items.Count);
        if (items.Count == 0) return b.ToArray();
        b.U8(4);
        int offset = 1;
        b.U32(offset);
        foreach (var item in items) b.U32(offset += item.Length);
        foreach (var item in items) b.Raw(item);
        return b.ToArray();
    }

    private static Bytes DictInt(Bytes b, int v) => b.U8(29).U32(v); // always 5 bytes, so sizes are known up front

    public static byte[] Build(byte[][] charStrings, byte[][] localSubrs, byte[][] globalSubrs,
        int defaultWidth = 500, int nominalWidth = 600)
    {
        byte[] header = [1, 0, 4, 4];
        byte[] names = Index([Encoding.ASCII.GetBytes("Test")]);
        byte[] strings = Index([]);
        byte[] gsubrs = Index(globalSubrs);
        byte[] charStringsIndex = Index(charStrings);
        byte[] subrs = Index(localSubrs);

        // Private DICT: defaultWidthX, nominalWidthX, Subrs (offset from the start of the Private DICT).
        const int privateSize = 3 * 6;
        var priv = new Bytes();
        DictInt(priv, defaultWidth).U8(20);
        DictInt(priv, nominalWidth).U8(21);
        DictInt(priv, privateSize).U8(19);

        // Top DICT: CharStrings (17) and Private (18). Its size is fixed (3 * 5 + 2 operators).
        const int topSize = 5 + 1 + 5 + 5 + 1;
        int topIndexSize = Index([new byte[topSize]]).Length;
        int charStringsAt = header.Length + names.Length + topIndexSize + strings.Length + gsubrs.Length;
        int privateAt = charStringsAt + charStringsIndex.Length;
        var top = new Bytes();
        DictInt(top, charStringsAt).U8(17);
        DictInt(top, privateSize);
        DictInt(top, privateAt).U8(18);

        return new Bytes().Raw(header).Raw(names).Raw(Index([top.ToArray()])).Raw(strings).Raw(gsubrs)
            .Raw(charStringsIndex).Raw(priv.ToArray()).Raw(subrs).ToArray();
    }

    /// <summary>
    /// A CID-keyed CFF (ROS Adobe-Identity-0): <paramref name="cids"/> gives the CID of each glyph after .notdef
    /// (charset format 0), <paramref name="fdOfGlyph"/> the font DICT of every glyph (FDSelect format 0), and
    /// <paramref name="defaultWidths"/> one font DICT per entry, each with its own Private DICT and default width.
    /// </summary>
    public static byte[] BuildCid(byte[][] charStrings, int[] cids, byte[] fdOfGlyph, int[] defaultWidths, int nominalWidth = 0)
    {
        byte[] header = [1, 0, 4, 4];
        byte[] names = Index([Encoding.ASCII.GetBytes("TestCid")]);
        byte[] strings = Index([Encoding.ASCII.GetBytes("Adobe"), Encoding.ASCII.GetBytes("Identity")]); // SIDs 391, 392
        byte[] gsubrs = Index([]);

        var charset = new Bytes().U8(0);
        foreach (int cid in cids) charset.U16(cid);
        var fdSelect = new Bytes().U8(0);
        foreach (byte fd in fdOfGlyph) fdSelect.U8(fd);
        byte[] charStringsIndex = Index(charStrings);

        // Top DICT: ROS, charset, FDSelect, FDArray, CharStrings, all with 5 byte operands.
        const int topSize = 17 + 6 + 7 + 7 + 6;
        int topIndexSize = Index([new byte[topSize]]).Length;
        int charsetAt = header.Length + names.Length + topIndexSize + strings.Length + gsubrs.Length;
        int fdSelectAt = charsetAt + charset.Length;
        int charStringsAt = fdSelectAt + fdSelect.Length;
        int fdArrayAt = charStringsAt + charStringsIndex.Length;

        const int fontDictSize = 11, privateSize = 12;
        int fdArraySize = Index([.. defaultWidths.Select(_ => new byte[fontDictSize])]).Length;
        int privatesAt = fdArrayAt + fdArraySize;
        var fontDicts = new List<byte[]>();
        var privates = new Bytes();
        for (int i = 0; i < defaultWidths.Length; i++)
        {
            var fd = new Bytes();
            DictInt(fd, privateSize);
            DictInt(fd, privatesAt + i * privateSize).U8(18);
            fontDicts.Add(fd.ToArray());
            DictInt(privates, defaultWidths[i]).U8(20);
            DictInt(privates, nominalWidth).U8(21);
        }

        var top = new Bytes();
        DictInt(top, 391);
        DictInt(top, 392);
        DictInt(top, 0).U8(12).U8(30);
        DictInt(top, charsetAt).U8(15);
        DictInt(top, fdSelectAt).U8(12).U8(37);
        DictInt(top, fdArrayAt).U8(12).U8(36);
        DictInt(top, charStringsAt).U8(17);

        return new Bytes().Raw(header).Raw(names).Raw(Index([top.ToArray()])).Raw(strings).Raw(gsubrs)
            .Raw(charset.ToArray()).Raw(fdSelect.ToArray()).Raw(charStringsIndex).Raw(Index(fontDicts))
            .Raw(privates.ToArray()).ToArray();
    }
}
