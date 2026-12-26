using System.Buffers.Binary;
using System.Text;
using MotorPdf.Codecs.Fonts;
using static MotorPdf.Codecs.Tests.TestResolver;

namespace MotorPdf.Codecs.Tests;

public class SimpleFontTests
{
    private static readonly PdfFontFactory Factory = new();
    private static readonly TestResolver R = new();

    private static readonly byte[] Square = TrueTypeBuilder.SimpleGlyph([(0, 0, true), (1000, 0, true), (1000, 1400, true), (0, 1400, true)]);

    // Glyphs 1, 2, 3 for 'A', 'B', 'C' in (3,1), 'A' to 1 in (1,0). Advances 1200, 1400, 1600 at 2000 units per em.
    private static byte[] TrueTypeProgram() => TrueTypeBuilder.Build(
        [[], Square, Square, Square], [1000, 1200, 1400, 1600], TrueTypeBuilder.Cmap('A', 'C', 0x1F600, 2));

    // Bare CFF with the ISOAdobe charset: glyph g has standard string g, so glyph 34 is "A" and 35 is "B".
    private static byte[] CffProgram()
    {
        var glyphs = new byte[40][];
        for (int g = 0; g < glyphs.Length; g++)
            glyphs[g] = g == 34 ? CffBuilder.Cs(0, 0, "rmoveto", 100, 0, "rlineto", 0, 100, "rlineto", "endchar") : CffBuilder.Cs("endchar");
        return CffBuilder.Build(glyphs, [], []);
    }

    private static PdfStream Stream(byte[] data) => new(PdfDictionary.Empty, data);
    private static PdfName N(string s) => PdfName.Get(s);
    private static PdfArray Arr(params PdfObject[] items) => new(items);

    private static PdfDictionary Font(string subtype, string fileKey, byte[]? program, int flags = 32,
        PdfObject? encoding = null, PdfArray? widths = null, int firstChar = 65, PdfStream? toUnicode = null)
    {
        var descriptor = new List<(string, PdfObject)> { ("Type", N("FontDescriptor")), ("Flags", Int(flags)), ("MissingWidth", Int(250)) };
        if (program is not null) descriptor.Add((fileKey, Stream(program)));
        var entries = new List<(string, PdfObject)> { ("Type", N("Font")), ("Subtype", N(subtype)), ("FontDescriptor", Dict([.. descriptor])) };
        if (encoding is not null) entries.Add(("Encoding", encoding));
        if (widths is not null) { entries.Add(("Widths", widths)); entries.Add(("FirstChar", Int(firstChar))); }
        if (toUnicode is not null) entries.Add(("ToUnicode", toUnicode));
        return Dict([.. entries]);
    }

    private static List<GlyphRun> Read(IPdfFont font, string text)
    {
        var bytes = Encoding.Latin1.GetBytes(text);
        var runs = new List<GlyphRun>();
        int pos = 0;
        while (pos < bytes.Length) runs.Add(font.ReadGlyph(bytes, ref pos));
        return runs;
    }

    [Fact]
    public void TrueType_WinAnsiThroughUnicodeCmap()
    {
        var font = Factory.Create(Font("TrueType", "FontFile2", TrueTypeProgram(), encoding: N("WinAnsiEncoding"),
            widths: Arr(Int(600), Int(700), Int(800))), R);
        var runs = Read(font, "ABC D");
        Assert.Equal([1, 2, 3, 0, 0], runs.Select(g => g.GlyphId));
        Assert.Equal([0.6, 0.7, 0.8, 0.25, 0.25], runs.Select(g => g.Advance));   // space and D fall back to MissingWidth
        Assert.Equal([false, false, false, true, false], runs.Select(g => g.IsSingleByteSpace));
        Assert.Equal("A", font.ToUnicode('A'));
        Assert.Equal(new Matrix(0.001, 0, 0, 0.001, 0, 0), font.FontMatrix);
        var path = new PdfPath();
        font.WriteOutline(1, path);
        Assert.False(path.IsEmpty);
    }

    [Fact]
    public void TrueType_DifferencesRenameCodes()
    {
        var encoding = Dict(("BaseEncoding", N("WinAnsiEncoding")), ("Differences", Arr(Int(65), N("C"), N("B"))));
        var font = Factory.Create(Font("TrueType", "FontFile2", TrueTypeProgram(), encoding: encoding), R);
        Assert.Equal([3, 2], Read(font, "AB").Select(g => g.GlyphId));
        Assert.Equal("C", font.ToUnicode('A'));
    }

