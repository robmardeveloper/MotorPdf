namespace MotorPdf.Codecs.Fonts;

/// <summary>
/// Outlines to draw a simple font that has no program of its own (ISO 32000-2 9.6.2.2 and 9.8): the 14
/// standard fonts and any other font left out of the file. TeX Gyre Heros, Termes and Cursor (GUST Font
/// License) stand in for Helvetica, Times and Courier, and the Foxit Symbol and Dingbats fonts from PDFium
/// (BSD-3-Clause) stand in for Symbol and ZapfDingbats. See THIRD-PARTY-NOTICES.md.
/// <para>
/// The files are embedded whole and unchanged, one resource each. A file is read the first time a font asks
/// for it and its bytes are kept for the life of the process. Each font opens its own program over those
/// bytes with the limits of its document.
/// </para>
/// </summary>
internal static class SubstituteFonts
{
    private const int FixedPitchFlag = 1 << 0;
    private const int SerifFlag = 1 << 1;
    private const int ItalicFlag = 1 << 6;
    private const int ForceBoldFlag = 1 << 18;

    private static readonly Dictionary<string, string> s_files = new(StringComparer.Ordinal)
    {
        ["Helvetica"] = "texgyreheros-regular.otf",
        ["Helvetica-Bold"] = "texgyreheros-bold.otf",
        ["Helvetica-Oblique"] = "texgyreheros-italic.otf",
        ["Helvetica-BoldOblique"] = "texgyreheros-bolditalic.otf",
        ["Times-Roman"] = "texgyretermes-regular.otf",
        ["Times-Bold"] = "texgyretermes-bold.otf",
        ["Times-Italic"] = "texgyretermes-italic.otf",
        ["Times-BoldItalic"] = "texgyretermes-bolditalic.otf",
        ["Courier"] = "texgyrecursor-regular.otf",
        ["Courier-Bold"] = "texgyrecursor-bold.otf",
        ["Courier-Oblique"] = "texgyrecursor-italic.otf",
        ["Courier-BoldOblique"] = "texgyrecursor-bolditalic.otf",
        ["Symbol"] = "FoxitSymbol.cff",
        ["ZapfDingbats"] = "FoxitDingbats.cff",
    };

    /// <summary>
    /// Liberation Sans 2.1.5 (SIL Open Font License 1.1), whole and unchanged: a reserve for the characters the
    /// TeX Gyre fonts lack, such as Cyrillic and Greek. It never draws a character the first substitute has.
    /// </summary>
    private const string ReserveRegular = "LiberationSans-Regular.ttf", ReserveBold = "LiberationSans-Bold.ttf";

    /// <summary>The reserve outlines for a substitute: bold when the standard font chosen is bold.</summary>
    public static FontProgram? OpenReserve(string standardName, DecodeLimits limits) =>
        OpenFile(standardName.Contains("Bold", StringComparison.Ordinal) ? ReserveBold : ReserveRegular, limits);

    private static readonly Dictionary<string, byte[]?> s_bytes = new(StringComparer.Ordinal);
    private static readonly Lock s_lock = new();

    /// <summary>The embedded file that draws this standard font, or null.</summary>
    public static string? FileFor(string? standardName) =>
        standardName is not null && s_files.TryGetValue(standardName, out var file) ? file : null;

    /// <summary>
    /// The standard font whose outlines stand in for a font with no program. A standard name (or one of its
    /// aliases, such as Arial,Bold) gives itself. Any other font gets Courier when it is fixed pitch, Times
    /// when it has serifs, and Helvetica otherwise, bold and italic as its descriptor and name say.
    /// </summary>
    public static string For(string? baseFont, int flags, double? fontWeight)
    {
        if (StandardFonts.StandardName(baseFont) is { } standard) return standard;

        string name = StripSubset(baseFont ?? "");
        bool bold = (flags & ForceBoldFlag) != 0 || fontWeight >= 600
            || Has(name, "Bold") || Has(name, "Black") || Has(name, "Heavy") || Has(name, "Semibold") || Has(name, "Demi");
        bool italic = (flags & ItalicFlag) != 0 || Has(name, "Italic") || Has(name, "Oblique");

        if ((flags & FixedPitchFlag) != 0) return WithStyle("Courier", "Courier", bold, italic, "Oblique");
        if ((flags & SerifFlag) != 0) return WithStyle("Times", "Times-Roman", bold, italic, "Italic");
        return WithStyle("Helvetica", "Helvetica", bold, italic, "Oblique");
    }

    private static string WithStyle(string family, string regular, bool bold, bool italic, string slant) =>
        bold || italic ? family + "-" + (bold ? "Bold" : "") + (italic ? slant : "") : regular;

    private static bool Has(string name, string word) => name.Contains(word, StringComparison.OrdinalIgnoreCase);

    private static string StripSubset(string name) =>
        name.Length > 7 && name[6] == '+' && !name.AsSpan(0, 6).ContainsAnyExceptInRange('A', 'Z') ? name[7..] : name;

    /// <summary>The program for this standard font, opened with the limits of the document, or null.</summary>
    public static FontProgram? Open(string standardName, DecodeLimits limits)
    {
        return FileFor(standardName) is { } file ? OpenFile(file, limits) : null;
    }

    private static FontProgram? OpenFile(string file, DecodeLimits limits)
    {
        if (Bytes(file) is not { } bytes) return null;
        try
        {
            return FontProgram.Open(bytes, limits);
        }
        catch (PdfFormatException) { }
        catch (PdfLimitException) { }
        return null;
    }

    /// <summary>The bytes of an embedded file, read once.</summary>
    internal static byte[]? Bytes(string file)
    {
        lock (s_lock)
        {
            if (s_bytes.TryGetValue(file, out var cached)) return cached;
        }
        byte[]? bytes = null;
        using (var stream = typeof(SubstituteFonts).Assembly.GetManifestResourceStream("MotorPdf.Codecs.Substitutes." + file))
        {
            if (stream is not null)
            {
                bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
            }
        }
        lock (s_lock)
        {
            return s_bytes.TryAdd(file, bytes) ? bytes : s_bytes[file];
        }
    }
}
