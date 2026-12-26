using System.Text;
using MotorPdf.Codecs.Fonts;
using static MotorPdf.Codecs.Tests.CffBuilder;

namespace MotorPdf.Codecs.Tests;

public class EncodingTests
{
    [Fact]
    public void Tables_KnownEntries()
    {
        Assert.Equal("A", Encodings.Standard['A']);
        Assert.Equal("quoteright", Encodings.Standard['\'']);
        Assert.Equal("quotesingle", Encodings.WinAnsi['\'']);
        Assert.Equal("Euro", Encodings.WinAnsi[0x80]);
        Assert.Equal("bullet", Encodings.WinAnsi[0x81]);   // unused codes show a bullet
        Assert.Equal("space", Encodings.WinAnsi[0xA0]);
        Assert.Equal("hyphen", Encodings.WinAnsi[0xAD]);
        Assert.Equal("currency", Encodings.MacRoman[0xDB]);
        Assert.Equal("Omega", Encodings.MacRoman[0xBD]);
        Assert.Equal("eacute", Encodings.MacRoman[0x8E]);
        Assert.Null(Encodings.Standard[0x80]);
        Assert.All(new[] { Encodings.Standard, Encodings.WinAnsi, Encodings.MacRoman }, t => Assert.Equal(256, t.Length));
        Assert.Same(Encodings.WinAnsi, Encodings.ByName("WinAnsiEncoding"));
        Assert.Null(Encodings.ByName("Nonsense"));
    }

    [Fact]
    public void CffStrings()
    {
        Assert.Equal(391, CffStandardStrings.Names.Length);
        Assert.Equal(".notdef", CffStandardStrings.Names[0]);
        Assert.Equal("A", CffStandardStrings.Names[34]);
        Assert.Equal("Semibold", CffStandardStrings.Names[390]);
        Assert.Equal(166, CffStandardStrings.ExpertCharset.Length);
        Assert.Equal(87, CffStandardStrings.ExpertSubsetCharset.Length);
    }

    [Fact]
    public void TextStrings()
    {
        Assert.Equal("a•€", Encodings.DecodeTextString([(byte)'a', 0x80, 0xA0]));
        Assert.Equal("ab", Encodings.DecodeTextString([(byte)'a', 0x7F, (byte)'b'])); // undefined code dropped
        Assert.Equal("ñ中", Encodings.DecodeTextString([0xFE, 0xFF, 0x00, 0xF1, 0x4E, 0x2D, 0x00]));
        Assert.Equal("ñ", Encodings.DecodeTextString([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("ñ")]));
    }

    private static readonly int Acute = Array.IndexOf(CffStandardStrings.Names, "acute");

    /// <summary>A CFF with the ISOAdobe charset (glyph = SID): 'A' is a square and 'acute' a short line.</summary>
    private static CffFont SeacFont()
    {
        var glyphs = new byte[Acute + 1][];
        for (int i = 0; i < glyphs.Length; i++) glyphs[i] = Cs("endchar");
        glyphs[34] = Cs(0, 0, "rmoveto", 100, 0, 0, 100, -100, 0, "rlineto", "endchar");
        glyphs[Acute] = Cs(0, 0, "rmoveto", 10, 10, "rlineto", "endchar");
        glyphs[1] = Cs(200, 300, (int)'A', 0xC2, "endchar"); // seac: 'A' plus acute (code 0xC2 in StandardEncoding)
        return CffFont.Parse(Build(glyphs, [], []), DecodeLimits.Default);
    }

    [Fact]
    public void Cff_NamesAndBuiltInStandardEncoding()
    {
        var f = SeacFont();
        Assert.Equal("A", f.GlyphName(34));
        Assert.Equal(34, f.GlyphIdForName("A"));
        Assert.Equal(0, f.GlyphIdForName("nosuchglyph"));
        Assert.Equal(34, f.BuiltInEncoding![(byte)'A']);
        Assert.Equal(Acute, f.BuiltInEncoding[0xC2]);
    }

    [Fact]
    public void Cff_SeacDrawsBaseAndMovedAccent()
    {
        var path = new PdfPath();
        Assert.True(SeacFont().WriteOutline(1, path));
        Assert.Equal(
            [PathVerb.MoveTo, PathVerb.LineTo, PathVerb.LineTo, PathVerb.LineTo, PathVerb.Close,
             PathVerb.MoveTo, PathVerb.LineTo, PathVerb.Close],
            path.Verbs);
        // The accent starts at (200, 300) and goes to (210, 310).
        Assert.Equal([200.0, 300, 210, 310], path.Points.Skip(8));
    }