    [Fact]
    public void TrueType_MacCmapFindsEuroAndAppleWhereTable115PutsThem()
    {
        // Only a (1,0) cmap, with byte 219 to glyph 1 and byte 240 to glyph 2. The names go through the Mac OS
        // encoding of Table 115 (Euro at 219, apple at 240), not through MacRomanEncoding (currency at 219, no 240).
        var f0 = new Bytes().U16(0).U16(262).U16(0);
        for (int i = 0; i < 256; i++) f0.U8(i switch { 219 => 1, 240 => 2, _ => 0 });
        var cmap = new Bytes().U16(0).U16(1).U16(1).U16(0).U32(12).Raw(f0.ToArray()).ToArray();
        var program = TrueTypeBuilder.Build([[], Square, Square], [1000, 1200, 1400], cmap);
        var encoding = Dict(("BaseEncoding", N("WinAnsiEncoding")), ("Differences", Arr(Int(65), N("Euro"), N("apple"), N("currency"))));
        var font = Factory.Create(Font("TrueType", "FontFile2", program, encoding: encoding), R);
        Assert.Equal([1, 2, 1], Read(font, "ABC").Select(g => g.GlyphId));   // currency keeps 219 for older fonts
    }

    [Fact]
    public void TrueType_SymbolicUsesTheMacCmapByCode()
    {
        var font = Factory.Create(Font("TrueType", "FontFile2", TrueTypeProgram(), flags: 4), R);
        Assert.Equal(1, Read(font, "A")[0].GlyphId);   // (1,0) maps byte 'A' to glyph 1
    }

    [Fact]
    public void TrueType_NoWidthsTakesTheProgramAdvance()
    {
        var font = Factory.Create(Font("TrueType", "FontFile2", TrueTypeProgram()), R);
        Assert.Equal([0.6, 0.7], Read(font, "AB").Select(g => g.Advance));
    }

    [Fact]
    public void Cff_BuiltInStandardEncodingAndDifferences()
    {
        var plain = Factory.Create(Font("Type1", "FontFile3", CffProgram()), R);
        Assert.Equal(34, Read(plain, "A")[0].GlyphId);
        Assert.Equal("A", plain.ToUnicode('A'));
        var path = new PdfPath();
        plain.WriteOutline(34, path);
        Assert.False(path.IsEmpty);

        var renamed = Factory.Create(Font("Type1", "FontFile3", CffProgram(), encoding: Dict(("Differences", Arr(Int(65), N("B"))))), R);
        Assert.Equal(35, Read(renamed, "A")[0].GlyphId);
        Assert.Equal(0, Read(renamed, "z")[0].GlyphId);   // not in the font: .notdef
    }

    [Fact]
    public void ToUnicodeCMap_WinsOverNames()
    {
        var cmap = Stream(Encoding.ASCII.GetBytes("1 begincodespacerange <00> <FF> endcodespacerange 1 beginbfchar <41> <263A> endbfchar"));
        var font = Factory.Create(Font("TrueType", "FontFile2", TrueTypeProgram(), encoding: N("WinAnsiEncoding"), toUnicode: cmap), R);
        Assert.Equal("☺", font.ToUnicode('A'));
        Assert.Equal("B", font.ToUnicode('B'));
    }

