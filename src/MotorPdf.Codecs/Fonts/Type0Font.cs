using System.Text;
using MotorPdf.Codecs.Fonts.CMaps;

namespace MotorPdf.Codecs.Fonts;

/// <summary>
/// A composite font (Type0) with its descendant CIDFont: the encoding CMap splits the string into codes
/// and gives a CID per code, the CIDFont gives the glyph (CIDToGIDMap for CIDFontType2, the CFF charset
/// for CIDFontType0) and the metrics (/W and /DW, /W2 and /DW2 in vertical writing).
/// </summary>
internal sealed class Type0Font : IPdfFont
{
    // Ranges longer than this stay as ranges instead of being expanded into the lookup table.
    private const int ExpandLimit = 4096;

    private readonly CMap _encoding;
    private readonly bool _unicodeEncoding;   // a named UCS-2 or UTF-16 CMap we do not have: the code is the Unicode value
    private readonly FontProgram? _program;
    private readonly bool _cidFontType2;
    private readonly byte[]? _cidToGid;       // CIDToGIDMap stream, null for Identity
    private readonly Metrics<double> _widths;
    private readonly Metrics<(double W1, double Vx, double Vy)> _vertical;
    private readonly double _defaultW1, _defaultVy;
    private readonly CMap? _toUnicode;
    private IReadOnlyDictionary<int, string>? _cidText;   // Adobe CJK collections: text per CID, 9.10.2
    private Dictionary<int, int>? _glyphByText;           // CID to glyph through the text, see GlyphsByText
    private FontProgram? _substitute;                     // outlines for a font left out of the file, see SubstituteGlyph
    private FontProgram? _reserve;                        // for the characters _substitute lacks, glyphs from ReserveBase
    private FontProgram? _cjk;                            // outlines for an Adobe CJK font left out of the file, see CjkGlyph

    // Glyph ids of the reserve outlines start here, well above the 65,535 glyphs a font can have.
    private const int ReserveBase = 1 << 24;
    private CMap? _toUnicodeByCid;                        // a CID CMap given as ToUnicode, see ReadCidToUnicode
    private bool _cidAsMacGlyph;                          // no text at all: the CID read as a glyph of the standard order, see TextOf

    private Type0Font(CMap encoding, bool unicodeEncoding, FontProgram? program, bool cidFontType2, byte[]? cidToGid,
        Metrics<double> widths, Metrics<(double, double, double)> vertical, double defaultW1, double defaultVy, CMap? toUnicode)
    {
        _encoding = encoding;
        _unicodeEncoding = unicodeEncoding;
        _program = program;
        _cidFontType2 = cidFontType2;
        _cidToGid = cidToGid;
        _widths = widths;
        _vertical = vertical;
        _defaultW1 = defaultW1;
        _defaultVy = defaultVy;
        _toUnicode = toUnicode;
    }

    /// <summary>Two-byte Identity-H, no program, default widths. The last resort for a broken Type0 font.</summary>
    public static Type0Font Empty { get; } = new(CMap.Identity(false), false, null, false, null,
        new Metrics<double>(1000), new Metrics<(double, double, double)>(default), -1000, 880, null);

    public Matrix FontMatrix { get; } = new(0.001, 0, 0, 0.001, 0, 0);
    public bool IsVertical => _encoding.IsVertical;
    public PdfStream? GetType3Procedure(int code) => null;
    public PdfDictionary? Type3Resources => null;

