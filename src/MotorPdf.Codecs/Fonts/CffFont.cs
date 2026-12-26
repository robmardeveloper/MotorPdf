namespace MotorPdf.Codecs.Fonts;

/// <summary>
/// Reads a CFF font program (FontFile3 /Type1C and /CIDFontType0C, or the "CFF " table of an OpenType font):
/// the INDEX and DICT structures, the charset, the private dictionaries with their subroutines, and for
/// CID-keyed fonts the FDArray and FDSelect. Outlines come from <see cref="Type2Charstring"/>.
/// </summary>
internal sealed class CffFont
{
    // Top DICT and Private DICT operators. Two-byte operators (12 x) are stored as 1200 + x.
    private const int OpCharset = 15, OpEncoding = 16, OpCharStrings = 17, OpPrivate = 18,
        OpSubrs = 19, OpDefaultWidthX = 20, OpNominalWidthX = 21,
        OpCharstringType = 1206, OpFontMatrix = 1207, OpRos = 1230, OpFdArray = 1236, OpFdSelect = 1237;

    internal sealed record PrivateData(IReadOnlyList<ReadOnlyMemory<byte>> Subrs, double DefaultWidthX, double NominalWidthX);

    private readonly IReadOnlyList<ReadOnlyMemory<byte>> _charStrings;
    private readonly IReadOnlyList<ReadOnlyMemory<byte>> _globalSubrs;
    private readonly PrivateData[] _privates; // one per FD, or a single one for a name-keyed font
    private readonly Matrix[] _fdMatrices;   // per-FD font matrix combined with the top one
    private readonly byte[]? _fdSelect;       // FD index per glyph, null when there is only one
    private readonly int[] _charset;          // SID (name-keyed) or CID (CID-keyed) per glyph
    private readonly DecodeLimits _limits;

    public string? Name { get; }
    public bool IsCidFont { get; }
    public int NumGlyphs => _charStrings.Count;

    /// <summary>The top FontMatrix, usually [0.001 0 0 0.001 0 0].</summary>
    public Matrix FontMatrix { get; }

    /// <summary>The String INDEX: names with SID 391 and up.</summary>
    internal IReadOnlyList<ReadOnlyMemory<byte>> Strings { get; }

    /// <summary>Offset of the built-in encoding (0 standard, 1 expert, other: custom table), for the encodings phase.</summary>
    internal int EncodingOffset { get; }

    private CffFont(FontData d, DecodeLimits limits)
    {
        _limits = limits;
        _data = d;
        if (d.Length < 4) throw new PdfFormatException("CFF data too short.");
        int major = d.U8(0);
        if (major != 1) throw new PdfFormatException($"CFF major version {major} is not supported.");
        int pos = d.U8(2); // header size

        var names = ReadIndex(d, ref pos);
        Name = names.Count > 0 ? System.Text.Encoding.Latin1.GetString(names[0].Span) : null;
        var topDicts = ReadIndex(d, ref pos);
        if (topDicts.Count == 0) throw new PdfFormatException("CFF has no Top DICT.");
        Strings = ReadIndex(d, ref pos);
        _globalSubrs = ReadIndex(d, ref pos);

        var top = ParseDict(topDicts[0]);
        if (top.TryGetValue(OpCharstringType, out var cst) && cst.Length > 0 && cst[0] != 2)
            throw new PdfFormatException("Only Type 2 charstrings are supported in CFF.");

        int charStringsAt = Int(top, OpCharStrings, -1);
        if (charStringsAt <= 0) throw new PdfFormatException("CFF has no CharStrings.");
        _charStrings = ReadIndexAt(d, charStringsAt);
        if (_charStrings.Count == 0) throw new PdfFormatException("CFF has no glyphs.");

        FontMatrix = ReadMatrix(top, new Matrix(0.001, 0, 0, 0.001, 0, 0));
        IsCidFont = top.ContainsKey(OpRos);
        EncodingOffset = Int(top, OpEncoding, 0);
        _charset = ReadCharset(d, Int(top, OpCharset, 0), NumGlyphs, IsCidFont);

        if (IsCidFont && top.ContainsKey(OpFdArray))
        {
            var fds = ReadIndexAt(d, Int(top, OpFdArray, 0));
            if (fds.Count == 0) throw new PdfFormatException("CID CFF has an empty FDArray.");
            _privates = new PrivateData[fds.Count];
            _fdMatrices = new Matrix[fds.Count];
            for (int i = 0; i < fds.Count; i++)
            {
                var fd = ParseDict(fds[i]);
                _privates[i] = ReadPrivate(d, fd);
                // A font DICT may carry its own matrix, applied before the top one.
                _fdMatrices[i] = fd.ContainsKey(OpFontMatrix)
                    ? Matrix.Multiply(ReadMatrix(fd, Matrix.Identity), top.ContainsKey(OpFontMatrix) ? FontMatrix : Matrix.Identity)
                    : FontMatrix;
            }
            _fdSelect = ReadFdSelect(d, Int(top, OpFdSelect, -1), NumGlyphs, fds.Count);
        }
        else
        {
            _privates = [ReadPrivate(d, top)];
            _fdMatrices = [FontMatrix];
        }
    }

