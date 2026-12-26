using System.Globalization;

namespace MotorPdf.Codecs.Fonts;

/// <summary>
/// The metrics of the 14 standard fonts of ISO 32000-2 9.6.2.2, from the Adobe AFM files. A simple font that names one
/// of them and brings no program and no /Widths takes its widths, flags and built-in encoding from here.
/// </summary>
internal sealed class StandardFontMetrics
{
    private readonly Dictionary<string, int> _widths;

    internal StandardFontMetrics(string name, int flags, double[] bbox, double italicAngle, double ascent, double descent,
        double capHeight, double xHeight, double stemV, Dictionary<string, int> widths, string?[] encoding)
    {
        Name = name;
        Flags = flags;
        FontBBox = bbox;
        ItalicAngle = italicAngle;
        Ascent = ascent;
        Descent = descent;
        CapHeight = capHeight;
        XHeight = xHeight;
        StemV = stemV;
        _widths = widths;
        BuiltInEncoding = encoding;
    }

    /// <summary>One of the 14 names, such as Helvetica-Bold.</summary>
    public string Name { get; }

    /// <summary>The font descriptor flags (9.8.2): FixedPitch, Serif, Symbolic or Nonsymbolic, Italic.</summary>
    public int Flags { get; }

    public bool IsSymbolic => (Flags & 4) != 0;

    /// <summary>Left, bottom, right, top in 1/1000 em.</summary>
    public IReadOnlyList<double> FontBBox { get; }

    public double ItalicAngle { get; }
    public double Ascent { get; }
    public double Descent { get; }
    public double CapHeight { get; }
    public double XHeight { get; }
    public double StemV { get; }

    /// <summary>Glyph name per code: StandardEncoding for the text fonts, the font's own codes for Symbol and ZapfDingbats.</summary>
    public string?[] BuiltInEncoding { get; }

    /// <summary>The number of glyphs in the AFM file.</summary>
    public int GlyphCount => _widths.Count;

    /// <summary>The advance of a glyph in 1/1000 em, or null when the font has no glyph of that name.</summary>
    public double? Width(string? glyphName) =>
        glyphName is not null && _widths.TryGetValue(glyphName, out int w) ? w : null;
}

internal static partial class StandardFonts
{
    private sealed record RawMetrics(string Name, int Flags, int Left, int Bottom, int Right, int Top, double ItalicAngle,
        int Ascent, int Descent, int CapHeight, int XHeight, int StemV, string Glyphs);

    private static readonly Lock s_lock = new();
    private static readonly StandardFontMetrics?[] s_built = new StandardFontMetrics?[14];
    private static Dictionary<string, string>? s_dingbatsText;

    /// <summary>The 14 names in the order of the AFM table.</summary>
    public static IEnumerable<string> Names => s_raw.Select(f => f.Name);

    /// <summary>
    /// The standard font a /BaseFont name stands for, or null. Accepts the 14 names, a subset tag (ABCDEF+), and the
    /// alternative names that readers have long accepted for them: Arial, TimesNewRoman and CourierNew, with
    /// ",Bold", ",Italic", ",BoldItalic" or the PostScript names of those fonts (ArialMT, Arial-BoldMT and so on).
    /// </summary>
    public static StandardFontMetrics? Find(string? baseFont)
    {
        string? name = StandardName(baseFont);
        if (name is null) return null;
        int index = Array.FindIndex(s_raw, f => f.Name == name);
        if (index < 0) return null;
        lock (s_lock)
        {
            return s_built[index] ??= Build(s_raw[index]);
        }
    }

    /// <summary>The name of the standard font a /BaseFont name stands for, or null.</summary>
    public static string? StandardName(string? baseFont)
    {
        if (string.IsNullOrEmpty(baseFont)) return null;
        string name = baseFont;
        int plus = name.IndexOf('+');
        if (plus == 6) name = name[(plus + 1)..];
        name = name.Replace(" ", "", StringComparison.Ordinal);
        if (Array.Exists(s_raw, f => f.Name == name)) return name;

        // Split into family and style at the first comma or hyphen.
        int cut = name.IndexOfAny([',', '-']);
        string family = cut >= 0 ? name[..cut] : name;
        string style = cut >= 0 ? name[(cut + 1)..] : "";
        if (family.EndsWith("MT", StringComparison.Ordinal)) family = family[..^2];
        if (style.EndsWith("MT", StringComparison.Ordinal)) style = style[..^2];
        if (family.EndsWith("PS", StringComparison.Ordinal)) family = family[..^2];

        string? baseFamily = family switch
        {
            "Arial" or "Helvetica" => "Helvetica",
            "TimesNewRoman" or "Times" => "Times",
            "CourierNew" or "Courier" => "Courier",
            "Symbol" when style.Length == 0 => "Symbol",
            "ZapfDingbats" when style.Length == 0 => "ZapfDingbats",
            _ => null,
        };
        if (baseFamily is null || baseFamily is "Symbol" or "ZapfDingbats") return baseFamily;

        bool bold = style.Contains("Bold", StringComparison.Ordinal);
        bool italic = style.Contains("Italic", StringComparison.Ordinal) || style.Contains("Oblique", StringComparison.Ordinal);
        if (!bold && !italic && style.Length > 0 && style is not ("Roman" or "Regular" or "Normal")) return null;
        string slanted = baseFamily == "Times" ? "Italic" : "Oblique";
        return (bold, italic) switch
        {
            (false, false) => baseFamily == "Times" ? "Times-Roman" : baseFamily,
            (true, false) => baseFamily + "-Bold",
            (false, true) => baseFamily + "-" + slanted,
            (true, true) => baseFamily + "-Bold" + slanted,
        };
    }

    /// <summary>The Unicode text of a ZapfDingbats glyph name (a1 to a191), or null.</summary>
    public static string? DingbatsText(string? glyphName)
    {
        if (glyphName is null) return null;
        Dictionary<string, string> map;
        lock (s_lock)
        {
            map = s_dingbatsText ??= BuildDingbats();
        }
        return map.GetValueOrDefault(glyphName);
    }

    private static Dictionary<string, string> BuildDingbats() =>
        s_dingbats.ToDictionary(d => d.Name, d => char.ConvertFromUtf32(d.Unicode), StringComparer.Ordinal);

    private static StandardFontMetrics Build(RawMetrics raw)
    {
        var widths = new Dictionary<string, int>(StringComparer.Ordinal);
        var encoding = new string?[256];
        foreach (var entry in raw.Glyphs.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split(',', 3);
            int code = int.Parse(parts[0], CultureInfo.InvariantCulture);
            int width = int.Parse(parts[1], CultureInfo.InvariantCulture);
            string glyph = parts[2];
            widths.TryAdd(glyph, width);
            if (code is >= 0 and < 256) encoding[code] = glyph;
        }
        return new StandardFontMetrics(raw.Name, raw.Flags, [raw.Left, raw.Bottom, raw.Right, raw.Top], raw.ItalicAngle,
            raw.Ascent, raw.Descent, raw.CapHeight, raw.XHeight, raw.StemV, widths, encoding);
    }
}
