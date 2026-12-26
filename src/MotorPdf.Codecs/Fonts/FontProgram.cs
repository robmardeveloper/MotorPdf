namespace MotorPdf.Codecs.Fonts;

/// <summary>
/// An embedded font program opened by its content, not by the PDF key it came in (/FontFile2, /FontFile3),
/// because files often put one kind under the other key. TrueType gives <see cref="TrueType"/>, a bare CFF
/// gives <see cref="Cff"/>, and OpenType with CFF outlines gives both: the sfnt tables for cmap and widths,
/// and the CFF table for the outlines. A Type 1 program (FontFile) gives <see cref="Type1"/>.
/// </summary>
internal sealed class FontProgram
{
    public TrueTypeFont? TrueType { get; }
    public CffFont? Cff { get; }
    public Type1Font? Type1 { get; }

    private FontProgram(TrueTypeFont? trueType, CffFont? cff, Type1Font? type1 = null)
    {
        TrueType = trueType;
        Cff = cff;
        Type1 = type1;
    }

    public static FontProgram Open(ReadOnlyMemory<byte> program, DecodeLimits limits)
    {
        var s = program.Span;
        if (s.Length < 4) throw new PdfFormatException("Font program too short.");

        // A bare CFF starts with major version 1 and a header size of at least 4.
        if (s[0] == 1 && s[1] == 0 && s[2] >= 4)
            return new FontProgram(null, CffFont.Parse(program, limits));

        if (Type1Font.LooksLikeType1(s))
            return new FontProgram(null, null, Type1Font.Parse(program, limits));

        var sfnt = TrueTypeFont.Parse(program, limits);
        CffFont? cff = null;
        if (sfnt.Tables.TryGet("CFF ", out int offset, out int length))
            cff = CffFont.Parse(program.Slice(offset, length), limits);
        return new FontProgram(sfnt, cff);
    }

    /// <summary>Writes the outline of a glyph in 1/1000 em from whichever outlines the program has.</summary>
    public bool WriteOutline(int glyphId, IPathSink sink) =>
        Cff?.WriteOutline(glyphId, sink) ?? Type1?.WriteOutline(glyphId, sink) ?? TrueType?.WriteOutline(glyphId, sink) ?? false;

    public int NumGlyphs => Cff?.NumGlyphs ?? Type1?.NumGlyphs ?? TrueType?.NumGlyphs ?? 0;

    /// <summary>Advance width in 1/1000 em from the program, or null.</summary>
    public double? GetAdvance(int glyphId) =>
        Cff?.GetAdvance(glyphId) ?? Type1?.GetAdvance(glyphId) ?? TrueType?.GetAdvance(glyphId);
}
