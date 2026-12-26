namespace MotorPdf.Codecs.Fonts;

/// <summary>
/// Reads a TrueType font program: glyph outlines (simple and composite), the cmap subtables and the advance widths.
/// Outlines come out in units of 1/1000 em, so every font program shares the same glyph space.
/// Damaged glyphs are drawn as nothing instead of failing the whole font.
/// </summary>
internal sealed class TrueTypeFont
{
    private const int MaxPointsPerGlyph = 1 << 16;

    private readonly FontData? _glyf;
    private readonly int[] _loca; // NumGlyphs + 1 offsets into glyf, empty if there is no loca
    private readonly FontData? _hmtx;
    private readonly int _numberOfHMetrics;
    private readonly FontData? _cmap;
    private readonly List<(ushort Platform, ushort Encoding, int Offset)> _cmapTables = [];
    private readonly DecodeLimits _limits;
    private readonly Matrix _toThousand;

    public int UnitsPerEm { get; }
    public int NumGlyphs { get; }
    public Sfnt Tables { get; }

    private TrueTypeFont(Sfnt sfnt, DecodeLimits limits)
    {
        Tables = sfnt;
        _limits = limits;

        var head = sfnt.Table("head");
        int unitsPerEm = head is { } h && h.Has(18, 2) ? h.U16(18) : 1000;
        UnitsPerEm = unitsPerEm is >= 16 and <= 16384 ? unitsPerEm : 1000;
        double s = 1000.0 / UnitsPerEm;
        _toThousand = new Matrix(s, 0, 0, s, 0, 0);
        int locaFormat = head is { } h2 && h2.Has(50, 2) ? h2.I16(50) : 0;

        _glyf = sfnt.Table("glyf");
        int maxpGlyphs = sfnt.Table("maxp") is { } maxp && maxp.Has(4, 2) ? maxp.U16(4) : -1;
        var locaTable = sfnt.Table("loca");
        // indexToLocFormat is 0 (16-bit offsets) or 1 (32-bit). Any other value says nothing, so the size of loca
        // decides: room for a 32-bit offset per glyph and one more means the long form.
        bool longLoca = locaFormat switch
        {
            0 => false,
            1 => true,
            _ => locaTable is { } lt && maxpGlyphs >= 0 && lt.Length >= (maxpGlyphs + 1) * 4L,
        };
        _loca = ReadLoca(locaTable, longLoca, maxpGlyphs);
        NumGlyphs = maxpGlyphs >= 0 ? maxpGlyphs : Math.Max(0, _loca.Length - 1);

        _hmtx = sfnt.Table("hmtx");
        _numberOfHMetrics = sfnt.Table("hhea") is { } hhea && hhea.Has(34, 2) ? hhea.U16(34) : 0;

        _cmap = sfnt.Table("cmap");
        if (_cmap is { } cmap && cmap.Has(0, 4))
        {
            int count = Math.Min(cmap.U16(2), (cmap.Length - 4) / 8);
            // A subtable starts after the encoding records and inside the table: one that points into the
            // records (a damaged count or offset) would read them as glyph numbers.
            long recordsEnd = 4 + 8L * count;
            for (int i = 0; i < count; i++)
            {
                int rec = 4 + i * 8;
                long offset = cmap.U32(rec + 4);
                if (offset >= recordsEnd && offset + 2 <= cmap.Length)
                    _cmapTables.Add((cmap.U16(rec), cmap.U16(rec + 2), (int)offset));
            }
            CmapDamaged = cmap.U16(2) > 0 && _cmapTables.Count == 0;
        }
    }

    public static TrueTypeFont Parse(ReadOnlyMemory<byte> program, DecodeLimits limits) => new(Sfnt.Parse(program), limits);