    public GlyphRun ReadGlyph(ReadOnlySpan<byte> text, ref int position)
    {
        if (position < 0 || position >= text.Length)
        {
            position++;
            return new GlyphRun(0, -1, 0, 0, false);
        }
        bool valid = true;
        uint code = _unicodeEncoding ? ReadUnicode(text, ref position, out int length) : _encoding.ReadCode(text, ref position, out length, out valid);
        if (length == 0) position++; // never stand still

        int cid, glyph;
        double w0;
        if (_unicodeEncoding)
        {
            // Without the real CMap the CID is unknown: take the glyph from the Unicode cmap and the program's width.
            cid = -1;
            glyph = UnicodeGlyph((int)code);
            w0 = (glyph >= 0 ? Advance(glyph) : null) ?? _widths.Default;
        }
        else
        {
            // 9.7.6.3: a code that is invalid or has no mapping takes its notdef mapping, else CID 0. A code whose
            // CID has no glyph in the font takes the glyph of its notdef mapping, else that of CID 0 (which
            // GlyphForCid gives), and keeps the width of its own CID.
            int? mapped = valid ? _encoding.Cid(code) : null;
            cid = mapped ?? _encoding.NotdefCid(code) ?? 0;
            if (_substitute is not null) glyph = SubstituteGlyph(code);
            else if (_cjk is not null) glyph = CjkGlyph(cid);
            else
            {
                glyph = GlyphForCid(cid);
                if (glyph == 0 && mapped is not null && cid != 0 && _encoding.NotdefCid(code) is int notdef)
                    glyph = GlyphForCid(notdef);
            }
            w0 = _widths.Get(cid);
        }

        if (!IsVertical)
            return new GlyphRun((int)code, glyph, w0 / 1000, 0, length == 1 && code == 32);

        var (w1, vx, vy) = cid >= 0 && _vertical.TryGet(cid, out var v) ? v : (_defaultW1, w0 / 2, _defaultVy);
        return new GlyphRun((int)code, glyph, w0 / 1000, w1 / 1000, length == 1 && code == 32, vx / 1000, vy / 1000);
    }

    public void WriteOutline(int glyphId, IPathSink sink)
    {
        var outlines = _program ?? _substitute ?? _cjk;
        if (_program is null && glyphId >= ReserveBase) { outlines = _reserve; glyphId -= ReserveBase; }
        if (outlines is null || glyphId < 0) return;
        try
        {
            outlines.WriteOutline(glyphId, sink);
        }
        catch (PdfLimitException)
        {
        }
        catch (PdfFormatException)
        {
        }
    }

    public string? ToUnicode(int code)
    {
        if (code >= 0 && TextOf((uint)code) is { } text) return text;
        if (_unicodeEncoding) return Rune.IsValid(code) ? char.ConvertFromUtf32(code) : null;
        if (code < 0) return null;
        int cid = _encoding.Cid((uint)code) ?? 0;
        // An Adobe CJK collection: the CID itself says which character it is.
        if (_cidText is not null && _cidText.TryGetValue(cid, out var cjk)) return cjk;
        // Else ask the font which character its glyph shows (OpenType CFF fonts carry a cmap too).
        if (_program?.TrueType is not { } tt) return null;
        int glyph = GlyphForCid(cid);
        return glyph > 0 ? tt.UnicodeOfGlyph(glyph) ?? GlyphNames.ToUnicode(tt.GlyphName(glyph)) : null;
    }

    // ---------------- glyph lookup ----------------

    private int GlyphForCid(int cid)
    {
        if (_program is null) return -1;
        int glyph;
        if (_cidFontType2)
        {
            if (_cidToGid is null) glyph = cid;
            else glyph = 2 * (long)cid + 1 < _cidToGid.Length ? _cidToGid[2 * cid] << 8 | _cidToGid[2 * cid + 1] : 0;
        }
        else if (_glyphByText is not null && _glyphByText.TryGetValue(cid, out int byText)) glyph = byText;
        else if (_program.Cff is { } cff) glyph = cff.GlyphIdForCid(cid);
        else glyph = cid;
        return glyph >= 0 && glyph < _program.NumGlyphs ? glyph : 0;
    }

    private int UnicodeGlyph(int unicode)
    {
        if (_program?.TrueType is not { } tt) return _program is null ? -1 : 0;
        return MapUnicode(tt, unicode);
    }

    private double? Advance(int glyph) => _program?.GetAdvance(glyph);

    // The ligatures of Unicode's alphabetic presentation forms, by the text they stand for.
    private static readonly Dictionary<string, int> s_ligatures = new(StringComparer.Ordinal)
    {
        ["ff"] = 0xFB00, ["fi"] = 0xFB01, ["fl"] = 0xFB02, ["ffi"] = 0xFB03, ["ffl"] = 0xFB04, ["\u017Ft"] = 0xFB05, ["st"] = 0xFB06,
    };

