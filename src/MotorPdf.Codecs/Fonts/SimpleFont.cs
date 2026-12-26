using MotorPdf.Codecs.Fonts.CMaps;

namespace MotorPdf.Codecs.Fonts;

/// <summary>
/// A simple font (Type1, MMType1, TrueType): one byte per code, 256 codes, each mapped once to a glyph
/// when the font is built. Widths come from /Widths, else from the font program, else from the Adobe metrics
/// when the font is one of the 14 standard fonts, else /MissingWidth, else (a font with no program) the metrics
/// of the standard font that stands in for it. A font with no program of its own is drawn with substitute outlines
/// (<see cref="SubstituteFonts"/>), but its widths never come from those outlines. A substitute glyph wider than
/// the font's own width is squeezed to fit it, never stretched, unless the font is one of the 14 standard fonts.
/// </summary>
internal sealed class SimpleFont : IPdfFont
{
    private const int SymbolicFlag = 1 << 2;
    private const int NonsymbolicFlag = 1 << 5;

    private readonly int[] _glyphs;          // glyph per code, -1 when there is no program
    private readonly double[] _widths;       // advance per code in 1/1000 em
    private readonly string?[] _names;       // glyph name per code from the encoding, for ToUnicode
    private readonly CMap? _toUnicode;
    private readonly FontProgram? _program;
    private bool _dingbats;                  // ZapfDingbats: its glyph names a1 to a191 are not in the Adobe Glyph List
    private (int Glyph, double Scale)[]? _squeezed;   // per code, a substitute glyph squeezed to the width, see Squeeze

    // Squeezed glyphs get the id SqueezeBase + code, well above the 65,535 glyphs a font can have, so each code
    // keeps its own outline whatever glyph it shares with other codes.
    private const int SqueezeBase = 1 << 24;

    public static SimpleFont Empty { get; } = new(Enumerable.Repeat(-1, 256).ToArray(), new double[256], new string?[256], null, null);

    private SimpleFont(int[] glyphs, double[] widths, string?[] names, CMap? toUnicode, FontProgram? program)
    {
        _glyphs = glyphs;
        _widths = widths;
        _names = names;
        _toUnicode = toUnicode;
        _program = program;
    }

    public Matrix FontMatrix { get; } = new(0.001, 0, 0, 0.001, 0, 0);
    public bool IsVertical => false;
    public PdfStream? GetType3Procedure(int code) => null;
    public PdfDictionary? Type3Resources => null;

    public GlyphRun ReadGlyph(ReadOnlySpan<byte> text, ref int position)
    {
        if (position < 0 || position >= text.Length)
        {
            position++;
            return new GlyphRun(0, -1, 0, 0, false);
        }
        int code = text[position++];
        return new GlyphRun(code, _glyphs[code], _widths[code] / 1000, 0, code == 32);
    }

    public void WriteOutline(int glyphId, IPathSink sink)
    {
        if (_program is null || glyphId < 0) return;
        if (glyphId >= SqueezeBase)
        {
            if (_squeezed is null || glyphId - SqueezeBase > 255) return;
            var (glyph, scale) = _squeezed[glyphId - SqueezeBase];
            (glyphId, sink) = (glyph, new SqueezedSink(sink, scale));
        }
        try
        {
            _program.WriteOutline(glyphId, sink);
        }
        catch (PdfLimitException)
        {
            // A glyph too deep or too costly to draw is left empty.
        }
        catch (PdfFormatException)
        {
        }
    }

    public string? ToUnicode(int code)
    {
        if (code is < 0 or > 255) return null;
        return _toUnicode?.Text((uint)code)
            ?? (_dingbats ? StandardFonts.DingbatsText(_names[code]) : null)
            ?? GlyphNames.ToUnicode(_names[code]);
    }

    // ---------------- building ----------------

    public static SimpleFont Create(PdfDictionary font, IPdfResolver r) => Build(font, r, loadProgram: true);

    /// <summary>The same font with no program: widths and ToUnicode only. Used when the program is broken.</summary>
    public static SimpleFont CreateWithoutProgram(PdfDictionary font, IPdfResolver r) => Build(font, r, loadProgram: false);