    private static int[] ReadLoca(FontData? loca, bool longFormat, int numGlyphs)
    {
        if (loca is not { } l) return [];
        int size = longFormat ? 4 : 2;
        int entries = l.Length / size;
        if (numGlyphs >= 0) entries = Math.Min(entries, numGlyphs + 1);
        var offsets = new int[entries];
        for (int i = 0; i < entries; i++)
        {
            long v = longFormat ? l.U32(i * 4) : l.U16(i * 2) * 2L;
            offsets[i] = (int)Math.Min(v, int.MaxValue);
        }
        return offsets;
    }

    // ---------------- cmap ----------------

    public IEnumerable<(ushort Platform, ushort Encoding)> CmapSubtables => _cmapTables.Select(t => (t.Platform, t.Encoding));

    /// <summary>The cmap lists subtables but none of them can be read: the font's own map is lost.</summary>
    public bool CmapDamaged { get; }

    public bool HasCmap(ushort platform, ushort encoding) =>
        _cmapTables.Exists(t => t.Platform == platform && t.Encoding == encoding);

    /// <summary>Glyph for a character code in the given cmap subtable, 0 (the missing glyph) when not found.</summary>
    public int MapCharacter(ushort platform, ushort encoding, int code)
    {
        if (_cmap is not { } cmap) return 0;
        foreach (var t in _cmapTables)
        {
            if (t.Platform != platform || t.Encoding != encoding) continue;
            try
            {
                int gid = Lookup(cmap, t.Offset, code);
                if (gid > 0) return gid;
            }
            catch (PdfFormatException)
            {
                // A damaged subtable maps nothing. Try the next one with the same ids.
            }
        }
        return 0;
    }

    private static int Lookup(FontData c, int at, int code)
    {
        int format = c.U16(at);
        switch (format)
        {
            case 0:
                return code is >= 0 and < 256 ? c.U8(at + 6 + code) : 0;

            case 4:
            {
                int segX2 = c.U16(at + 6);
                int segCount = segX2 / 2;
                int ends = at + 14, starts = ends + segX2 + 2, deltas = starts + segX2, rangeOffsets = deltas + segX2;
                // Linear search: segment counts are small and broken fonts often have unsorted segments.
                for (int i = 0; i < segCount; i++)
                {
                    int end = c.U16(ends + i * 2);
                    if (code > end) continue;
                    int start = c.U16(starts + i * 2);
                    if (code < start) continue;
                    int delta = c.I16(deltas + i * 2);
                    int rangeOffsetAt = rangeOffsets + i * 2;
                    int rangeOffset = c.U16(rangeOffsetAt);
                    if (rangeOffset == 0) return (code + delta) & 0xFFFF;
                    int glyphAt = rangeOffsetAt + rangeOffset + (code - start) * 2;
                    if (!c.Has(glyphAt, 2)) return 0;
                    int g = c.U16(glyphAt);
                    return g == 0 ? 0 : (g + delta) & 0xFFFF;
                }
                return 0;
            }

            case 6:
            {
                int first = c.U16(at + 6), count = c.U16(at + 8);
                int i = code - first;
                return i >= 0 && i < count ? c.U16(at + 10 + i * 2) : 0;
            }

            case 10:
            {
                long first = c.U32(at + 12), count = c.U32(at + 16);
                long i = code - first;
                return i >= 0 && i < count ? c.U16(at + 20 + (int)i * 2) : 0;
            }

            case 12:
            case 13:
            {
                long groups = c.U32(at + 12);
                long lo = 0, hi = groups - 1;
                while (lo <= hi)
                {
                    long mid = (lo + hi) / 2;
                    int g = at + 16 + (int)mid * 12;
                    long start = c.U32(g), end = c.U32(g + 4);
                    if (code < start) hi = mid - 1;
                    else if (code > end) lo = mid + 1;
                    else
                    {
                        long glyph = c.U32(g + 8);
                        long result = format == 12 ? glyph + (code - start) : glyph;
                        return result is > 0 and <= ushort.MaxValue ? (int)result : 0;
                    }
                }
                return 0;
            }

            default:
                return 0; // format 2 (mixed 8/16 bit) and 14 (variation selectors) are not used for PDF lookups
        }
    }

