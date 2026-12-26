using MotorPdf.Codecs.Fonts.CMaps;

namespace MotorPdf.Codecs.Fonts;

/// <summary>
/// A Type3 font: each glyph is a content stream in /CharProcs, chosen by the glyph name the encoding gives
/// the code. Core runs the stream. The glyph id is the code itself. Widths are in glyph space, so the
/// advance is the width carried through the font's own /FontMatrix.
/// </summary>
internal sealed class Type3Font : IPdfFont
{
    private static readonly Matrix DefaultMatrix = new(0.001, 0, 0, 0.001, 0, 0);

    private readonly PdfStream?[] _procedures;
    private readonly double[] _advances;     // text space, already through the FontMatrix
    private readonly string?[] _names;
    private readonly CMap? _toUnicode;

    private Type3Font(Matrix fontMatrix, PdfStream?[] procedures, double[] advances, string?[] names, PdfDictionary? resources, CMap? toUnicode)
    {
        FontMatrix = fontMatrix;
        _procedures = procedures;
        _advances = advances;
        _names = names;
        Type3Resources = resources;
        _toUnicode = toUnicode;
    }

    public Matrix FontMatrix { get; }
    public bool IsVertical => false;
    public PdfDictionary? Type3Resources { get; }

    public GlyphRun ReadGlyph(ReadOnlySpan<byte> text, ref int position)
    {
        if (position < 0 || position >= text.Length)
        {
            position++;
            return new GlyphRun(0, -1, 0, 0, false);
        }
        int code = text[position++];
        return new GlyphRun(code, code, _advances[code], 0, code == 32);
    }

    public void WriteOutline(int glyphId, IPathSink sink)
    {
        // Type3 glyphs are content streams, not outlines.
    }

    public PdfStream? GetType3Procedure(int code) => code is >= 0 and <= 255 ? _procedures[code] : null;

    public string? ToUnicode(int code)
    {
        if (code is < 0 or > 255) return null;
        return _toUnicode?.Text((uint)code) ?? GlyphNames.ToUnicode(_names[code]);
    }

    // ---------------- building ----------------

    /// <param name="loadProcedures">False builds the font with widths only, for when the procedures are broken.</param>
    public static Type3Font Create(PdfDictionary font, IPdfResolver r, bool loadProcedures)
    {
        var matrix = ReadMatrix(font, r);
        var names = SimpleFont.ReadEncoding(font, r, out _);

        var procedures = new PdfStream?[256];
        if (loadProcedures && font.GetDictionary(r, "CharProcs") is { } charProcs)
            for (int c = 0; c < 256; c++)
                if (names[c] is { } name)
                    procedures[c] = r.Resolve(charProcs.GetRaw(name)) as PdfStream;

        var advances = new double[256];
        var widths = font.GetArray(r, "Widths");
        long first = font.GetInteger(r, "FirstChar") ?? 0;
        if (widths is not null)
            for (int c = 0; c < 256; c++)
            {
                long index = c - first;
                if (index < 0 || index >= widths.Count) continue;
                // The x component of the vector (w, 0) through the FontMatrix. Translation does not apply to a vector.
                if (PdfFontFactory.Number(r, widths[(int)index]) is double w)
                {
                    double advance = w * matrix.A;
                    advances[c] = double.IsFinite(advance) ? advance : 0;
                }
            }

        return new Type3Font(matrix, procedures, advances, names, font.GetDictionary(r, "Resources"),
            PdfFontFactory.ReadToUnicode(font, r));
    }

    private static Matrix ReadMatrix(PdfDictionary font, IPdfResolver r)
    {
        if (font.GetArray(r, "FontMatrix") is not { Count: 6 } array) return DefaultMatrix;
        var v = new double[6];
        for (int i = 0; i < 6; i++)
            if (PdfFontFactory.Number(r, array[i]) is double d) v[i] = d;
            else return DefaultMatrix;
        var m = new Matrix(v[0], v[1], v[2], v[3], v[4], v[5]);
        // A matrix that cannot be inverted would draw nothing and break text positioning: use the default.
        return m.TryInvert(out _) ? m : DefaultMatrix;
    }
}
