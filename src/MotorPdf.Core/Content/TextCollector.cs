namespace MotorPdf.Core.Content;

/// <summary>
/// One glyph shown on a page, as text extraction sees it. Positions are in the coordinates of the device the page
/// was read on: for text extraction, points of the page as it is shown, with the origin at the top left.
/// </summary>
/// <param name="Text">The Unicode text of the glyph. U+FFFD when the font gives no way to know it.</param>
/// <param name="OriginX">Where the glyph starts on its baseline.</param>
/// <param name="OriginY">Where the glyph starts on its baseline.</param>
/// <param name="EndX">Where the next glyph would start without character or word spacing.</param>
/// <param name="EndY">Where the next glyph would start without character or word spacing.</param>
/// <param name="DirX">The writing direction as a unit vector: left to right, or top to bottom in vertical writing.</param>
/// <param name="DirY">The writing direction as a unit vector.</param>
/// <param name="Size">The font size as it ends up on the page: the height of one em.</param>
/// <param name="Box">The four corners of the glyph cell, from the descent to the ascent of the font.</param>
/// <param name="Font">The font name without the subset prefix, or an empty string.</param>
/// <param name="Invisible">Shown with render mode 3 or 7: it is there for searching and copying, not for the eye.</param>
/// <param name="Mcid">The marked-content identifier on the page it was shown in (14.7.5), or -1.</param>
/// <param name="Annotation">Where in the page's /Annots the annotation it was shown by is, or -1 for the page content.</param>
/// <param name="Stream">
/// The form whose own marked content it was shown in, which the structure tree reaches with an MCR and /Stm, or null.
/// </param>
/// <param name="StreamMcid">Its MCID in <paramref name="Stream"/>, or -1.</param>
/// <param name="Comb">Shown by a comb text field, whose characters sit in cells with gaps that are not spaces.</param>
/// <param name="Artifact">
/// Shown inside marked content tagged /Artifact (14.8.2.2): running heads, page numbers and other things that are not
/// part of the real content. The structure tree can also make a glyph an artifact, which this does not say.
/// </param>
internal readonly record struct TextGlyph(
    string Text,
    double OriginX, double OriginY,
    double EndX, double EndY,
    double DirX, double DirY,
    double Size,
    TextQuad Box,
    string Font,
    bool Invisible,
    int Mcid = -1,
    int Annotation = -1,
    PdfStream? Stream = null,
    int StreamMcid = -1,
    bool Comb = false,
    bool Artifact = false);

/// <summary>Four corners, in order: start of the baseline side, end of it, end of the top side, start of it.</summary>
internal readonly record struct TextQuad(double X0, double Y0, double X1, double Y1, double X2, double Y2, double X3, double Y3)
{
    public double Left => Math.Min(Math.Min(X0, X1), Math.Min(X2, X3));
    public double Right => Math.Max(Math.Max(X0, X1), Math.Max(X2, X3));
    public double Top => Math.Min(Math.Min(Y0, Y1), Math.Min(Y2, Y3));
    public double Bottom => Math.Max(Math.Max(Y0, Y1), Math.Max(Y2, Y3));
}

/// <summary>What the text of a font needs beyond the font object: its name and how high and low its glyphs reach.</summary>
/// <param name="Name">BaseFont without the subset prefix (ABCDEF+), or an empty string.</param>
/// <param name="Ascent">Top of the glyph cell above the baseline, in ems.</param>
/// <param name="Descent">Bottom of the glyph cell, in ems, below zero.</param>
internal sealed record TextFontInfo(string Name, double Ascent, double Descent)
{
    /// <summary>Used when the font dictionary says nothing: most Latin fonts are close to this.</summary>
    public static TextFontInfo Unknown { get; } = new("", 0.8, -0.2);