    /// <summary>
    /// The substitute glyph for a code of a font left out of the file, found through the code's ToUnicode text.
    /// Text of several characters (a ligature such as fi) takes the ligature glyph when the substitute has one,
    /// else the glyph of its first character: never two glyphs in the room of one. A code with no text, or
    /// whose character neither the substitute nor its reserve has, draws nothing. The advance is always the font's own (W and DW).
    /// </summary>
    private int SubstituteGlyph(uint code)
    {
        if (_substitute?.TrueType is not { } tt || TextOf(code) is not { Length: > 0 } text) return -1;
        int glyph = 0;
        if (s_ligatures.TryGetValue(text, out int ligature)) glyph = MapUnicode(tt, ligature);
        if (glyph > 0 && glyph < _substitute.NumGlyphs) return glyph;
        if (Rune.DecodeFromUtf16(text, out var first, out _) != System.Buffers.OperationStatus.Done) return -1;
        glyph = MapUnicode(tt, first.Value);
        if (glyph > 0 && glyph < _substitute.NumGlyphs) return glyph;
        // A character the substitute lacks (Cyrillic, Greek) comes from the reserve, if that has it.
        if (_reserve?.TrueType is { } reserve && MapUnicode(reserve, first.Value) is var g && g > 0 && g < _reserve.NumGlyphs)
            return ReserveBase + g;
        return -1;
    }

    /// <summary>
    /// The glyph of the CJK font for a CID of an Adobe collection: the CID gives its character (the collection's
    /// Unicode CMap read backwards) and the font's cmap gives the glyph. A CID with no character, or whose character
    /// the font lacks, draws nothing. The vertical forms are not looked up: vertical text gets the upright glyphs.
    /// </summary>
    private int CjkGlyph(int cid)
    {
        if (_cjk?.TrueType is not { } tt || _cidText is null || !_cidText.TryGetValue(cid, out var text)) return -1;
        if (Rune.DecodeFromUtf16(text, out var first, out _) != System.Buffers.OperationStatus.Done) return -1;
        int glyph = MapUnicode(tt, first.Value);
        return glyph > 0 && glyph < _cjk.NumGlyphs ? glyph : -1;
    }

    /// <summary>
    /// The text of a code: from a text CMap given as ToUnicode, or the CID of a CID CMap given as ToUnicode read as
    /// a UCS-2 value. With no ToUnicode at all, a CIDFontType2 left out of the file with CIDToGIDMap Identity has
    /// CIDs that are the glyph numbers of the writer's font. Heuristic of ours, the standard says nothing of it:
    /// the common TrueType fonts (Verdana, Arial, Times New Roman) keep their first 258 glyphs in the standard
    /// Macintosh order of the post table, so a CID below 258 is read as the glyph of that order and its name gives
    /// the character. A space is CID 3 and V is CID 57 in that order.
    /// </summary>
    private string? TextOf(uint code)
    {
        if (_toUnicode?.Text(code) is { } text) return text;
        if (_cidAsMacGlyph)
            return _encoding.Cid(code) is int cid and > 0 and < 258 ? GlyphNames.ToUnicode(MacGlyphOrder.Names[cid]) : null;
        return _toUnicodeByCid?.Cid(code) is int u and > 0 and <= 0xFFFF && !char.IsSurrogate((char)u) ? ((char)u).ToString() : null;
    }

    private static int MapUnicode(TrueTypeFont tt, int unicode)
    {
        int g = 0;
        if (unicode > 0xFFFF && tt.HasCmap(3, 10)) g = tt.MapCharacter(3, 10, unicode);
        if (g <= 0 && tt.HasCmap(3, 1)) g = tt.MapCharacter(3, 1, unicode);
        if (g <= 0 && tt.HasCmap(0, 3)) g = tt.MapCharacter(0, 3, unicode);
        return Math.Max(g, 0);
    }

    /// <summary>UTF-16 big-endian: two bytes, or four for a surrogate pair. A lone byte at the end is its own code.</summary>
    private static uint ReadUnicode(ReadOnlySpan<byte> text, ref int position, out int length)
    {
        if (text.Length - position < 2)
        {
            length = 1;
            return text[position++];
        }
        uint unit = (uint)(text[position] << 8 | text[position + 1]);
        if (unit is >= 0xD800 and <= 0xDBFF && text.Length - position >= 4)
        {
            uint low = (uint)(text[position + 2] << 8 | text[position + 3]);
            if (low is >= 0xDC00 and <= 0xDFFF)
            {
                position += 4;
                length = 4;
                return 0x10000 + ((unit - 0xD800) << 10) + (low - 0xDC00);
            }
        }
        position += 2;
        length = 2;
        return unit;
    }

    // ---------------- building ----------------

