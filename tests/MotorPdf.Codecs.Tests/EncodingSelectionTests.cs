using MotorPdf.Codecs.Fonts;
using static MotorPdf.Codecs.Tests.TestResolver;

namespace MotorPdf.Codecs.Tests;

/// <summary>
/// How a simple font turns a code into a glyph (ISO 32000-2 9.6.5): the named encodings, Differences over each of
/// them, and a symbolic font with no base encoding. The font is an embedded Type 1 whose glyphs differ only in their
/// advance, so the advance tells which glyph the code reached. The text comes from the glyph name.
/// </summary>
public class EncodingSelectionTests
{
    private static readonly PdfFontFactory Factory = new();
    private static readonly TestResolver R = new();

    // Advance of each glyph, in thousandths of the text size. Every glyph is the same box, only the advance differs.
    private static readonly (string Name, int Advance)[] Advances =
    [
        ("A", 600), ("B", 200), ("quoteright", 310), ("quotesingle", 320), ("Euro", 330), ("eacute", 340),
        ("Asmall", 350), ("Acutesmall", 360), ("acute", 370), ("onehalf", 380), ("Omega", 390), ("fraction", 400),
    ];

    private static byte[] Program(string builtInEncoding = "StandardEncoding")
    {
        var glyphs = new List<(string, byte[])> { (".notdef", Type1Builder.Cs(0, 250, "hsbw", "endchar")) };
        foreach (var (name, advance) in Advances)
            glyphs.Add((name, Type1Builder.Cs(0, advance, "hsbw", 0, 0, "rmoveto", 100, 0, "rlineto", 0, 100, "rlineto", "closepath", "endchar")));
        return Type1Builder.Build([.. glyphs], Type1Builder.StandardSubrs(), builtInEncoding);
    }

    private static IPdfFont Font(PdfObject? encoding, int flags = 32, string builtInEncoding = "StandardEncoding")
    {
        var descriptor = Dict(("Type", PdfName.Get("FontDescriptor")), ("Flags", Int(flags)), ("MissingWidth", Int(111)),
            ("FontFile", new PdfStream(PdfDictionary.Empty, Program(builtInEncoding))));
        var entries = new List<(string, PdfObject)>
            { ("Type", PdfName.Get("Font")), ("Subtype", PdfName.Get("Type1")), ("FontDescriptor", descriptor) };
        if (encoding is not null) entries.Add(("Encoding", encoding));
        return Factory.Create(Dict([.. entries]), R);
    }

    private static PdfDictionary Differences(string? baseEncoding, params PdfObject[] differences)
    {
        var entries = new List<(string, PdfObject)> { ("Differences", new PdfArray(differences)) };
        if (baseEncoding is not null) entries.Add(("BaseEncoding", PdfName.Get(baseEncoding)));
        return Dict([.. entries]);
    }

    /// <summary>The glyph a code reaches, by its name, or null when it reaches .notdef or nothing.</summary>
    private static string? GlyphFor(IPdfFont font, int code)
    {
        int pos = 0;
        var run = font.ReadGlyph([(byte)code], ref pos);
        if (run.GlyphId <= 0) return null;
        int advance = (int)Math.Round(run.Advance * 1000);
        var match = Advances.Where(a => a.Advance == advance).Select(a => a.Name).ToList();
        return match.Count == 1 ? match[0] : null;
    }

    // Each named encoding puts its own glyph at the codes where the encodings differ.
    [Theory]
    [InlineData("StandardEncoding", 0x27, "quoteright")]
    [InlineData("StandardEncoding", 0xC2, "acute")]
    [InlineData("StandardEncoding", 0xA4, "fraction")]
    [InlineData("WinAnsiEncoding", 0x27, "quotesingle")]
    [InlineData("WinAnsiEncoding", 0x80, "Euro")]
    [InlineData("WinAnsiEncoding", 0xBD, "onehalf")]
    [InlineData("MacRomanEncoding", 0x27, "quotesingle")]
    [InlineData("MacRomanEncoding", 0x8E, "eacute")]
    [InlineData("MacRomanEncoding", 0xBD, "Omega")]
    [InlineData("MacExpertEncoding", 0x27, "Acutesmall")]
    [InlineData("MacExpertEncoding", 0x61, "Asmall")]
    [InlineData("MacExpertEncoding", 0x48, "onehalf")]
    [InlineData("MacExpertEncoding", 0x2F, "fraction")]
    public void NamedEncoding_PicksItsGlyph(string encoding, int code, string glyph)
    {
        Assert.Equal(glyph, GlyphFor(Font(PdfName.Get(encoding)), code));
        // The same name as /BaseEncoding of a dictionary with no Differences gives the same glyph.
        Assert.Equal(glyph, GlyphFor(Font(Differences(encoding)), code));
    }

