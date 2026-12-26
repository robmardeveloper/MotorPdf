using System.Text;
using MotorPdf.Codecs.Fonts;
using static MotorPdf.Codecs.Tests.TestResolver;

namespace MotorPdf.Codecs.Tests;

/// <summary>
/// The 14 standard fonts of ISO 32000-2 9.6.2.2 without a program: widths, flags and built-in encoding from the Adobe
/// AFM files. The expected numbers are read from the AFM files (Core14_AFMs.zip) by hand.
/// </summary>
public class StandardFontTests
{
    private static readonly PdfFontFactory Factory = new();
    private static readonly TestResolver R = new();

    private static PdfName N(string s) => PdfName.Get(s);
    private static PdfArray Arr(params PdfObject[] items) => new(items);

    private static PdfDictionary Font(string baseFont, PdfObject? encoding = null, PdfDictionary? descriptor = null,
        PdfArray? widths = null, string subtype = "Type1")
    {
        var entries = new List<(string, PdfObject)> { ("Type", N("Font")), ("Subtype", N(subtype)), ("BaseFont", N(baseFont)) };
        if (encoding is not null) entries.Add(("Encoding", encoding));
        if (descriptor is not null) entries.Add(("FontDescriptor", descriptor));
        if (widths is not null) { entries.Add(("Widths", widths)); entries.Add(("FirstChar", Int(65))); }
        return Dict([.. entries]);
    }

    private static List<GlyphRun> Read(IPdfFont font, params byte[] codes)
    {
        var runs = new List<GlyphRun>();
        int pos = 0;
        while (pos < codes.Length) runs.Add(font.ReadGlyph(codes, ref pos));
        return runs;
    }

    private static double[] Advances(IPdfFont font, string text) =>
        Read(font, Encoding.Latin1.GetBytes(text)).Select(g => Math.Round(g.Advance * 1000, 3)).ToArray();

    [Fact]
    public void AllFourteenAreThere()
    {
        Assert.Equal(
        [
            "Courier", "Courier-Bold", "Courier-Oblique", "Courier-BoldOblique",
            "Helvetica", "Helvetica-Bold", "Helvetica-Oblique", "Helvetica-BoldOblique",
            "Times-Roman", "Times-Bold", "Times-Italic", "Times-BoldItalic", "Symbol", "ZapfDingbats",
        ], StandardFonts.Names);
        foreach (var name in StandardFonts.Names)
        {
            var m = StandardFonts.Find(name);
            Assert.NotNull(m);
            Assert.Equal(name, m.Name);
        }
        // Glyph counts of the AFM files (StartCharMetrics).
        Assert.Equal(315, StandardFonts.Find("Helvetica")!.GlyphCount);
        Assert.Equal(190, StandardFonts.Find("Symbol")!.GlyphCount);
        Assert.Equal(202, StandardFonts.Find("ZapfDingbats")!.GlyphCount);
    }

    [Fact]
    public void FontWideMetrics()
    {
        var h = StandardFonts.Find("Helvetica")!;
        Assert.Equal([-166, -225, 1000, 931], h.FontBBox);
        Assert.Equal((718, -207, 718, 523, 88), (h.Ascent, h.Descent, h.CapHeight, h.XHeight, h.StemV));
        Assert.Equal(32, h.Flags);                                  // Nonsymbolic

        var ti = StandardFonts.Find("Times-Italic")!;
        Assert.Equal(-15.5, ti.ItalicAngle);
        Assert.Equal(2 | 32 | 64, ti.Flags);                        // Serif, Nonsymbolic, Italic

        var cb = StandardFonts.Find("Courier-BoldOblique")!;
        Assert.Equal(1 | 2 | 32 | 64, cb.Flags);                    // FixedPitch too

        var s = StandardFonts.Find("Symbol")!;
        Assert.Equal(4, s.Flags);                                   // Symbolic
        Assert.Equal((1010, -293), (s.Ascent, s.Descent));          // no Ascender in the AFM: the font box
    }

    [Fact]
    public void HelveticaWithoutWidthsUsesTheAdobeWidths()
    {
        var font = Factory.Create(Font("Helvetica"), R);
        Assert.Equal([667, 667, 722, 278, 556, 500], Advances(font, "ABC az"));
        var runs = Read(font, (byte)'A');
        Assert.True(runs[0].GlyphId > 0);                           // drawn with the substitute outlines
        Assert.Equal("A", font.ToUnicode('A'));
    }

    [Fact]
    public void EachFamilyHasItsOwnWidths()
    {
        Assert.Equal([722, 667, 250], Advances(Factory.Create(Font("Times-Roman"), R), "AB "));
        Assert.Equal([722, 722, 278], Advances(Factory.Create(Font("Helvetica-Bold"), R), "AB "));
        Assert.Equal([611, 611, 250], Advances(Factory.Create(Font("Times-Italic"), R), "AB "));
        Assert.Equal([600, 600, 600], Advances(Factory.Create(Font("Courier-Oblique"), R), "Ai "));
    }