    [Fact]
    public void FontProgram_DetectsTheKind()
    {
        var cff = Build([Cs(0, 0, "rmoveto", 10, 0, "rlineto", "endchar")], [], []);
        var bare = FontProgram.Open(cff, DecodeLimits.Default);
        Assert.NotNull(bare.Cff);
        Assert.Null(bare.TrueType);

        var square = TrueTypeBuilder.SimpleGlyph([(0, 0, true), (100, 0, true), (100, 100, true)]);
        var tt = FontProgram.Open(TrueTypeBuilder.Build([[], square], [0, 0], TrueTypeBuilder.Cmap('A', 'A', 1, 1)), DecodeLimits.Default);
        Assert.NotNull(tt.TrueType);
        Assert.Null(tt.Cff);

        // OpenType with CFF outlines: cmap from the sfnt, outlines from the CFF table.
        var otf = FontProgram.Open(
            TrueTypeBuilder.Build([[]], [0], TrueTypeBuilder.Cmap('A', 'A', 1, 1), ("CFF ", cff)), DecodeLimits.Default);
        Assert.NotNull(otf.TrueType);
        Assert.NotNull(otf.Cff);
        var path = new PdfPath();
        Assert.True(otf.WriteOutline(0, path));
        Assert.Equal([0.0, 0, 10, 0], path.Points);
    }

    [Theory]
    [InlineData("A", "A")]
    [InlineData("Euro", "€")]
    [InlineData("dalethatafpatah", "דֲ")]   // a list entry with two code points
    [InlineData("A.swash", "A")]                       // suffix after the period is ignored
    [InlineData("f_f_i", "ffi")]                       // ligature made of components
    [InlineData("uni0041", "A")]
    [InlineData("uni00410042", "AB")]
    [InlineData("uni20ac", "€")]                  // lowercase hex is accepted
    [InlineData("u1F600", "😀")]
    [InlineData("u0041", "A")]
    [InlineData("A_uni0301_foo", "Á")]          // unknown components are dropped
    public void GlyphNames_MapToUnicode(string name, string expected)
        => Assert.Equal(expected, GlyphNames.ToUnicode(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(".notdef")]
    [InlineData("foo")]
    [InlineData("uniD800")]      // surrogates are not characters
    [InlineData("uni004")]       // not a group of four digits
    [InlineData("u110000")]      // beyond Unicode
    [InlineData("uD800")]
    [InlineData("u12")]
    [InlineData("uniGGGG")]
    [InlineData("___")]
    public void GlyphNames_UnknownGiveNull(string? name) => Assert.Null(GlyphNames.ToUnicode(name));

    [Fact]
    public void GlyphNames_ListLookup()
    {
        Assert.Equal("Ļ", GlyphNames.FromList("Lcommaaccent"));
        Assert.Equal("A", GlyphNames.FromList("A"));                 // first entry
        Assert.Equal("ž", GlyphNames.FromList("zcaron"));       // near the end
        Assert.Null(GlyphNames.FromList("uni0041"));   // the uni form is not part of the list
        // every name of the encodings that is not .notdef can be mapped
        foreach (var table in new[] { Encodings.Standard, Encodings.WinAnsi, Encodings.MacRoman })
            foreach (var name in table)
                if (name is not null) Assert.NotNull(GlyphNames.ToUnicode(name));
    }

    [Fact]
    public void CffExpertEncoding_KnownEntries()
    {
        string? At(int code) => CffStandardStrings.ExpertEncoding[code] is var sid and not 0 ? CffStandardStrings.Names[sid] : null;
        Assert.Equal(256, CffStandardStrings.ExpertEncoding.Length);
        Assert.Equal(165, CffStandardStrings.ExpertEncoding.Count(sid => sid != 0));
        Assert.Equal("space", At(0x20));
        Assert.Equal("exclamsmall", At(0x21));
        Assert.Equal("fi", At(0x57));
        Assert.Equal("Ydieresissmall", At(0xFF));
        Assert.Null(At(0x40));
        // every glyph of the Expert encoding is in the Expert charset
        Assert.All(CffStandardStrings.ExpertEncoding.Where(sid => sid != 0), sid => Assert.Contains(sid, CffStandardStrings.ExpertCharset));
    }
}