    public static Type0Font Create(PdfDictionary font, IPdfResolver r, bool loadProgram)
    {
        var (encoding, unicodeEncoding) = ReadEncoding(font, r);

        PdfDictionary? cidFont = null;
        if (font.GetArray(r, "DescendantFonts") is { Count: > 0 } descendants)
            cidFont = r.Resolve(descendants[0]) as PdfDictionary;
        cidFont ??= font.GetDictionary(r, "DescendantFonts"); // some writers drop the array

        bool type2 = cidFont?.GetName(r, "Subtype") == "CIDFontType2";
        var descriptor = cidFont?.GetDictionary(r, "FontDescriptor");
        FontProgram? program = loadProgram && descriptor is not null ? SimpleFont.OpenProgram(descriptor, r) : null;

        byte[]? cidToGid = null;
        if (type2 && cidFont is not null && r.Resolve(cidFont.GetRaw("CIDToGIDMap")) is PdfStream)
            cidToGid = PdfFontFactory.StreamBytes(cidFont, r, "CIDToGIDMap", out _);

        double dw = Finite(cidFont?.GetNumber(r, "DW"), 1000);
        var widths = new Metrics<double>(dw);
        var vertical = new Metrics<(double, double, double)>(default);
        double w1 = -1000, vy = 880;
        if (cidFont is not null)
        {
            if (cidFont.GetArray(r, "W") is { } w) ReadW(w, r, widths, 1, values => values[0]);
            if (cidFont.GetArray(r, "DW2") is { Count: >= 2 } dw2)
            {
                vy = PdfFontFactory.Number(r, dw2[0]) ?? vy;
                w1 = PdfFontFactory.Number(r, dw2[1]) ?? w1;
            }
            if (cidFont.GetArray(r, "W2") is { } w2) ReadW(w2, r, vertical, 3, values => (values[0], values[1], values[2]));
        }
        var toUnicode = PdfFontFactory.ReadToUnicode(font, r);
        var toUnicodeByCid = toUnicode is null ? ReadCidToUnicode(font, r) : null;
        var info = cidFont?.GetDictionary(r, "CIDSystemInfo");
        string? registry = info is null ? null : Text(info, r, "Registry"), ordering = info is null ? null : Text(info, r, "Ordering");

        // A font left out of the file (9.7.4) with ToUnicode, outside the Adobe CJK collections, is drawn with the
        // substitute outlines the simple fonts use, chosen by its name and flags. So is a CIDFontType2 with no
        // ToUnicode and CIDToGIDMap Identity, whose CIDs are read as glyphs of the standard order (see TextOf).
        // A CJK font, or one with no text to find its glyphs by, stays undrawn.
        bool cidAsMacGlyph = type2 && program is null && toUnicode is null && toUnicodeByCid is null && cidToGid is null;
        FontProgram? substitute = null, reserve = null;
        if (loadProgram && program is null && ((toUnicode ?? toUnicodeByCid) is not null || cidAsMacGlyph) && !unicodeEncoding
            && CidToUnicode.UnicodeCMapName(registry, ordering) is null)
        {
            string? baseFont = cidFont?.GetName(r, "BaseFont") ?? font.GetName(r, "BaseFont");
            int flags = (int)(descriptor?.GetInteger(r, "Flags") ?? 0);
            string stand = SubstituteFonts.For(baseFont, flags, descriptor?.GetNumber(r, "FontWeight"));
            substitute = SubstituteFonts.Open(stand, r.Limits);
            if (substitute is not null) reserve = SubstituteFonts.OpenReserve(stand, r.Limits);
        }

        // An Adobe CJK font left out of the file, drawn with the CJK font the caller gave, if any (see CjkFonts).
        FontProgram? cjk = null;
        if (loadProgram && program is null && !unicodeEncoding && r.CjkFontPath is { } cjkPath)
        {
            string? baseFont = cidFont?.GetName(r, "BaseFont") ?? font.GetName(r, "BaseFont");
            int flags = (int)(descriptor?.GetInteger(r, "Flags") ?? 0);
            bool bold = SubstituteFonts.For(baseFont, flags, descriptor?.GetNumber(r, "FontWeight")).Contains("Bold", StringComparison.Ordinal);
            if (CjkFonts.FaceName(registry, ordering, bold) is { } face) cjk = CjkFonts.Open(cjkPath, face, r.Limits);
        }

        return new Type0Font(encoding, unicodeEncoding, program, type2, cidToGid, widths, vertical, w1, vy, toUnicode)
        {
            _glyphByText = type2 || unicodeEncoding ? null : GlyphsByText(encoding, toUnicode, program),
            _cidText = info is not null ? CidToUnicode.For(registry, ordering, r.Limits) : null,
            _substitute = substitute,
            _reserve = reserve,
            _cjk = cjk,
            _toUnicodeByCid = toUnicodeByCid,
            _cidAsMacGlyph = cidAsMacGlyph && substitute is not null,
        };
    }