    private static SimpleFont Build(PdfDictionary font, IPdfResolver r, bool loadProgram)
    {
        var descriptor = font.GetDictionary(r, "FontDescriptor");
        FontProgram? program = loadProgram && descriptor is not null ? OpenProgram(descriptor, r) : null;

        // One of the 14 standard fonts with no program of its own (9.6.2.2): the Adobe metrics stand in for it.
        string? baseFont = font.GetName(r, "BaseFont");
        var standard = program is null ? StandardFonts.Find(baseFont) : null;
        int flags = (int)(descriptor?.GetInteger(r, "Flags") ?? standard?.Flags ?? 0);
        bool symbolic = (flags & SymbolicFlag) != 0 && (flags & NonsymbolicFlag) == 0;

        var encoding = ReadEncoding(font, r, out bool hasBaseEncoding);

        // Glyph names per code: Differences always, the base encoding when given, else StandardEncoding for
        // nonsymbolic fonts that have no encoding of their own.
        var cff = program?.Cff;
        var type1 = program?.Type1;
        var builtIn = cff is { IsCidFont: false } ? cff.BuiltInEncoding : type1?.BuiltInEncoding;
        var names = new string?[256];
        for (int c = 0; c < 256; c++)
        {
            names[c] = encoding[c];
            if (names[c] is not null || hasBaseEncoding) continue;
            if (standard is not null) names[c] = standard.BuiltInEncoding[c];
            else if (builtIn is null && !symbolic) names[c] = Encodings.Standard[c];
        }

        // A TrueType program whose cmap maps none of the 256 codes to a glyph (a damaged cmap, say) can draw nothing,
        // so it is treated as missing and the substitute draws the text. Widths still come from the font dictionary.
        if (program is { Cff: null, Type1: null, TrueType: { } mapless } && (mapless.CmapSubtables.Any() || mapless.CmapDamaged)
            && !MapsAnyCode(program, names, symbolic))
            program = null;

        // No program of its own: substitute outlines (9.6.2.2, 9.8). A code the substitute has no glyph for
        // draws nothing rather than its .notdef box.
        string? stand = program is null ? SubstituteFonts.For(baseFont, flags, descriptor?.GetNumber(r, "FontWeight")) : null;
        var outlines = program ?? SubstituteFonts.Open(stand!, r.Limits);
        var glyphs = new int[256];
        for (int c = 0; c < 256; c++)
        {
            glyphs[c] = outlines is null ? -1 : MapCode(outlines, c, names[c], builtIn, symbolic);
            if (program is null && glyphs[c] == 0) glyphs[c] = -1;
        }

        // Names for ToUnicode when the encoding gave none: the font's own glyph names.
        // CFF charset, Type 1 CharStrings, or the TrueType post table.
        Func<int, string?>? glyphName = cff is { IsCidFont: false } ? cff.GlyphName
            : type1 is not null ? type1.GlyphName
            : cff is null && program?.TrueType is { } ttf ? ttf.GlyphName
            : null;
        if (glyphName is not null)
            for (int c = 0; c < 256; c++)
                names[c] ??= glyphs[c] > 0 ? glyphName(glyphs[c]) : null;

        // Still no name, but the TrueType (1,0) cmap gives this code the glyph drawn: the code is the glyph's character
        // code. Symbolic subsets with no encoding, no ToUnicode and no post names come this way. Read as WinAnsi, not
        // Mac Roman: the subsetters that write these fonts copy the Windows codes into (1,0) (0x96 is the en dash there,
        // which Mac Roman would read as ñ), and from 32 to 126 the two are the same.
        if (cff is null && program?.TrueType is { } tt && tt.HasCmap(1, 0))
            for (int c = 0; c < 256; c++)
                if (names[c] is null && glyphs[c] > 0 && tt.MapCharacter(1, 0, c) == glyphs[c])
                    names[c] = Encodings.WinAnsi[c];

        // A font with no program that is not a standard font and gives no width at all (no /Widths and no
        // /MissingWidth), such as a bare Tahoma, takes the Adobe metrics of the standard font that stands in for
        // it, as Poppler does. Without them every glyph would advance by 0 and the text would pile up in one place.
        bool noWidthGiven = font.GetArray(r, "Widths") is null && descriptor?.GetNumber(r, "MissingWidth") is null;
        var metrics = standard ?? (stand is not null && noWidthGiven ? StandardFonts.Find(stand) : null);
        var widths = ReadWidths(font, descriptor, r, program, glyphs, metrics, names);
        return new SimpleFont(glyphs, widths, names, PdfFontFactory.ReadToUnicode(font, r), outlines)
        {
            _dingbats = StandardFonts.StandardName(baseFont) == "ZapfDingbats",
            _squeezed = program is null && standard is null && outlines is not null ? Squeeze(outlines, glyphs, widths) : null,
        };
    }