    /// <summary>Reads the name and the /FontDescriptor ascent and descent, from the descendant font for Type0.</summary>
    public static TextFontInfo Read(PdfDictionary font, PdfFile file)
    {
        string name = font.GetName(file, "BaseFont") ?? "";
        // A subset font is named ABCDEF+Name: six capital letters and a plus.
        if (name.Length > 7 && name[6] == '+' && name.AsSpan(0, 6).IndexOfAnyExceptInRange('A', 'Z') < 0) name = name[7..];

        var descriptorOwner = font;
        if (font.GetName(file, "Subtype") == "Type0" && font.GetArray(file, "DescendantFonts") is { Count: > 0 } descendants
            && file.Resolve(descendants[0]) is PdfDictionary descendant)
        {
            descriptorOwner = descendant;
        }

        double ascent = Unknown.Ascent, descent = Unknown.Descent;
        if (descriptorOwner.GetDictionary(file, "FontDescriptor") is { } descriptor)
        {
            // Glyph units of 1/1000 em. Broken values (zero, the wrong sign, huge) keep the defaults.
            if (descriptor.GetNumber(file, "Ascent") is { } a && a > 0 && a < 3000) ascent = a / 1000;
            if (descriptor.GetNumber(file, "Descent") is { } d && d < 0 && d > -3000) descent = d / 1000;
        }

        return new TextFontInfo(name, ascent, descent);
    }
}

/// <summary>
/// Collects the glyphs of one page in the order the content shows them, up to
/// <see cref="DecodeLimits.MaxTextCharactersPerPage"/> characters. Belongs to one page and one thread.
/// </summary>
/// <param name="maxCharacters">The most characters a page gives.</param>
/// <param name="decodeText">Decodes a PDF text string (7.9.2.2), for ActualText. Without one, only UTF-16BE and Latin-1.</param>
internal sealed class TextCollector(int maxCharacters, Func<ReadOnlyMemory<byte>, string>? decodeText = null)
{
    private readonly Dictionary<IPdfFont, TextFontInfo> _fonts = new(ReferenceEqualityComparer.Instance);
    private int _characters;

    public List<TextGlyph> Glyphs { get; } = [];

    /// <summary>
    /// Images and other areas without text inside a marked-content sequence: the place of an ActualText that the
    /// structure tree gives that sequence. At is how many glyphs came before.
    /// </summary>
    public List<(int Mcid, int At, TextQuad Box)> Areas { get; } = [];

    /// <summary>The annotation whose appearance is being read, as an index into /Annots, or -1 for the page content.</summary>
    public int Annotation { get; set; } = -1;

    /// <summary>Whether an /E in the marked-content properties replaces what it marks, like an ActualText (14.9.5).</summary>
    public bool ExpandAbbreviations { get; init; }

    /// <summary>Set while the annotation being read is a comb text field.</summary>
    public bool Comb { get; set; }

    /// <summary>Set when the character limit cut the text short.</summary>
    public bool Truncated { get; private set; }

    /// <summary>Notes the name and metrics of a font when Tf selects it.</summary>
    public void Remember(IPdfFont font, PdfDictionary dictionary, PdfFile file)
    {
        if (_fonts.ContainsKey(font)) return;
        TextFontInfo info;
        try
        {
            info = TextFontInfo.Read(dictionary, file);
        }
        catch (Exception ex) when (ContentInterpreter.IsRecoverable(ex))
        {
            info = TextFontInfo.Unknown;
        }

        _fonts[font] = info;
    }

    /// <summary>The text of a PDF text string, such as an ActualText.</summary>
    public string DecodeText(ReadOnlyMemory<byte> bytes) => decodeText?.Invoke(bytes) ?? DecodeBasic(bytes.Span);

    private static string DecodeBasic(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF
            ? System.Text.Encoding.BigEndianUnicode.GetString(bytes[2..(2 + (bytes.Length - 2) / 2 * 2)])
            : System.Text.Encoding.Latin1.GetString(bytes);

    /// <summary>Notes an image shown inside the marked-content sequence <paramref name="mcid"/>.</summary>
    public void AddArea(int mcid, in TextQuad box)
    {
        if (!Truncated && Areas.Count < maxCharacters) Areas.Add((mcid, Glyphs.Count, box));
    }

    public TextFontInfo InfoOf(IPdfFont font) => _fonts.GetValueOrDefault(font) ?? TextFontInfo.Unknown;

    /// <summary>Adds a glyph. False once the limit is reached: the rest of the page is not read for text.</summary>
    public bool Add(in TextGlyph glyph)
    {
        if (Truncated) return false;
        if (_characters + glyph.Text.Length > maxCharacters)
        {
            Truncated = true;
            return false;
        }

        _characters += glyph.Text.Length;
        Glyphs.Add(Annotation < 0 ? glyph : glyph with { Annotation = Annotation, Comb = Comb });
        return true;
    }
}