    [Fact]
    public void BrokenProgram_KeepsWidthsAndDrawsTheSubstitute()
    {
        var font = Factory.Create(Font("TrueType", "FontFile2", [1, 2, 3, 4, 5, 6, 7, 8], widths: Arr(Int(500))), R);
        var g = Read(font, "A")[0];
        Assert.True(g.GlyphId > 0);                 // the A of the substitute outlines
        Assert.Equal(0.5, g.Advance);               // with the width of the file
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TrueType_whose_cmap_maps_no_code_draws_the_substitute(bool recordIntoTheHeader)
    {
        // A damaged cmap: the only subtable has an unknown format, or the only record points at the cmap header.
        // The program can draw no code, so the substitute draws the text, with the widths of the file.
        var cmap = recordIntoTheHeader
            ? new Bytes().U16(0).U16(1).U16(0).U16(0).U32(0).ToArray()
            : new Bytes().U16(0).U16(1).U16(3).U16(1).U32(12).U16(99).U16(6).U16(0).ToArray();
        var program = TrueTypeBuilder.Build([[], Square], [1000, 1200], cmap);
        var font = Factory.Create(Font("TrueType", "FontFile2", program, encoding: N("WinAnsiEncoding"), widths: Arr(Int(500))), R);
        var g = Read(font, "A")[0];
        Assert.True(g.GlyphId > 0);
        Assert.Equal(0.5, g.Advance);
        var path = new PdfPath();
        font.WriteOutline(g.GlyphId, path);
        Assert.False(path.IsEmpty);
    }

    [Fact]
    public void TrueType_with_only_a_Unicode_platform_cmap_maps_by_name_and_by_code()
    {
        // A single (0,3) subtable, format 4: 'A'..'C' to glyphs 1..3. No (3,1), (3,0) or (1,0) to fall back on.
        var f4 = new Bytes().U16(4).U16(0).U16(0).U16(4).U16(4).U16(1).U16(0)
            .U16('C').U16(0xFFFF).U16(0).U16('A').U16(0xFFFF).I16(1 - 'A').I16(1).U16(0).U16(0).ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(f4.AsSpan(2), (ushort)f4.Length);
        var cmap = new Bytes().U16(0).U16(1).U16(0).U16(3).U32(12).ToArray().Concat(f4).ToArray();
        var program = TrueTypeBuilder.Build([[], Square, Square, Square], [1000, 1200, 1400, 1600], cmap);

        // Nonsymbolic: the name decides, so code 'A' renamed to "C" draws glyph 3.
        var named = Factory.Create(Font("TrueType", "FontFile2", program,
            encoding: Dict(("Differences", Arr(Int('A'), N("C"))))), R);
        Assert.Equal(3, Read(named, "A")[0].GlyphId);

        // Symbolic without an encoding: the code itself is looked up.
        var symbolic = Factory.Create(Font("TrueType", "FontFile2", program, flags: 4), R);
        Assert.Equal(2, Read(symbolic, "B")[0].GlyphId);
    }

    [Fact]
    public void NoDescriptor_NoProgram()
    {
        var font = Factory.Create(Dict(("Subtype", N("Type1")), ("BaseFont", N("Helvetica"))), R);
        Assert.True(Read(font, "A")[0].GlyphId > 0);   // drawn with the substitute outlines
        Assert.Equal("A", font.ToUnicode('A'));   // StandardEncoding names
    }

    [Fact]
    public void StandardFont_NotdefInDifferences_KeepsTheAdvanceOfTheFontsGlyph()
    {
        // [32 /.notdef 65 /.notdef]: Times-Roman's space and A. Neither draws, but both keep their AFM advance
        // (space 250, A 722) so the words stay apart. A name the font does not know still takes no width.
        var font = Factory.Create(Dict(("Subtype", N("Type1")), ("BaseFont", N("Times-Roman")),
            ("Encoding", Dict(("Differences", Arr(Int(32), N(".notdef"), Int(65), N(".notdef"), Int(66), N("unknownName")))))), R);
        var space = Read(font, " ")[0];
        Assert.Equal(-1, space.GlyphId);
        Assert.Equal(0.25, space.Advance, 9);
        Assert.Equal(0.722, Read(font, "A")[0].Advance, 9);
        Assert.Equal(0, Read(font, "B")[0].Advance);
    }

    [Fact]
    public void NoProgramNoWidths_TakesTheMetricsOfTheStandInFont()
    {
        // A bare Tahoma: no program, no descriptor, no /Widths. Helvetica stands in for it, so its AFM gives the
        // advances (H 722, e 556). With a serif flag Times stands in (H 722, e 444). /Widths still wins.
        var bare = Factory.Create(Dict(("Subtype", N("TrueType")), ("BaseFont", N("Tahoma"))), R);
        Assert.Equal(0.722, Read(bare, "H")[0].Advance, 9);
        Assert.Equal(0.556, Read(bare, "e")[0].Advance, 9);

        var serif = Factory.Create(Dict(("Subtype", N("TrueType")), ("BaseFont", N("Georgia")),
            ("FontDescriptor", Dict(("Flags", Int(2 | 32))))), R);
        Assert.Equal(0.444, Read(serif, "e")[0].Advance, 9);

        var withWidths = Factory.Create(Dict(("Subtype", N("TrueType")), ("BaseFont", N("Tahoma")),
            ("FirstChar", Int(72)), ("Widths", Arr(Int(300)))), R);
        Assert.Equal(0.3, Read(withWidths, "H")[0].Advance, 9);
    }

    [Fact]
    public void NoProgram_GlyphWiderThanItsWidth_IsSqueezedNeverStretched()
    {
        // Arial Narrow left out of the file: Helvetica stands in. A is given a narrower width than Helvetica's, so
        // its outline is squeezed sideways to that width. B is given a wider one and C a width of 0: both stay as
        // they are. The advances are always the font's own.
        var helvetica = SubstituteFonts.Open("Helvetica", DecodeLimits.Default)!;
        int a = helvetica.TrueType!.MapCharacter(3, 1, 'A'), b = helvetica.TrueType.MapCharacter(3, 1, 'B');
        double advanceA = helvetica.GetAdvance(a)!.Value;
        double narrow = Math.Round(advanceA * 0.8);
        var font = Factory.Create(Dict(("Subtype", N("TrueType")), ("BaseFont", N("ArialNarrow")),
            ("FirstChar", Int(65)), ("Widths", Arr(Int((int)narrow), Int(900), Int(0)))), R);
        var runs = Read(font, "ABC");
        Assert.True(runs[0].GlyphId >= 1 << 24);
        Assert.Equal(b, runs[1].GlyphId);
        Assert.Equal(helvetica.TrueType.MapCharacter(3, 1, 'C'), runs[2].GlyphId);
        Assert.Equal([narrow / 1000, 0.9, 0], runs.Select(r => r.Advance));

        var plain = new PdfPath();
        helvetica.WriteOutline(a, plain);
        var squeezed = new PdfPath();
        font.WriteOutline(runs[0].GlyphId, squeezed);
        double scale = narrow / advanceA;
        Assert.Equal(plain.Points.Count, squeezed.Points.Count);
        for (int i = 0; i < plain.Points.Count; i += 2)
        {
            Assert.Equal(plain.Points[i] * scale, squeezed.Points[i], 9);   // x squeezed
            Assert.Equal(plain.Points[i + 1], squeezed.Points[i + 1], 9);   // y untouched
        }
        Assert.Equal("A", font.ToUnicode(65));
    }

    [Theory]
    [InlineData("Helvetica,Bold")]
    [InlineData("Arial")]
    [InlineData("TimesNewRoman")]
    public void NoProgram_StandardFontWithANarrowWidth_IsNotSqueezed(string baseFont)
    {
        // The substitute is the standard font itself, so a small width is spacing (often made up with Tc), not a
        // narrow design: the glyph is drawn as it is, at the font's own advance.
        var font = Factory.Create(Dict(("Subtype", N("TrueType")), ("BaseFont", N(baseFont)),
            ("FirstChar", Int(115)), ("Widths", Arr(Int(326)))), R);
        var runs = Read(font, "s");
        Assert.InRange(runs[0].GlyphId, 1, (1 << 24) - 1);
        Assert.Equal(0.326, runs[0].Advance, 9);
    }

    [Fact]
    public void HostileDictionaries_NeverThrow()
    {
        PdfDictionary[] fonts =
        [
            PdfDictionary.Empty,
            Dict(("Subtype", Int(5)), ("Widths", N("x")), ("FirstChar", new PdfReal(double.NaN))),
            Dict(("Subtype", N("TrueType")), ("FontDescriptor", Int(1)), ("Encoding", Arr(Int(1)))),
            Dict(("Subtype", N("Type1")), ("Encoding", Dict(("Differences", Arr(Int(-5), N("A"), Int(300), N("B"), Int(255), N("x"), N("y")))))),
            Dict(("Subtype", N("Type1")), ("Widths", Arr(new PdfReal(double.PositiveInfinity))), ("FirstChar", Int(long.MinValue))),
        ];
        foreach (var dict in fonts)
        {
            var font = Factory.Create(dict, R);
            Assert.Single(Read(font, "A"));
        }
        // A resolver that fails while decoding the program still gives a font.
        var failing = new FailingResolver();
        var f = Factory.Create(Font("TrueType", "FontFile2", TrueTypeProgram(), widths: Arr(Int(500))), failing);
        Assert.Equal(0.5, Read(f, "A")[0].Advance);
    }

    [Fact]
    public void ReadGlyph_AlwaysMovesOn()
    {
        var font = Factory.Create(PdfDictionary.Empty, R);
        int pos = 5;
        font.ReadGlyph([1, 2], ref pos);
        Assert.Equal(6, pos);
    }

    private sealed class FailingResolver : IPdfResolver
    {
        public DecodeLimits Limits => DecodeLimits.Default;
        public PdfObject Resolve(PdfObject? obj) => obj ?? PdfNull.Instance;
        public byte[] DecodeStream(PdfStream stream) => throw new PdfFormatException("broken");
    }

    [Fact]
    public void TrueType_GlyphIsPlacedByItsLeftSideBearing()
    {
        // The square starts at x = 400 font units but hmtx gives a bearing of 0: the origin is at x = 400.
        var shifted = TrueTypeBuilder.SimpleGlyph([(400, 0, true), (1000, 0, true), (1000, 1400, true), (400, 1400, true)]);
        var program = TrueTypeBuilder.Build([[], shifted], [1000, 1200], [0, 0], 2, TrueTypeBuilder.Cmap('A', 'A', 1, 1));
        var font = Factory.Create(Font("TrueType", "FontFile2", program, encoding: N("WinAnsiEncoding"), widths: Arr(Int(600))), R);
        var path = new PdfPath();
        font.WriteOutline(Read(font, "A")[0].GlyphId, path);
        Assert.Equal([0.0, 0, 300, 0, 300, 700, 0, 700], path.Points);
    }
}