    /// <summary>
    /// Some writers give a CID CMap as ToUnicode, the name Identity-H or the stream of the Identity-H resource,
    /// instead of a CMap with text. Decision of ours, as other readers do: the CID it gives a code is taken as
    /// that code's UCS-2 character. Null when ToUnicode is anything else.
    /// </summary>
    private static CMap? ReadCidToUnicode(PdfDictionary font, IPdfResolver r)
    {
        switch (font.Get(r, "ToUnicode"))
        {
            case PdfName { Value: "Identity-H" or "Identity-V" }:
                return CMap.Identity(false);
            case PdfStream:
                if (PdfFontFactory.StreamBytes(font, r, "ToUnicode", out _) is not { } bytes) return null;
                try
                {
                    var map = CMap.Parse(bytes, r.Limits);
                    return !map.HasText && (map.IsIdentity || map.CidEntries().Any()) ? map : null;
                }
                catch (PdfLimitException)
                {
                    return null;
                }
            default:
                return null;
        }
    }

    /// <summary>
    /// A CFF font that is not CID-keyed, in an OpenType wrapper, has no charset to turn a CID into a glyph, so the
    /// CID is taken as the glyph number. Some writers number the CIDs their own way: when, code by code, the
    /// ToUnicode text looked up in the font's Unicode cmap disagrees with that identity more often than it agrees,
    /// the glyphs come from the text. Null when the identity holds or there is nothing to compare.
    /// </summary>
    private static Dictionary<int, int>? GlyphsByText(CMap encoding, CMap? toUnicode, FontProgram? program)
    {
        if (toUnicode is null || program is not { Cff.IsCidFont: false, TrueType: { } tt } || !tt.HasCmap(3, 1)) return null;
        var entries = encoding.IsIdentity
            ? Enumerable.Range(0, Math.Min(program.NumGlyphs, ExpandLimit)).Select(c => ((uint)c, c))
            : encoding.CidEntries();
        var map = new Dictionary<int, int>();
        int agree = 0;
        foreach (var (code, cid) in entries.Take(ExpandLimit))
        {
            // Only one character per code: a ligature's text does not name a single glyph.
            if (toUnicode.Text(code) is not { Length: > 0 } text || !Rune.TryGetRuneAt(text, 0, out var rune)
                || rune.Utf16SequenceLength != text.Length)
                continue;
            int glyph = tt.MapCharacter(3, 1, rune.Value);
            if (glyph <= 0) continue;
            if (glyph == cid) agree++;
            else map.TryAdd(cid, glyph);
        }
        return map.Count > agree ? map : null;
    }

    /// <summary>A string entry as Latin-1 text. Some writers put a name where the string should be.</summary>
    private static string? Text(PdfDictionary d, IPdfResolver r, string key) => r.Resolve(d.GetRaw(key)) switch
    {
        PdfString t => Encoding.Latin1.GetString(t.Bytes.Span),
        PdfName n => n.Value,
        _ => null,
    };

    /// <summary>
    /// The encoding CMap: a predefined name, or an embedded stream (with /UseCMap). An unknown name
    /// falls back to reading UTF-16 when the name says so, else to Identity with the name's writing mode.
    /// </summary>
    private static (CMap, bool Unicode) ReadEncoding(PdfDictionary font, IPdfResolver r)
    {
        switch (font.Get(r, "Encoding"))
        {
            case PdfName name:
                return ByName(name.Value, r.Limits);
            case PdfStream stream:
                try
                {
                    var map = ParseEmbedded(stream, r, depth: 0);
                    if (map is not null && (map.HasCodespaces || map.IsIdentity)) return (map, false);
                }
                catch (PdfLimitException)
                {
                }
                return (CMap.Identity(false), false);
            default:
                return (CMap.Identity(false), false);
        }
    }

    private static (CMap, bool Unicode) ByName(string name, DecodeLimits limits)
    {
        if (CMap.Named(name, limits) is { } known) return (known, false);
        bool vertical = name.EndsWith("-V", StringComparison.Ordinal);
        bool unicode = name.Contains("UCS2", StringComparison.Ordinal) || name.Contains("UTF16", StringComparison.Ordinal);
        return (CMap.Identity(vertical), unicode);
    }