    // ---------------- reverse cmap ----------------

    /// <summary>Most code points read across all subtables. Overlapping segments in a hostile font cannot make it run longer.</summary>
    private const int ReverseStepBudget = 4_000_000;

    private Dictionary<int, int>? _unicodeOfGlyph;

    /// <summary>
    /// The character a glyph shows, from the Unicode subtables (3,1), (3,10) and platform 0, for text extraction
    /// when the PDF has no ToUnicode. When several characters map to the glyph, the lowest one wins, skipping
    /// private use and control characters, so the result does not depend on the subtable order. Null when none.
    /// </summary>
    public string? UnicodeOfGlyph(int glyphId)
    {
        var map = _unicodeOfGlyph ??= BuildReverseCmap(); // two threads may both build it: same result, harmless race
        return map.TryGetValue(glyphId, out int u) ? char.ConvertFromUtf32(u) : null;
    }

    private Dictionary<int, int> BuildReverseCmap()
    {
        var map = new Dictionary<int, int>();
        if (_cmap is not { } c) return map;
        int budget = ReverseStepBudget;
        foreach (var t in _cmapTables)
        {
            if (!(t.Platform == 0 || t.Platform == 3 && t.Encoding is 1 or 10)) continue;
            try
            {
                Enumerate(c, t.Offset, map, ref budget);
            }
            catch (PdfFormatException)
            {
                // A damaged subtable adds what it had before the damage.
            }
            if (budget <= 0) break;
        }
        return map;
    }

    private void Enumerate(FontData c, int at, Dictionary<int, int> map, ref int budget)
    {
        int format = c.U16(at);
        if (format == 4)
        {
            int segX2 = c.U16(at + 6);
            for (int i = 0; i < segX2 / 2; i++)
            {
                int end = c.U16(at + 14 + i * 2), start = c.U16(at + 16 + segX2 + i * 2);
                for (int code = start; code <= end; code++)
                {
                    if (!Spend(ref budget)) return;
                    Keep(map, code, Lookup(c, at, code));
                }
            }
        }
        else if (format is 12 or 13)
        {
            long groups = c.U32(at + 12);
            for (long i = 0; i < groups; i++)
            {
                int g = at + 16 + (int)i * 12;
                long start = c.U32(g), end = Math.Min(c.U32(g + 4), 0x10FFFF), glyph = c.U32(g + 8);
                for (long code = start; code <= end; code++)
                {
                    if (!Spend(ref budget)) return;
                    long gid = format == 12 ? glyph + (code - start) : glyph;
                    if (gid is > 0 and <= ushort.MaxValue) Keep(map, (int)code, (int)gid);
                }
            }
        }
        else if (format is 0 or 6)
        {
            for (int code = 0; code <= 0xFFFF; code++)
            {
                if (!Spend(ref budget)) return;
                if (format == 0 && code > 255) break;
                Keep(map, code, Lookup(c, at, code));
            }
        }
    }

    private bool Spend(ref int budget)
    {
        if ((budget & 0xFFFF) == 0) _limits.Cancellation.ThrowIfCancellationRequested();
        return --budget > 0;
    }

    private static void Keep(Dictionary<int, int> map, int code, int glyph)
    {
        if (glyph <= 0 || !IsText(code)) return;
        if (!map.TryGetValue(glyph, out int old) || code < old) map[glyph] = code;
    }

    private static bool IsText(int code) =>
        code >= 0x20 && code <= 0x10FFFF
        && code is not (>= 0x7F and <= 0x9F)          // controls
        && code is not (>= 0xD800 and <= 0xDFFF)      // surrogates
        && code is not (>= 0xE000 and <= 0xF8FF)      // private use
        && code < 0xF0000                             // supplementary private use planes
        && (code & 0xFFFE) != 0xFFFE;                 // noncharacters U+xFFFE and U+xFFFF