    // Differences replace some codes and every other code keeps the glyph of the base encoding.
    [Theory]
    [InlineData("StandardEncoding", 0xC2, "acute")]
    [InlineData("WinAnsiEncoding", 0x80, "Euro")]
    [InlineData("MacRomanEncoding", 0x8E, "eacute")]
    [InlineData("MacExpertEncoding", 0x61, "Asmall")]
    public void Differences_OverEachBase(string baseEncoding, int keptCode, string keptGlyph)
    {
        var font = Font(Differences(baseEncoding, Int(0x27), PdfName.Get("B"), PdfName.Get("Euro")));
        Assert.Equal("B", GlyphFor(font, 0x27));
        Assert.Equal("Euro", GlyphFor(font, 0x28));          // the names run on to the next codes
        Assert.Equal(keptGlyph, GlyphFor(font, keptCode));
        Assert.Equal("B", font.ToUnicode(0x27));
    }

    // Differences with no base encoding in a nonsymbolic font: the other codes come from the font's own encoding.
    [Fact]
    public void Differences_WithoutBase_KeepTheFontsOwnEncoding()
    {
        const string own = "256 array\n0 1 255 {1 index exch /.notdef put} for\ndup 65 /Omega put\ndup 66 /Euro put\nreadonly def";
        var font = Font(Differences(null, Int(65), PdfName.Get("B")), builtInEncoding: own);
        Assert.Equal("B", GlyphFor(font, 65));
        Assert.Equal("Euro", GlyphFor(font, 66));
    }

    // A symbolic font with no base encoding: its own encoding gives the glyphs, and Differences still replace codes.
    [Fact]
    public void SymbolicFont_WithoutBase_UsesItsOwnEncoding()
    {
        const string own = "256 array\n0 1 255 {1 index exch /.notdef put} for\ndup 65 /Omega put\ndup 66 /Euro put\nreadonly def";
        var bare = Font(null, flags: 4, builtInEncoding: own);
        Assert.Equal("Omega", GlyphFor(bare, 65));
        Assert.Equal("Euro", GlyphFor(bare, 66));
        Assert.Null(GlyphFor(bare, 0x27));                   // StandardEncoding does not fill the gaps of a symbolic font

        var replaced = Font(Differences(null, Int(65), PdfName.Get("B")), flags: 4, builtInEncoding: own);
        Assert.Equal("B", GlyphFor(replaced, 65));
        Assert.Equal("Euro", GlyphFor(replaced, 66));
    }

    // An unknown encoding name is ignored: the font's own encoding stays.
    [Fact]
    public void UnknownEncodingName_KeepsTheFontsOwnEncoding()
    {
        Assert.Equal("quoteright", GlyphFor(Font(PdfName.Get("NoSuchEncoding")), 0x27));
        Assert.Equal("quoteright", GlyphFor(Font(Differences("NoSuchEncoding")), 0x27));
    }

    // A code the named encoding leaves without a name (0x41 in MacExpertEncoding) keeps the glyph of the font's own
    // encoding. The specification does not say, and the references differ: MuPDF paints the font's own glyph, as here,
    // Poppler paints .notdef.
    [Fact]
    public void CodeWithoutNameInTheBase_KeepsTheFontsOwnGlyph()
    {
        Assert.Null(Encodings.MacExpert[0x41]);
        Assert.Equal("A", GlyphFor(Font(PdfName.Get("MacExpertEncoding")), 0x41));
        Assert.Equal("A", GlyphFor(Font(Differences("MacExpertEncoding")), 0x41));
    }

    [Fact]
    public void MacExpert_Table()
    {
        Assert.Equal(256, Encodings.MacExpert.Length);
        Assert.Equal(165, Encodings.MacExpert.Count(n => n is not null));
        Assert.Same(Encodings.MacExpert, Encodings.ByName("MacExpertEncoding"));
        Assert.Equal("space", Encodings.MacExpert[0x20]);
        Assert.Equal("Asmall", Encodings.MacExpert[0x61]);
        Assert.Equal("Otildesmall", Encodings.MacExpert[0x9B]);   // both rows the text extraction splits in two
        Assert.Equal("onefitted", Encodings.MacExpert[0x7C]);
        Assert.Null(Encodings.MacExpert[0x41]);
        // the same 165 glyphs as the CFF Expert charset
        var expert = CffStandardStrings.ExpertCharset.Skip(1).Select(sid => CffStandardStrings.Names[sid]).Order(StringComparer.Ordinal);
        Assert.Equal(expert, Encodings.MacExpert.OfType<string>().Order(StringComparer.Ordinal));
    }
}