    public static CffFont Parse(ReadOnlyMemory<byte> program, DecodeLimits limits) => new(new FontData(program), limits);

    /// <summary>Glyph for a CID. For a name-keyed font the CID is the glyph index itself.</summary>
    public int GlyphIdForCid(int cid)
    {
        if (!IsCidFont) return cid >= 0 && cid < NumGlyphs ? cid : 0;
        if (cid == 0) return 0;
        // Charsets usually list CIDs in order: try the identity first, then search.
        if (cid < _charset.Length && _charset[cid] == cid) return cid;
        return CidToGlyph().TryGetValue(cid, out int g) ? g : 0;
    }

    private Dictionary<int, int>? _cidToGlyph;

    // Built on first use. Two threads may both build it: the result is the same, so the race is harmless.
    private Dictionary<int, int> CidToGlyph()
    {
        if (_cidToGlyph is { } map) return map;
        map = new Dictionary<int, int>(_charset.Length);
        for (int g = 1; g < _charset.Length; g++) map.TryAdd(_charset[g], g); // the lowest glyph wins
        return _cidToGlyph = map;
    }

    /// <summary>Glyph name from the charset (name-keyed fonts only), or null.</summary>
    public string? GlyphName(int glyphId)
    {
        if (IsCidFont || glyphId < 0 || glyphId >= _charset.Length) return null;
        return SidToString(_charset[glyphId]);
    }

    /// <summary>Glyph for a name (name-keyed fonts only), 0 when the font has no such glyph.</summary>
    public int GlyphIdForName(string name)
    {
        if (IsCidFont) return 0;
        _byName ??= BuildNameMap();
        return _byName.TryGetValue(name, out int g) ? g : 0;
    }

    private Dictionary<string, int>? _byName;