    private static CMap? ParseEmbedded(PdfStream stream, IPdfResolver r, int depth)
    {
        if (depth > 4) return null;
        byte[] data;
        try
        {
            data = r.DecodeStream(stream);
        }
        catch (PdfFormatException)
        {
            return null;
        }
        CMap? parent = stream.Dictionary.Get(r, "UseCMap") switch
        {
            PdfName n => CMap.Named(n.Value, r.Limits),
            PdfStream s => ParseEmbedded(s, r, depth + 1),
            _ => null,
        };
        var map = CMap.Parse(data, r.Limits, parent, n => CMap.Named(n, r.Limits));
        if (stream.Dictionary.GetInteger(r, "WMode") == 1) map.WMode = 1; // the stream entry counts too
        return map;
    }

    /// <summary>
    /// Reads /W or /W2: <c>c [v v ...]</c> gives consecutive CIDs from c, <c>first last v</c> gives one value
    /// to a range. Each value is <paramref name="size"/> numbers. Broken entries are skipped.
    /// </summary>
    private static void ReadW<T>(PdfArray array, IPdfResolver r, Metrics<T> metrics, int size, Func<double[], T> make)
    {
        var items = array.Items;
        var values = new double[size];
        int i = 0, steps = 0;
        while (i < items.Count)
        {
            if ((++steps & 0xFFF) == 0) r.Limits.Cancellation.ThrowIfCancellationRequested();
            if (Cid(r, items[i]) is not int first) { i++; continue; }
            if (i + 1 >= items.Count) break;
            if (r.Resolve(items[i + 1]) is PdfArray list)
            {
                int n = 0;
                for (int k = 0; k + size <= list.Count; k += size)
                {
                    if ((++steps & 0xFFF) == 0) r.Limits.Cancellation.ThrowIfCancellationRequested();
                    if (first + (long)n > int.MaxValue) break;
                    if (ReadValues(r, list, k, values)) metrics.Add(first + n, first + n, make(values));
                    n++; // a broken value keeps its place
                }
                i += 2;
                continue;
            }
            if (Cid(r, items[i + 1]) is int last && ReadValues(r, items, i + 2, values))
            {
                if (last >= first) metrics.Add(first, last, make(values));
                i += 2 + size;
                continue;
            }
            i++;
        }
    }

    private static bool ReadValues(IPdfResolver r, IReadOnlyList<PdfObject> items, int start, double[] values)
    {
        if (start + values.Length > items.Count) return false;
        for (int k = 0; k < values.Length; k++)
            if (PdfFontFactory.Number(r, items[start + k]) is double v) values[k] = v;
            else return false;
        return true;
    }

    private static bool ReadValues(IPdfResolver r, PdfArray list, int start, double[] values) => ReadValues(r, list.Items, start, values);

    private static int? Cid(IPdfResolver r, PdfObject item) =>
        PdfFontFactory.Number(r, item) is double d && d >= 0 && d <= int.MaxValue ? (int)d : null;

    private static double Finite(double? value, double fallback) => value is double v && double.IsFinite(v) ? v : fallback;

    /// <summary>
    /// Per-CID values. Short ranges go into a table, long ones stay as ranges. When two entries of W or W2 give
    /// the same CID, the first one written wins, wherever it is kept. Choice of ours: the standard does not say
    /// which one counts (9.7.4.3).
    /// </summary>
    private sealed class Metrics<T>(T defaultValue)
    {
        private readonly Dictionary<int, (T Value, int Order)> _single = [];
        private readonly List<(int Low, int High, T Value, int Order)> _ranges = [];
        private int _order;

        public T Default => defaultValue;

        public void Add(int low, int high, T value)
        {
            int order = _order++;
            if (high - (long)low < ExpandLimit && _single.Count < CMap.MaxEntries)
            {
                for (int c = low; c <= high && c >= low; c++) _single.TryAdd(c, (value, order));
                return;
            }
            if (_ranges.Count < ExpandLimit) _ranges.Add((low, high, value, order));
        }

        public bool TryGet(int cid, out T value)
        {
            bool found = _single.TryGetValue(cid, out var single);
            value = found ? single.Value : defaultValue;
            foreach (var range in _ranges)
                if (cid >= range.Low && cid <= range.High)
                {
                    // The ranges are in the order they were written: the first that holds the CID is the earliest.
                    if (!found || range.Order < single.Order) value = range.Value;
                    return true;
                }
            return found;
        }

        public T Get(int cid) => TryGet(cid, out var v) ? v : defaultValue;
    }
}