    // ---------------- post ----------------

    private string?[]? _postNames;
    private Dictionary<string, int>? _glyphOfName;

    /// <summary>
    /// The glyph name from the post table (versions 1, 2 and 2.5), or null when the table has none for the glyph.
    /// Version 3 and damaged tables give no names.
    /// </summary>
    public string? GlyphName(int glyphId)
    {
        var names = PostNames;
        return glyphId >= 0 && glyphId < names.Length ? names[glyphId] : null;
    }

    /// <summary>The glyph with this name in the post table, the first one when several share it, or -1.</summary>
    public int GlyphIdForName(string name)
    {
        var map = _glyphOfName ??= BuildNameMap();
        return map.TryGetValue(name, out int g) ? g : -1;
    }

    // Two threads may both build these: same result, harmless race.
    private string?[] PostNames => _postNames ??= ReadPostNames();

    private Dictionary<string, int> BuildNameMap()
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        var names = PostNames;
        for (int g = 0; g < names.Length; g++)
            if (names[g] is { Length: > 0 } n) map.TryAdd(n, g);
        return map;
    }

    private string?[] ReadPostNames()
    {
        if (Tables.Table("post") is not { } post || !post.Has(0, 32)) return [];
        var mac = MacGlyphOrder.Names;
        try
        {
            switch (post.U32(0))
            {
                case 0x00010000:
                    return mac[..Math.Min(NumGlyphs, mac.Length)];
                case 0x00020000 when post.Has(32, 2):
                    return ReadPostV2(post);
                case 0x00025000 when post.Has(32, 2):
                {
                    // Deprecated: each glyph gives a signed offset from its own index into the standard order.
                    int count = Math.Min(post.U16(32), NumGlyphs);
                    var names = new string?[count];
                    for (int g = 0; g < count && post.Has(34 + g, 1); g++)
                    {
                        int index = g + post.I8(34 + g);
                        names[g] = index >= 0 && index < mac.Length ? mac[index] : null;
                    }
                    return names;
                }
                default:
                    return [];
            }
        }
        catch (PdfFormatException)
        {
            return [];
        }
    }

    private string?[] ReadPostV2(FontData post)
    {
        var mac = MacGlyphOrder.Names;
        int declared = post.U16(32);
        int count = Math.Min(Math.Min(declared, NumGlyphs), (post.Length - 34) / 2);

        // The Pascal strings after the index array, in order: index 258 is the first one.
        var custom = new List<string>();
        int at = 34 + declared * 2;
        while (at < post.Length)
        {
            int length = post.U8(at);
            if (!post.Has(at + 1, length)) break;
            custom.Add(System.Text.Encoding.Latin1.GetString(post.Slice(at + 1, length).Span));
            at += 1 + length;
        }

        var names = new string?[count];
        for (int g = 0; g < count; g++)
        {
            int index = post.U16(34 + g * 2);
            int extra = index - mac.Length;
            names[g] = extra < 0 ? mac[index] : extra < custom.Count ? custom[extra] : null;
        }
        return names;
    }

    // ---------------- metrics ----------------

    /// <summary>Advance width in 1/1000 em, or null when the font has no usable hmtx.</summary>
    public double? GetAdvance(int glyphId)
    {
        if (_hmtx is not { } hmtx || _numberOfHMetrics == 0 || glyphId < 0) return null;
        int index = Math.Min(glyphId, _numberOfHMetrics - 1);
        if (!hmtx.Has(index * 4, 2)) return null;
        return hmtx.U16(index * 4) * 1000.0 / UnitsPerEm;
    }

    /// <summary>
    /// Left side bearing from hmtx in font units, or null when hmtx has no entry for the glyph. Glyphs past
    /// numberOfHMetrics take theirs from the list of bearings that follows the long metrics.
    /// </summary>
    private int? GetLeftSideBearing(int glyphId)
    {
        if (_hmtx is not { } hmtx || _numberOfHMetrics == 0 || glyphId < 0) return null;
        long pos = glyphId < _numberOfHMetrics
            ? glyphId * 4L + 2
            : _numberOfHMetrics * 4L + (glyphId - (long)_numberOfHMetrics) * 2;
        return pos + 2 <= hmtx.Length ? hmtx.I16((int)pos) : null;
    }

    // ---------------- outlines ----------------

    /// <summary>
    /// Writes the glyph outline in 1/1000 em. Returns false (and writes nothing) for a missing or damaged glyph.
    /// Composite glyphs nested deeper than <see cref="DecodeLimits.MaxNestingDepth"/> throw <see cref="PdfLimitException"/>.
    /// The glyph's origin is its xMin minus the left side bearing in hmtx, as the TrueType rasterizer places it:
    /// when the two disagree the outline moves by the difference. Bit 1 of head.flags (bearing at x = 0) is not
    /// looked at, as FreeType does not either. A glyph without an hmtx entry keeps its coordinates.
    /// </summary>
    public bool WriteOutline(int glyphId, IPathSink sink)
    {
        var path = new PdfPath();
        try
        {
            int points = 0;
            var m = _toThousand;
            if (SafeOriginShift(glyphId) is { } shift && shift != 0) m = m with { E = shift * m.A };
            WriteGlyph(glyphId, path, m, 0, ref points);
        }
        catch (PdfFormatException)
        {
            return false;
        }
        if (path.IsEmpty) return false;
        path.WriteTo(sink, Matrix.Identity);
        return true;
    }

    /// <summary>
    /// How far the glyph moves right, in font units: its left side bearing minus its xMin. A composite with a
    /// component flagged USE_MY_METRICS takes that component's shift instead (the last one flagged, and without the
    /// component's offset), as FreeType does: accented letters often carry the bearing of their base letter while
    /// their xMin is the accent's. Null when there is nothing to go by.
    /// </summary>
    private int? SafeOriginShift(int glyphId)
    {
        // A damaged composite record says nothing about the shift: the outline is still drawn, unmoved.
        try { return OriginShift(glyphId, 0); }
        catch (PdfFormatException) { return null; }
    }

    private int? OriginShift(int glyphId, int depth)
    {
        if (depth > _limits.MaxNestingDepth || !TryGetGlyph(glyphId, out var g)) return null;
        if (g.I16(0) < 0)
        {
            const int ArgsAreWords = 0x1, HaveScale = 0x8, MoreComponents = 0x20, HaveXYScale = 0x40,
                HaveTwoByTwo = 0x80, UseMyMetrics = 0x200;
            int? fromComponent = null;
            bool flagged = false;
            int pos = 10, flags;
            do
            {
                flags = g.U16(pos);
                int component = g.U16(pos + 2);
                pos += 4 + ((flags & ArgsAreWords) != 0 ? 4 : 2)
                    + ((flags & HaveScale) != 0 ? 2 : (flags & HaveXYScale) != 0 ? 4 : (flags & HaveTwoByTwo) != 0 ? 8 : 0);
                if ((flags & UseMyMetrics) != 0) { flagged = true; fromComponent = OriginShift(component, depth + 1); }
            }
            while ((flags & MoreComponents) != 0);
            if (flagged) return fromComponent;
        }
        return GetLeftSideBearing(glyphId) is { } lsb ? lsb - g.I16(2) : null;
    }

    private bool TryGetGlyph(int glyphId, out FontData glyph)
    {
        glyph = default;
        if (_glyf is not { } glyf || glyphId < 0 || glyphId + 1 >= _loca.Length) return false;
        int start = _loca[glyphId], end = _loca[glyphId + 1];
        if (start >= glyf.Length || end == start) return false; // empty glyph (a space)
        // A loca out of order (the next entry below this one) only gives the start: the glyph's own data says where
        // it stops, so it may run up to the end of glyf.
        end = end < start ? glyf.Length : Math.Min(end, glyf.Length);
        if (end - start < 10) return false;
        glyph = new FontData(glyf.Slice(start, end - start));
        return true;
    }

    private void WriteGlyph(int glyphId, IPathSink sink, Matrix m, int depth, ref int points)
    {
        if (depth > _limits.MaxNestingDepth)
            throw new PdfLimitException($"Composite glyph nesting deeper than {_limits.MaxNestingDepth}.");
        _limits.Cancellation.ThrowIfCancellationRequested();
        // Every visit counts, so a wide tree of empty components cannot run for ever either.
        if (++points > MaxPointsPerGlyph) throw new PdfLimitException("Glyph has too many points or components.");
        if (!TryGetGlyph(glyphId, out var g)) return;

        int contours = g.I16(0);
        if (contours >= 0) WriteSimple(g, contours, sink, m, ref points);
        else WriteComposite(g, sink, m, depth, ref points);
    }

    private static void WriteSimple(FontData g, int contourCount, IPathSink sink, Matrix m, ref int points)
    {
        if (contourCount == 0) return;
        var endPoints = new int[contourCount];
        int last = -1;
        for (int i = 0; i < contourCount; i++)
        {
            int e = g.U16(10 + i * 2);
            if (e < last) throw new PdfFormatException("Glyph contour end points go backwards.");
            endPoints[i] = last = e;
        }
        int n = last + 1;
        points += n;
        if (points > MaxPointsPerGlyph) throw new PdfLimitException("Glyph has too many points.");

        int pos = 10 + contourCount * 2;
        int instructionLength = g.U16(pos);
        pos += 2 + instructionLength;

        var flags = new byte[n];
        for (int i = 0; i < n;)
        {
            byte f = g.U8(pos++);
            flags[i++] = f;
            if ((f & 8) != 0)
            {
                int repeat = g.U8(pos++);
                for (int k = 0; k < repeat && i < n; k++) flags[i++] = f;
            }
        }

        var xs = new double[n];
        var ys = new double[n];
        int v = 0;
        for (int i = 0; i < n; i++)
        {
            byte f = flags[i];
            if ((f & 2) != 0) { int d = g.U8(pos++); v += (f & 16) != 0 ? d : -d; }
            else if ((f & 16) == 0) { v += g.I16(pos); pos += 2; }
            xs[i] = v;
        }
        v = 0;
        for (int i = 0; i < n; i++)
        {
            byte f = flags[i];
            if ((f & 4) != 0) { int d = g.U8(pos++); v += (f & 32) != 0 ? d : -d; }
            else if ((f & 32) == 0) { v += g.I16(pos); pos += 2; }
            ys[i] = v;
        }

        int first = 0;
        foreach (int end in endPoints)
        {
            EmitContour(xs, ys, flags, first, end, sink, m);
            first = end + 1;
        }
    }

    /// <summary>
    /// Writes one quadratic contour as lines and cubics. Two off-curve points in a row imply an on-curve point
    /// half way between them, and a contour may start with an off-curve point.
    /// </summary>
    private static void EmitContour(double[] xs, double[] ys, byte[] flags, int s, int e, IPathSink sink, Matrix m)
    {
        if (e < s) return;
        bool OnCurve(int i) => (flags[i] & 1) != 0;

        double startX, startY;
        int from, to;
        if (OnCurve(s)) { startX = xs[s]; startY = ys[s]; from = s + 1; to = e; }
        else if (OnCurve(e)) { startX = xs[e]; startY = ys[e]; from = s; to = e - 1; }
        else { startX = (xs[s] + xs[e]) / 2; startY = (ys[s] + ys[e]) / 2; from = s; to = e; }

        var p = m.Transform(startX, startY);
        sink.MoveTo(p.X, p.Y);
        double cx = startX, cy = startY;
        bool hasControl = false;
        double qx = 0, qy = 0;

        for (int i = from; i <= to; i++)
        {
            double x = xs[i], y = ys[i];
            if (OnCurve(i))
            {
                if (hasControl) Quad(sink, m, cx, cy, qx, qy, x, y);
                else { var l = m.Transform(x, y); sink.LineTo(l.X, l.Y); }
                cx = x; cy = y; hasControl = false;
            }
            else
            {
                if (hasControl)
                {
                    double mx = (qx + x) / 2, my = (qy + y) / 2;
                    Quad(sink, m, cx, cy, qx, qy, mx, my);
                    cx = mx; cy = my;
                }
                qx = x; qy = y; hasControl = true;
            }
        }
        if (hasControl) Quad(sink, m, cx, cy, qx, qy, startX, startY);
        sink.Close();
    }

    private static void Quad(IPathSink sink, Matrix m, double x0, double y0, double qx, double qy, double x1, double y1)
    {
        // A quadratic with control q is the cubic with controls 2/3 of the way from each end to q.
        var c1 = m.Transform(x0 + 2.0 / 3 * (qx - x0), y0 + 2.0 / 3 * (qy - y0));
        var c2 = m.Transform(x1 + 2.0 / 3 * (qx - x1), y1 + 2.0 / 3 * (qy - y1));
        var end = m.Transform(x1, y1);
        sink.CubicTo(c1.X, c1.Y, c2.X, c2.Y, end.X, end.Y);
    }

    private void WriteComposite(FontData g, IPathSink sink, Matrix m, int depth, ref int points)
    {
        const int ArgsAreWords = 0x1, ArgsAreXY = 0x2, HaveScale = 0x8, MoreComponents = 0x20,
            HaveXYScale = 0x40, HaveTwoByTwo = 0x80, ScaledOffset = 0x800, UnscaledOffset = 0x1000;

        int pos = 10;
        int flags;
        do
        {
            flags = g.U16(pos);
            int component = g.U16(pos + 2);
            pos += 4;

            int arg1, arg2;
            bool xy = (flags & ArgsAreXY) != 0;
            if ((flags & ArgsAreWords) != 0)
            {
                arg1 = xy ? g.I16(pos) : g.U16(pos);
                arg2 = xy ? g.I16(pos + 2) : g.U16(pos + 2);
                pos += 4;
            }
            else
            {
                arg1 = xy ? g.I8(pos) : g.U8(pos);
                arg2 = xy ? g.I8(pos + 1) : g.U8(pos + 1);
                pos += 2;
            }

            double a = 1, b = 0, c = 0, d = 1;
            if ((flags & HaveScale) != 0) { a = d = g.F2Dot14(pos); pos += 2; }
            else if ((flags & HaveXYScale) != 0) { a = g.F2Dot14(pos); d = g.F2Dot14(pos + 2); pos += 4; }
            else if ((flags & HaveTwoByTwo) != 0)
            {
                a = g.F2Dot14(pos); b = g.F2Dot14(pos + 2); c = g.F2Dot14(pos + 4); d = g.F2Dot14(pos + 6);
                pos += 8;
            }

            // Matching points (args are point numbers, not offsets) is rare in PDF fonts: placed at the origin.
            double dx = xy ? arg1 : 0, dy = xy ? arg2 : 0;
            if (xy && (flags & ScaledOffset) != 0 && (flags & UnscaledOffset) == 0)
                (dx, dy) = (a * dx + c * dy, b * dx + d * dy);

            var local = new Matrix(a, b, c, d, dx, dy);
            WriteGlyph(component, sink, Matrix.Multiply(local, m), depth + 1, ref points);
        }
        while ((flags & MoreComponents) != 0);
    }
}