    private Dictionary<string, int> BuildNameMap()
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int g = _charset.Length - 1; g >= 0; g--) // the lowest glyph wins for repeated names
            if (SidToString(_charset[g]) is { } n) map[n] = g;
        return map;
    }

    private string? SidToString(int sid)
    {
        if (sid >= 0 && sid < CffStandardStrings.Names.Length) return CffStandardStrings.Names[sid];
        int i = sid - CffStandardStrings.Names.Length;
        return i >= 0 && i < Strings.Count ? System.Text.Encoding.Latin1.GetString(Strings[i].Span) : null;
    }

    /// <summary>
    /// The font's own encoding: glyph per code, 0 when the code has none. Offset 0 is StandardEncoding by name.
    /// Offset 1 is ExpertEncoding, given as SIDs. A CID font has no encoding and gives null.
    /// </summary>
    public int[]? BuiltInEncoding => _builtInEncoding ??= ReadEncoding();

    private int[]? _builtInEncoding;
    private readonly FontData _data;

    private int[]? ReadEncoding()
    {
        if (IsCidFont) return null;
        var codes = new int[256];
        if (EncodingOffset == 0)
        {
            for (int c = 0; c < 256; c++)
                if (Encodings.Standard[c] is { } n) codes[c] = GlyphIdForName(n);
            return codes;
        }
        if (EncodingOffset == 1)
        {
            for (int c = 0; c < 256; c++)
                if (CffStandardStrings.ExpertEncoding[c] is var sid and not 0 && SidToString(sid) is { } n)
                    codes[c] = GlyphIdForName(n);
            return codes;
        }
        try
        {
            var d = _data;
            int at = EncodingOffset;
            int format = d.U8(at);
            int pos = at + 1;
            if ((format & 0x7F) == 0)
            {
                int n = d.U8(pos++);
                for (int g = 1; g <= n; g++)
                {
                    int code = d.U8(pos++);
                    if (g < NumGlyphs) codes[code] = g;
                }
            }
            else if ((format & 0x7F) == 1)
            {
                int ranges = d.U8(pos++);
                int g = 1;
                for (int r = 0; r < ranges; r++)
                {
                    int first = d.U8(pos), left = d.U8(pos + 1);
                    pos += 2;
                    for (int k = 0; k <= left && first + k < 256; k++, g++)
                        if (g < NumGlyphs) codes[first + k] = g;
                }
            }
            if ((format & 0x80) != 0)
            {
                // Supplements: extra codes for glyphs named by SID.
                int count = d.U8(pos++);
                for (int k = 0; k < count; k++, pos += 3)
                {
                    int code = d.U8(pos), sid = d.U16(pos + 1);
                    if (SidToString(sid) is { } name) codes[code] = GlyphIdForName(name);
                }
            }
        }
        catch (PdfFormatException)
        {
            // Keep the codes read so far.
        }
        return codes;
    }

    /// <summary>SID of the glyph name (name-keyed fonts) or CID (CID-keyed fonts).</summary>
    public int CharsetEntry(int glyphId) => glyphId >= 0 && glyphId < _charset.Length ? _charset[glyphId] : 0;

    /// <summary>Writes the outline in 1/1000 em. Returns false and writes nothing for a missing or damaged glyph.</summary>
    public bool WriteOutline(int glyphId, IPathSink sink)
    {
        if (glyphId < 0 || glyphId >= NumGlyphs) return false;
        var path = new PdfPath();
        try
        {
            Run(glyphId, path);
        }
        catch (PdfFormatException)
        {
            return false;
        }
        if (path.IsEmpty) return false;
        path.WriteTo(sink, ToThousand(glyphId));
        return true;
    }

    /// <summary>Advance width in 1/1000 em, from the charstring or the private defaultWidthX.</summary>
    public double? GetAdvance(int glyphId)
    {
        if (glyphId < 0 || glyphId >= NumGlyphs) return null;
        try
        {
            double width = Run(glyphId, null);
            var m = ToThousand(glyphId);
            return width * m.A;
        }
        catch (PdfFormatException)
        {
            return null;
        }
    }

    private double Run(int glyphId, IPathSink? sink, bool allowSeac = true)
    {
        int fd = _fdSelect is null ? 0 : _fdSelect[glyphId];
        var p = _privates[Math.Min(fd, _privates.Length - 1)];
        var interpreter = new Type2Charstring(_globalSubrs, p.Subrs, p.DefaultWidthX, p.NominalWidthX, _limits);
        double width = interpreter.Run(_charStrings[glyphId], sink);

        // endchar with four extra operands (the old seac): a base glyph plus an accent moved by (adx, ady).
        // Both are given as StandardEncoding codes. Components that are themselves seac are not followed.
        if (interpreter.Seac is { } seac && allowSeac && sink is not null && !IsCidFont)
        {
            int baseGlyph = StandardCodeToGlyph(seac.BaseCode), accentGlyph = StandardCodeToGlyph(seac.AccentCode);
            if (baseGlyph > 0) Run(baseGlyph, sink, allowSeac: false);
            if (accentGlyph > 0)
                Run(accentGlyph, new TransformSink(sink, new Matrix(1, 0, 0, 1, seac.Adx, seac.Ady)), allowSeac: false);
        }
        return width;
    }

    private int StandardCodeToGlyph(int code) =>
        code is >= 0 and < 256 && Encodings.Standard[code] is { } name ? GlyphIdForName(name) : 0;

    private Matrix ToThousand(int glyphId)
    {
        int fd = _fdSelect is null ? 0 : _fdSelect[glyphId];
        var m = _fdMatrices[Math.Min(fd, _fdMatrices.Length - 1)];
        return Matrix.Multiply(m, new Matrix(1000, 0, 0, 1000, 0, 0));
    }

    // ---------------- structures ----------------

    internal static IReadOnlyList<ReadOnlyMemory<byte>> ReadIndexAt(FontData d, int offset)
    {
        int pos = offset;
        return ReadIndex(d, ref pos);
    }

    /// <summary>Reads an INDEX at <paramref name="pos"/> and moves past it.</summary>
    internal static IReadOnlyList<ReadOnlyMemory<byte>> ReadIndex(FontData d, ref int pos)
    {
        int count = d.U16(pos);
        if (count == 0) { pos += 2; return []; }
        int offSize = d.U8(pos + 2);
        if (offSize is < 1 or > 4) throw new PdfFormatException($"CFF INDEX offset size {offSize}.");
        int offsetsAt = pos + 3;
        int dataStart = offsetsAt + (count + 1) * offSize - 1;
        var items = new ReadOnlyMemory<byte>[count];
        int previous = d.Offset(offsetsAt, offSize);
        for (int i = 0; i < count; i++)
        {
            int next = d.Offset(offsetsAt + (i + 1) * offSize, offSize);
            if (next < previous) throw new PdfFormatException("CFF INDEX offsets go backwards.");
            // Offsets start at 1. An item cut by the end of the data keeps what is there.
            int start = dataStart + previous, length = next - previous;
            if (start > d.Length) start = d.Length;
            length = Math.Min(length, d.Length - start);
            items[i] = d.Slice(start, length);
            previous = next;
        }
        pos = dataStart + previous;
        return items;
    }

    internal static Dictionary<int, double[]> ParseDict(ReadOnlyMemory<byte> data)
    {
        var result = new Dictionary<int, double[]>();
        var operands = new List<double>();
        var s = data.Span;
        int i = 0;
        while (i < s.Length)
        {
            int b0 = s[i];
            if (b0 <= 21)
            {
                int op = b0;
                i++;
                if (b0 == 12)
                {
                    if (i >= s.Length) break;
                    op = 1200 + s[i++];
                }
                result[op] = operands.ToArray();
                operands.Clear();
            }
            else if (b0 == 28)
            {
                if (i + 2 >= s.Length) break;
                operands.Add((short)((s[i + 1] << 8) | s[i + 2]));
                i += 3;
            }
            else if (b0 == 29)
            {
                if (i + 4 >= s.Length) break;
                operands.Add((s[i + 1] << 24) | (s[i + 2] << 16) | (s[i + 3] << 8) | s[i + 4]);
                i += 5;
            }
            else if (b0 == 30)
            {
                operands.Add(ReadReal(s, ref i));
            }
            else if (b0 is >= 32 and <= 246)
            {
                operands.Add(b0 - 139);
                i++;
            }
            else if (b0 is >= 247 and <= 250)
            {
                if (i + 1 >= s.Length) break;
                operands.Add((b0 - 247) * 256 + s[i + 1] + 108);
                i += 2;
            }
            else if (b0 is >= 251 and <= 254)
            {
                if (i + 1 >= s.Length) break;
                operands.Add(-(b0 - 251) * 256 - s[i + 1] - 108);
                i += 2;
            }
            else
            {
                i++; // reserved byte: skip it
            }
            if (operands.Count > 48) throw new PdfFormatException("CFF DICT has too many operands.");
        }
        return result;
    }

    private static double ReadReal(ReadOnlySpan<byte> s, ref int i)
    {
        var text = new System.Text.StringBuilder();
        i++;
        while (i < s.Length)
        {
            int b = s[i++];
            for (int k = 0; k < 2; k++)
            {
                int nibble = k == 0 ? b >> 4 : b & 0xF;
                switch (nibble)
                {
                    case <= 9: text.Append((char)('0' + nibble)); break;
                    case 0xA: text.Append('.'); break;
                    case 0xB: text.Append('E'); break;
                    case 0xC: text.Append("E-"); break;
                    case 0xE: text.Append('-'); break;
                    case 0xF:
                        return double.TryParse(text.ToString(), System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : 0;
                    default: break; // 0xD reserved
                }
                if (text.Length > 64) throw new PdfFormatException("CFF real number too long.");
            }
        }
        return 0;
    }

    private static int Int(Dictionary<int, double[]> dict, int op, int fallback, int index = 0) =>
        dict.TryGetValue(op, out var v) && v.Length > index && double.IsFinite(v[index])
            && v[index] >= int.MinValue && v[index] <= int.MaxValue ? (int)v[index] : fallback;

    private static Matrix ReadMatrix(Dictionary<int, double[]> dict, Matrix fallback)
    {
        if (!dict.TryGetValue(OpFontMatrix, out var v) || v.Length < 6) return fallback;
        var m = new Matrix(v[0], v[1], v[2], v[3], v[4], v[5]);
        // A singular matrix would make every glyph vanish.
        return m.Determinant != 0 && double.IsFinite(m.Determinant) ? m : fallback;
    }

    private static PrivateData ReadPrivate(FontData d, Dictionary<int, double[]> dict)
    {
        int size = Int(dict, OpPrivate, 0, 0), offset = Int(dict, OpPrivate, -1, 1);
        if (size <= 0 || offset < 0 || !d.Has(offset, 0)) return new PrivateData([], 0, 0);
        size = Math.Min(size, d.Length - offset);
        var priv = ParseDict(d.Slice(offset, size));
        IReadOnlyList<ReadOnlyMemory<byte>> subrs = [];
        int subrsAt = Int(priv, OpSubrs, 0);
        if (subrsAt > 0)
        {
            try { subrs = ReadIndexAt(d, offset + subrsAt); }
            catch (PdfFormatException) { subrs = []; } // glyphs that call them will fail alone
        }
        double defaultWidth = priv.TryGetValue(OpDefaultWidthX, out var dw) && dw.Length > 0 ? dw[0] : 0;
        double nominalWidth = priv.TryGetValue(OpNominalWidthX, out var nw) && nw.Length > 0 ? nw[0] : 0;
        return new PrivateData(subrs, defaultWidth, nominalWidth);
    }

    private static int[] ReadCharset(FontData d, int offset, int numGlyphs, bool isCid)
    {
        var charset = new int[numGlyphs];
        if (offset <= 2)
        {
            // Predefined charsets. ISOAdobe (0): SID equals the glyph index. Expert (1) and ExpertSubset (2): tables.
            ushort[]? table = offset == 1 ? CffStandardStrings.ExpertCharset : offset == 2 ? CffStandardStrings.ExpertSubsetCharset : null;
            for (int i = 0; i < numGlyphs; i++) charset[i] = table is null ? i : i < table.Length ? table[i] : 0;
            return charset;
        }
        try
        {
            int format = d.U8(offset);
            int pos = offset + 1, gid = 1;
            switch (format)
            {
                case 0:
                    for (; gid < numGlyphs; gid++, pos += 2) charset[gid] = d.U16(pos);
                    break;
                case 1:
                case 2:
                    while (gid < numGlyphs)
                    {
                        int first = d.U16(pos);
                        int left = format == 1 ? d.U8(pos + 2) : d.U16(pos + 2);
                        pos += format == 1 ? 3 : 4;
                        for (int k = 0; k <= left && gid < numGlyphs; k++) charset[gid++] = first + k;
                    }
                    break;
                default:
                    throw new PdfFormatException($"CFF charset format {format}.");
            }
        }
        catch (PdfFormatException)
        {
            // A cut charset leaves the rest at 0. For a CID font, fall back to CID = glyph index.
            if (isCid) for (int i = 0; i < numGlyphs; i++) if (charset[i] == 0) charset[i] = i;
        }
        return charset;
    }

    private static byte[]? ReadFdSelect(FontData d, int offset, int numGlyphs, int fdCount)
    {
        if (offset <= 0) return null;
        var select = new byte[numGlyphs];
        try
        {
            int format = d.U8(offset);
            if (format == 0)
            {
                for (int i = 0; i < numGlyphs; i++) select[i] = d.U8(offset + 1 + i);
            }
            else if (format == 3)
            {
                int ranges = d.U16(offset + 1);
                int pos = offset + 3;
                for (int r = 0; r < ranges; r++, pos += 3)
                {
                    int first = d.U16(pos);
                    byte fd = d.U8(pos + 2);
                    int next = d.U16(pos + 3); // the next range's first glyph, or the sentinel
                    for (int g = first; g < next && g < numGlyphs; g++) select[g] = fd;
                }
            }
        }
        catch (PdfFormatException)
        {
            // Missing entries stay at FD 0.
        }
        for (int i = 0; i < numGlyphs; i++) if (select[i] >= fdCount) select[i] = 0;
        return select;
    }
}