    [Fact]
    public void WinAnsiAndDifferencesPickTheGlyphByName()
    {
        // WinAnsi 0xE9 is eacute (556) and 0x80 is Euro (556): both unencoded in the AFM file, found by name.
        var win = Factory.Create(Font("Helvetica", N("WinAnsiEncoding")), R);
        Assert.Equal([556, 556], Read(win, 0xE9, 0x80).Select(g => g.Advance * 1000));
        Assert.Equal("€", win.ToUnicode(0x80));
        Assert.Equal("é", win.ToUnicode(0xE9));

        // StandardEncoding 0xE9 is Oslash (778). A Differences entry renames code 65 to "Aring" (667).
        var std = Factory.Create(Font("Helvetica"), R);
        Assert.Equal(778, Read(std, 0xE9)[0].Advance * 1000, 6);
        var diff = Factory.Create(Font("Helvetica", Dict(("Differences", Arr(Int(65), N("Aring"))))), R);
        Assert.Equal(667, Read(diff, 65)[0].Advance * 1000, 6);
        Assert.Equal("Å", diff.ToUnicode(65));
    }

    [Fact]
    public void SymbolUsesItsBuiltInEncoding()
    {
        var font = Factory.Create(Font("Symbol"), R);
        // 0x61 alpha 631, 0x22 universal 713, 0x20 space 250.
        Assert.Equal([631, 713, 250], Read(font, 0x61, 0x22, 0x20).Select(g => g.Advance * 1000));
        Assert.Equal("α", font.ToUnicode(0x61));
        Assert.Equal("∀", font.ToUnicode(0x22));
        Assert.True(Read(font, 0x20)[0].IsSingleByteSpace);
    }

    [Fact]
    public void ZapfDingbatsUsesItsBuiltInEncodingAndText()
    {
        var font = Factory.Create(Font("ZapfDingbats"), R);
        // 0x21 a1 974, 0x22 a2 961, 0x6C a71 791.
        Assert.Equal([974, 961, 791], Read(font, 0x21, 0x22, 0x6C).Select(g => g.Advance * 1000));
        Assert.Equal("✁", font.ToUnicode(0x21));
        Assert.Equal("●", font.ToUnicode(0x6C));
        Assert.Equal("✂", font.ToUnicode(0x22));
    }

    [Fact]
    public void WidthsArrayWinsOverTheAdobeMetrics()
    {
        var font = Factory.Create(Font("Helvetica", widths: Arr(Int(500))), R);
        // 'A' from /Widths, 'B' outside the array: MissingWidth (0), not the AFM width.
        Assert.Equal([500, 0], Advances(font, "AB"));
    }

    [Fact]
    public void DescriptorFlagsWinOverTheStandardFlags()
    {
        // A descriptor that says Symbolic: the built-in encoding of the standard font still names the codes.
        var descriptor = Dict(("Type", N("FontDescriptor")), ("Flags", Int(4)));
        var font = Factory.Create(Font("Helvetica", descriptor: descriptor), R);
        Assert.Equal([667], Advances(font, "A"));
    }

    [Fact]
    public void TrueTypeSubtypeWithAStandardNameAlsoGetsTheMetrics()
    {
        var font = Factory.Create(Font("Arial,Bold", N("WinAnsiEncoding"), subtype: "TrueType"), R);
        Assert.Equal([722, 278], Advances(font, "A "));
    }

    [Theory]
    [InlineData("Helvetica", "Helvetica")]
    [InlineData("ABCDEF+Times-Bold", "Times-Bold")]
    [InlineData("Arial", "Helvetica")]
    [InlineData("ArialMT", "Helvetica")]
    [InlineData("Arial,Bold", "Helvetica-Bold")]
    [InlineData("Arial-BoldMT", "Helvetica-Bold")]
    [InlineData("Arial,Italic", "Helvetica-Oblique")]
    [InlineData("Arial-BoldItalicMT", "Helvetica-BoldOblique")]
    [InlineData("TimesNewRoman", "Times-Roman")]
    [InlineData("TimesNewRomanPSMT", "Times-Roman")]
    [InlineData("TimesNewRoman,BoldItalic", "Times-BoldItalic")]
    [InlineData("TimesNewRomanPS-ItalicMT", "Times-Italic")]
    [InlineData("Times New Roman,Bold", "Times-Bold")]
    [InlineData("CourierNew", "Courier")]
    [InlineData("CourierNewPS-BoldMT", "Courier-Bold")]
    [InlineData("CourierNew,Italic", "Courier-Oblique")]
    [InlineData("Helvetica,BoldItalic", "Helvetica-BoldOblique")]
    [InlineData("Symbol", "Symbol")]
    [InlineData("ZapfDingbats", "ZapfDingbats")]
    public void NamesAndAliases(string baseFont, string expected) =>
        Assert.Equal(expected, StandardFonts.StandardName(baseFont));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Helvetica-Narrow")]
    [InlineData("Calibri")]
    [InlineData("Symbol,Bold")]
    [InlineData("ABC+Helvetica")]
    [InlineData("Garamond-Bold")]
    public void OtherNamesAreNotStandard(string? baseFont)
    {
        Assert.Null(StandardFonts.StandardName(baseFont));
        Assert.Null(StandardFonts.Find(baseFont));
    }

    [Fact]
    public void OtherFontsWithoutProgramKeepMissingWidth()
    {
        var descriptor = Dict(("Type", N("FontDescriptor")), ("Flags", Int(32)), ("MissingWidth", Int(321)));
        var font = Factory.Create(Font("Calibri", descriptor: descriptor), R);
        Assert.Equal([321], Advances(font, "A"));
    }
}