    /// <summary>
    /// A substitute glyph that is wider than the font's own width (a narrow font such as Arial Narrow drawn with
    /// Helvetica) would run into the next one. Like MuPDF, it is squeezed sideways to that width, from its origin.
    /// Not for the 14 standard fonts and their aliases (Arial, TimesNewRoman, CourierNew): the substitute is that
    /// very font, so a narrower width is the writer's spacing, not a narrower design. Some writers give a small
    /// width and make up the rest with character spacing (Tc), and squeezing would leave the letters thin and
    /// apart. MuPDF does the same, Poppler squeezes them too. Decision of ours: only squeezed, never stretched, and
    /// a width of 0 leaves the glyph as it is.
    /// The squeezed codes get the glyph id SqueezeBase + code. Null when no glyph needs it.
    /// </summary>
    private static (int, double)[]? Squeeze(FontProgram outlines, int[] glyphs, double[] widths)
    {
        (int, double)[]? squeezed = null;
        for (int c = 0; c < 256; c++)
        {
            if (glyphs[c] <= 0 || !(widths[c] > 0) || outlines.GetAdvance(glyphs[c]) is not double advance) continue;
            if (!double.IsFinite(advance) || widths[c] >= advance - 0.5) continue;   // half a unit of rounding is no squeeze
            squeezed ??= new (int, double)[256];
            squeezed[c] = (glyphs[c], widths[c] / advance);
            glyphs[c] = SqueezeBase + c;
        }
        return squeezed;
    }

    /// <summary>Scales the x coordinates of an outline on its way to another sink.</summary>
    private sealed class SqueezedSink(IPathSink inner, double scale) : IPathSink
    {
        public void MoveTo(double x, double y) => inner.MoveTo(x * scale, y);
        public void LineTo(double x, double y) => inner.LineTo(x * scale, y);
        public void CubicTo(double x1, double y1, double x2, double y2, double x3, double y3) =>
            inner.CubicTo(x1 * scale, y1, x2 * scale, y2, x3 * scale, y3);
        public void Close() => inner.Close();
    }

    internal static FontProgram? OpenProgram(PdfDictionary descriptor, IPdfResolver r)
    {
        foreach (var key in (ReadOnlySpan<string>)["FontFile2", "FontFile3", "FontFile"])
        {
            var bytes = PdfFontFactory.StreamBytes(descriptor, r, key, out _);
            if (bytes is null) continue;
            try
            {
                return FontProgram.Open(bytes, r.Limits);
            }
            catch (PdfFormatException) { }
            catch (PdfLimitException) { }
        }
        return null;
    }

    /// <summary>Glyph name per code from /Encoding: a name, or a dictionary with /BaseEncoding and /Differences.</summary>
    internal static string?[] ReadEncoding(PdfDictionary font, IPdfResolver r, out bool hasBase)
    {
        var names = new string?[256];
        hasBase = false;
        var value = font.Get(r, "Encoding");
        string? baseName = value switch
        {
            PdfName n => n.Value,
            PdfDictionary d => d.GetName(r, "BaseEncoding"),
            _ => null,
        };
        if (Encodings.ByName(baseName) is { } table)
        {
            table.CopyTo(names, 0);
            hasBase = true;
        }
        if (value is PdfDictionary dict && dict.GetArray(r, "Differences") is { } differences)
        {
            int code = -1;
            foreach (var item in differences.Items)
            {
                switch (r.Resolve(item))
                {
                    case PdfInteger i:
                        code = i.Value is >= 0 and <= 255 ? (int)i.Value : -1;
                        break;
                    case PdfName n when code is >= 0 and <= 255:
                        names[code++] = n.Value;
                        break;
                    case PdfName:
                        break;
                }
            }
        }
        return names;
    }

