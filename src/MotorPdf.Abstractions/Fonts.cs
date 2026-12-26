namespace MotorPdf;

// Contracts implemented by Codecs: font programs, encodings, CMaps and the free substitutes
// for the 14 standard fonts. Core's interpreter uses them to draw text.

/// <summary>One glyph read from a text string.</summary>
internal readonly record struct GlyphRun(
    int Code,            // the character code as read from the string (1 to 4 bytes)
    int GlyphId,         // index into the font program, or -1 if it has none (Core draws nothing)
    double Advance,      // horizontal advance in text space units (glyph width / 1000 for most fonts)
    double VerticalAdvance, // vertical writing only, else 0
    bool IsSingleByteSpace,  // code 32 in a one-byte code, the only one that gets word spacing (Tw)
    double OriginX = 0,      // vertical writing only: position vector (W2 vx, vy) in text space,
    double OriginY = 0);     // the glyph origin is moved by (-OriginX, -OriginY). 0 in horizontal writing

internal interface IPdfFont
{
    /// <summary>Glyph space to text space. [0.001 0 0 0.001 0 0] for everything except Type3.</summary>
    Matrix FontMatrix { get; }

    bool IsVertical { get; }

    /// <summary>
    /// Reads the next glyph from <paramref name="text"/> starting at <paramref name="position"/> and moves the position on.
    /// It must always move forward at least one byte, even with bad codes.
    /// </summary>
    GlyphRun ReadGlyph(ReadOnlySpan<byte> text, ref int position);

    /// <summary>Writes the glyph outline in glyph space. Does nothing for Type3 fonts or a missing glyph.</summary>
    void WriteOutline(int glyphId, IPathSink sink);

    /// <summary>Type3 only: the content stream to run for this code, else null. Core's interpreter runs it.</summary>
    PdfStream? GetType3Procedure(int code);

    /// <summary>Type3 only: the font's /Resources, else null.</summary>
    PdfDictionary? Type3Resources { get; }

    /// <summary>Unicode text for the code, for text extraction later. Can be null.</summary>
    string? ToUnicode(int code);
}

internal interface IFontFactory
{
    /// <summary>
    /// Builds a font from its /Font dictionary (Type0, Type1, MMType1, TrueType, Type3, with or without embedded program).
    /// Never throws for broken fonts: falls back to a substitute so the page still shows text.
    /// </summary>
    IPdfFont Create(PdfDictionary fontDictionary, IPdfResolver resolver);
}