    /// <summary>
    /// The glyph for a code, following ISO 32000-2 9.6.5: by name in CFF and Type 1 fonts, through the cmap
    /// subtables in TrueType fonts. 0 (.notdef) when nothing matches.
    /// </summary>
    private static int MapCode(FontProgram program, int code, string? name, int[]? builtIn, bool symbolic)
    {
        if (program.Cff is { } cff)
        {
            if (cff.IsCidFont) return code < cff.NumGlyphs ? cff.GlyphIdForCid(code) : 0;
            int g = name is not null ? cff.GlyphIdForName(name) : 0;
            if (g <= 0 && builtIn is not null) g = builtIn[code];
            if (g <= 0 && name is not null && program.TrueType is { } otf) g = ByUnicode(otf, name);
            return Math.Max(g, 0);
        }
        if (program.Type1 is { } t1)
        {
            int g = name is not null ? t1.GlyphIdForName(name) : 0;
            if (g <= 0 && builtIn is not null) g = builtIn[code];
            return Math.Max(g, 0);
        }
        if (program.TrueType is not { } tt) return 0;

        int gid = 0;
        if (name is not null && tt.HasCmap(3, 1)) gid = ByUnicode(tt, name);
        // Without a (3,1) subtable a Unicode one (platform 0) stands in for it.
        else if (name is not null && GlyphNames.ToUnicode(name) is { Length: > 0 } u) gid = ByPlatform0(tt, u.ConvertToUtf32Safe());
        if (gid == 0 && tt.HasCmap(3, 0))
        {
            foreach (int prefix in (ReadOnlySpan<int>)[0, 0xF000, 0xF100, 0xF200])
                if ((gid = tt.MapCharacter(3, 0, prefix | code)) > 0) break;
        }
        if (gid == 0 && tt.HasCmap(1, 0))
        {
            int mac = name is not null && !symbolic && MacRomanCode(name) is int m ? m : code;
            gid = tt.MapCharacter(1, 0, mac);
        }
        if (gid == 0 && name is not null) gid = Math.Max(tt.GlyphIdForName(name), 0); // the post table names, 9.6.5.4
        if (gid == 0 && name is null && tt.HasCmap(3, 1)) gid = tt.MapCharacter(3, 1, code);
        if (gid == 0) gid = ByPlatform0(tt, code); // a Unicode-only cmap that maps the codes themselves
        if (gid == 0 && !tt.CmapSubtables.Any() && !tt.CmapDamaged && code < tt.NumGlyphs) gid = code;
        return Math.Max(gid, 0);
    }

    private static bool MapsAnyCode(FontProgram program, string?[] names, bool symbolic)
    {
        for (int c = 0; c < 256; c++)
            if (MapCode(program, c, names[c], null, symbolic) > 0) return true;
        return false;
    }

    private static int ByUnicode(TrueTypeFont tt, string name) =>
        GlyphNames.ToUnicode(name) is { } u && u.Length > 0
            ? Math.Max(tt.MapCharacter(3, 1, u.ConvertToUtf32Safe()), 0)
            : 0;

    private static int ByPlatform0(TrueTypeFont tt, int character)
    {
        foreach (var (platform, encoding) in tt.CmapSubtables)
            if (platform == 0 && tt.MapCharacter(0, encoding, character) is > 0 and var g) return g;
        return 0;
    }

    private static Dictionary<string, int>? s_macRoman;

    private static int? MacRomanCode(string name)
    {
        var map = s_macRoman ??= BuildMacRoman();
        return map.TryGetValue(name, out int code) ? code : null;
    }

    private static Dictionary<string, int> BuildMacRoman()
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int c = 0; c < 256; c++)
            if (Encodings.MacRoman[c] is { } n) map.TryAdd(n, c);
        // The Mac OS encoding of Table 115 differs from MacRomanEncoding: Euro takes 219 and apple is 240.
        // currency keeps 219 too, which the table no longer lists, so an older font still finds its glyph.
        map["Euro"] = 219;
        map["apple"] = 240;
        return map;
    }

    private static double[] ReadWidths(PdfDictionary font, PdfDictionary? descriptor, IPdfResolver r, FontProgram? program,
        int[] glyphs, StandardFontMetrics? standard, string?[] names)
    {
        double missing = descriptor?.GetNumber(r, "MissingWidth") ?? 0;
        if (!double.IsFinite(missing)) missing = 0;
        var widths = new double[256];
        var array = font.GetArray(r, "Widths");
        long first = font.GetInteger(r, "FirstChar") ?? 0;
        for (int c = 0; c < 256; c++)
        {
            double? w = null;
            long index = c - first;
            if (array is not null && index >= 0 && index < array.Count) w = PdfFontFactory.Number(r, array[(int)index]);
            if (w is null && array is null && program is not null && glyphs[c] >= 0)  // never the substitute's advance
                w = program.GetAdvance(glyphs[c]);
            if (w is null && array is null && standard is not null)
            {
                w = standard.Width(names[c]);
                // Differences can put .notdef where the font has a glyph, as in [32 /.notdef]. It draws nothing,
                // but like Poppler and MuPDF the code keeps the advance of the font's own glyph there, so a space
                // still separates the words.
                if (w is null && names[c] == ".notdef") w = standard.Width(standard.BuiltInEncoding[c]);
            }
            widths[c] = w ?? missing;
        }
        return widths;
    }
}

internal static class CharExtensions
{
    /// <summary>The first code point of a string, joining a surrogate pair. 0 for an empty string.</summary>
    public static int ConvertToUtf32Safe(this string s) =>
        s.Length == 0 ? 0 : char.IsHighSurrogate(s[0]) && s.Length > 1 && char.IsLowSurrogate(s[1]) ? char.ConvertToUtf32(s[0], s[1]) : s[0];
}
