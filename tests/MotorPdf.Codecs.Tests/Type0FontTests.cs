using System.Text;
using MotorPdf.Codecs.Fonts;
using static MotorPdf.Codecs.Tests.TestResolver;

namespace MotorPdf.Codecs.Tests;

public class Type0FontTests
{
    private static readonly PdfFontFactory Factory = new();
    private static readonly TestResolver R = new();

    private static readonly byte[] Square = TrueTypeBuilder.SimpleGlyph([(0, 0, true), (1000, 0, true), (1000, 1400, true), (0, 1400, true)]);

    // Glyphs 1, 2, 3 for 'A', 'B', 'C' in (3,1). Advances 1200, 1400, 1600 at 2000 units per em.
    private static byte[] TrueTypeProgram() => TrueTypeBuilder.Build(
        [[], Square, Square, Square], [1000, 1200, 1400, 1600], TrueTypeBuilder.Cmap('A', 'C', 0x1F600, 2));

    private static PdfName N(string s) => PdfName.Get(s);
    private static PdfArray Arr(params PdfObject[] items) => new(items);
    private static PdfStream Stream(string text, params (string, PdfObject)[] entries) => new(Dict(entries), Encoding.ASCII.GetBytes(text));

    private static PdfDictionary Type0(PdfObject encoding, string cidSubtype = "CIDFontType2", byte[]? program = null,
        string fileKey = "FontFile2", params (string, PdfObject)[] cidEntries)
    {
        var descriptor = new List<(string, PdfObject)> { ("Type", N("FontDescriptor")), ("Flags", Int(4)) };
        if (program is not null) descriptor.Add((fileKey, new PdfStream(PdfDictionary.Empty, program)));
        var cid = new List<(string, PdfObject)> { ("Type", N("Font")), ("Subtype", N(cidSubtype)), ("FontDescriptor", Dict([.. descriptor])) };
        cid.AddRange(cidEntries);
        return Dict(("Type", N("Font")), ("Subtype", N("Type0")), ("Encoding", encoding), ("DescendantFonts", Arr(Dict([.. cid]))));
    }

    private static List<GlyphRun> Read(IPdfFont font, params byte[] bytes)
    {
        var runs = new List<GlyphRun>();
        int pos = 0;
        while (pos < bytes.Length) runs.Add(font.ReadGlyph(bytes, ref pos));
        return runs;
    }

    [Fact]
    public void IdentityH_TwoBytesWithWidths()
    {
        var font = Factory.Create(Type0(N("Identity-H"), program: TrueTypeProgram(),
            cidEntries: [("DW", Int(500)), ("W", Arr(Int(1), Arr(Int(100), Int(200)), Int(3), Int(3), Int(300)))]), R);
        var runs = Read(font, 0, 1, 0, 2, 0, 3, 0, 9);
        Assert.Equal([1, 2, 3, 9], runs.Select(g => g.Code));
        Assert.Equal([1, 2, 3, 0], runs.Select(g => g.GlyphId));   // CID 9 is past the font: .notdef
        Assert.Equal([0.1, 0.2, 0.3, 0.5], runs.Select(g => g.Advance));
        Assert.All(runs, g => Assert.False(g.IsSingleByteSpace));
        Assert.False(font.IsVertical);
        var path = new PdfPath();
        font.WriteOutline(2, path);
        Assert.False(path.IsEmpty);
    }

    [Fact]
    public void CidToGidMapStream()
    {
        var map = new PdfStream(PdfDictionary.Empty, new byte[] { 0, 0, 0, 3, 0, 1 });   // CID 1 to glyph 3, CID 2 to glyph 1
        var font = Factory.Create(Type0(N("Identity-H"), program: TrueTypeProgram(), cidEntries: [("CIDToGIDMap", map)]), R);
        Assert.Equal([3, 1, 0], Read(font, 0, 1, 0, 2, 0, 7).Select(g => g.GlyphId));
    }

    [Fact]
    public void IdentityV_UsesW2AndDw2()
    {
        var font = Factory.Create(Type0(N("Identity-V"), program: TrueTypeProgram(),
            cidEntries: [("W", Arr(Int(1), Int(2), Int(600))), ("DW2", Arr(Int(900), Int(-1100))),
                ("W2", Arr(Int(2), Arr(Int(-800), Int(250), Int(700))))]), R);
        Assert.True(font.IsVertical);
        var runs = Read(font, 0, 1, 0, 2);
        // CID 1: defaults, vx is half the width. CID 2: from W2.
        Assert.Equal(new GlyphRun(1, 1, 0.6, -1.1, false, 0.3, 0.9), runs[0]);
        Assert.Equal(new GlyphRun(2, 2, 0.6, -0.8, false, 0.25, 0.7), runs[1]);
    }

    [Fact]
    public void EmbeddedCMap_MixedLengthsAndUseCMap()
    {
        var parent = Stream("1 begincodespacerange <00> <7F> endcodespacerange 1 begincidrange <20> <7F> 100 endcidrange");
        var cmap = Stream("1 begincodespacerange <8000> <FFFF> endcodespacerange 1 begincidchar <8141> 2 endcidchar /WMode 0 def",
            ("UseCMap", parent));
        var font = Factory.Create(Type0(cmap, program: TrueTypeProgram(),
            cidEntries: [("W", Arr(Int(100), Int(200), Int(450)))]), R);
        var runs = Read(font, 0x20, 0x81, 0x41, 0x41);
        Assert.Equal([0x20, 0x8141, 0x41], runs.Select(g => g.Code));
        Assert.Equal([true, false, false], runs.Select(g => g.IsSingleByteSpace));
        Assert.Equal([0.45, 1.0, 0.45], runs.Select(g => g.Advance));   // CIDs 100, 2 (default width), 133
        Assert.Equal(2, runs[1].GlyphId);
    }

    [Fact]
    public void StreamWModeMakesItVertical()
    {
        var cmap = Stream("1 begincodespacerange <0000> <FFFF> endcodespacerange 1 begincidrange <0000> <FFFF> 0 endcidrange",
            ("WMode", Int(1)));
        Assert.True(Factory.Create(Type0(cmap), R).IsVertical);
    }

    [Fact]
    public void NamedAdobeCMap_GivesTheCid()
    {
        // UniGB-UCS2-H maps U+0020..U+007E to CIDs 1..95, so 'B' is CID 35.
        var font = Factory.Create(Type0(N("UniGB-UCS2-H"), cidEntries: [("W", Arr(Int(35), Arr(Int(420))))]), R);
        var g = Read(font, 0, 0x42)[0];
        Assert.Equal(0x42, g.Code);
        Assert.Equal(0.42, g.Advance);
        Assert.True(Factory.Create(Type0(N("UniGB-UCS2-V")), R).IsVertical);
    }

    [Fact]
    public void UnknownUnicodeCMapName_FallsBackToTheUnicodeCmap()
    {
        var font = Factory.Create(Type0(N("Made-Up-UCS2-H"), program: TrueTypeProgram()), R);
        var runs = Read(font, 0, 0x42, 0xD8, 0x3D, 0xDE, 0x00);
        Assert.Equal([0x42, 0x1F600], runs.Select(g => g.Code));
        Assert.Equal([2, 2], runs.Select(g => g.GlyphId));   // (3,10) maps U+1F600 to glyph 2
        Assert.Equal(0.7, runs[0].Advance);                   // the program's width, since the CID is unknown
        Assert.Equal("B", font.ToUnicode(0x42));
        Assert.Equal("\U0001F600", font.ToUnicode(0x1F600));
    }

    [Fact]
    public void CffNameKeyedInCidFontType0_UsesCidAsGlyph()
    {
        var glyphs = new byte[5][];
        for (int g = 0; g < glyphs.Length; g++) glyphs[g] = CffBuilder.Cs(0, 0, "rmoveto", 10, 0, "rlineto", "endchar");
        var font = Factory.Create(Type0(N("Identity-H"), "CIDFontType0", CffBuilder.Build(glyphs, [], []), "FontFile3"), R);
        Assert.Equal([4, 0], Read(font, 0, 4, 0, 5).Select(g => g.GlyphId));
    }

    [Fact]
    public void ToUnicodeCMap()
    {
        var toUnicode = Stream("1 begincodespacerange <0000> <FFFF> endcodespacerange 1 beginbfrange <0001> <0003> <0041> endbfrange");
        var dict = Type0(N("Identity-H"), program: TrueTypeProgram());
        dict = Dict([.. dict.Entries.Select(e => (e.Key.Value, e.Value)), ("ToUnicode", toUnicode)]);
        var font = Factory.Create(dict, R);
        Assert.Equal("C", font.ToUnicode(3));
        Assert.Null(font.ToUnicode(4));
    }

    [Fact]
    public void NoToUnicode_TextFromTheFontCmap()
    {
        var map = new PdfStream(PdfDictionary.Empty, new byte[] { 0, 0, 0, 2, 0, 3, 0, 0 });   // CIDs 1, 2, 3 to glyphs 2, 3, 0
        var font = Factory.Create(Type0(N("Identity-H"), program: TrueTypeProgram(), cidEntries: [("CIDToGIDMap", map)]), R);
        Assert.Equal("B", font.ToUnicode(1));   // glyph 2 is both 'B' and U+1F600: the lowest wins
        Assert.Equal("C", font.ToUnicode(2));
        Assert.Null(font.ToUnicode(3));         // .notdef
        Assert.Null(font.ToUnicode(-1));
    }

    [Theory]
    [InlineData(new[] { 0, 180, 719, -32, 500 }, 0.719)]     // a range, then one CID inside it
    [InlineData(new[] { -32, 500, 0, 180, 719 }, 0.5)]       // one CID, then a range holding it (issue9915_reduced)
    [InlineData(new[] { 0, 10000, 300, -32, 500 }, 0.3)]     // a range too long for the table, then one CID inside it
    [InlineData(new[] { -32, 500, 0, 10000, 300 }, 0.5)]
    public void OverlappingWidths_TheFirstOneWritten_Wins(int[] entries, double expected)
    {
        // A negative number starts the form c [w]. Choice of ours: the standard does not say which entry counts.
        var w = new List<PdfObject>();
        for (int i = 0; i < entries.Length;)
            if (entries[i] < 0) { w.Add(Int(-entries[i])); w.Add(Arr(Int(entries[i + 1]))); i += 2; }
            else { w.Add(Int(entries[i])); w.Add(Int(entries[i + 1])); w.Add(Int(entries[i + 2])); i += 3; }
        var font = Factory.Create(Type0(N("Identity-H"), cidEntries: [("W", Arr([.. w]))]), R);
        Assert.Equal(expected, Read(font, 0, 32)[0].Advance);
    }

    [Fact]
    public void NoProgram_DrawsNothingButAdvances()
    {
        var font = Factory.Create(Type0(N("Identity-H"), cidEntries: [("DW", Int(800))]), R);
        var g = Read(font, 0, 1)[0];
        Assert.Equal(-1, g.GlyphId);
        Assert.Equal(0.8, g.Advance);
    }

    // A CIDFontType2 left out of the file, with ToUnicode: codes 1 'A', 2 "fi", 3 "Ab", 4 long s plus t, 5 Cyrillic
    // Zhe and 7 a Chinese character. Code 6 has no entry. Widths: CIDs 1 and 2 from W, the rest DW.
    private static IPdfFont NotEmbedded(string? ordering, string baseFont = "Arial,Bold")
    {
        var toUnicode = Stream("1 begincodespacerange <0000> <FFFF> endcodespacerange 6 beginbfchar "
            + "<0001> <0041> <0002> <00660069> <0003> <00410062> <0004> <017F0074> <0005> <0416> <0007> <4E2D> endbfchar");
        var cidEntries = new List<(string, PdfObject)> { ("BaseFont", N(baseFont)), ("DW", Int(700)), ("W", Arr(Int(1), Arr(Int(600), Int(550)))) };
        if (ordering is not null)
            cidEntries.Add(("CIDSystemInfo", Dict(("Registry", new PdfString("Adobe"u8.ToArray())),
                ("Ordering", new PdfString(Encoding.ASCII.GetBytes(ordering))), ("Supplement", Int(0)))));
        var dict = Type0(N("Identity-H"), cidEntries: [.. cidEntries]);
        return Factory.Create(Dict([.. dict.Entries.Select(e => (e.Key.Value, e.Value)), ("ToUnicode", toUnicode)]), R);
    }

    private static int SubstituteGlyph(string standard, int unicode) =>
        SubstituteFonts.Open(standard, DecodeLimits.Default)!.TrueType!.MapCharacter(3, 1, unicode);

    [Theory]
    [InlineData(null)]
    [InlineData("Identity")]
    public void NotEmbedded_WithToUnicode_DrawsTheSubstituteGlyphOfTheText(string? ordering)
    {
        var font = NotEmbedded(ordering);
        var g = Read(font, 0, 1)[0];
        int a = SubstituteGlyph("Helvetica-Bold", 'A');   // Arial,Bold stands in as Helvetica-Bold
        Assert.True(a > 0);
        Assert.Equal(a, g.GlyphId);
        Assert.Equal(0.6, g.Advance);                     // the width is the font's own, from W
        var path = new PdfPath();
        font.WriteOutline(g.GlyphId, path);
        Assert.False(path.IsEmpty);
    }

    [Fact]
    public void NotEmbedded_Ligature_TakesTheLigatureGlyphElseTheFirstCharacter()
    {
        var runs = Read(NotEmbedded(null), 0, 2, 0, 3, 0, 4);
        int fi = SubstituteGlyph("Helvetica-Bold", 0xFB01);
        Assert.True(fi > 0);
        Assert.Equal(fi, runs[0].GlyphId);                                    // "fi": the substitute has the ligature
        Assert.Equal(SubstituteGlyph("Helvetica-Bold", 'A'), runs[1].GlyphId); // "Ab" is no ligature: its first character
        int longST = SubstituteGlyph("Helvetica-Bold", 0xFB05);
        Assert.Equal(longST > 0 ? longST : SubstituteGlyph("Helvetica-Bold", 0x017F), runs[2].GlyphId);
        Assert.Equal([0.55, 0.7, 0.7], runs.Select(r => r.Advance));            // one glyph, one advance, from W and DW
    }

    [Fact]
    public void NotEmbedded_CodeWithoutToUnicodeEntry_DrawsNothingAndAdvancesByTheWidths()
    {
        var runs = Read(NotEmbedded(null), 0, 6, 0, 2);
        Assert.Equal(-1, runs[0].GlyphId);
        Assert.Equal(0.7, runs[0].Advance);   // DW
        Assert.Equal(0.55, runs[1].Advance);  // W
    }

    [Theory]
    [InlineData("Japan1")]
    [InlineData("GB1")]
    [InlineData("CNS1")]
    [InlineData("Korea1")]
    public void NotEmbedded_CjkCollection_StaysUndrawn(string ordering)
    {
        var g = Read(NotEmbedded(ordering), 0, 1)[0];
        Assert.Equal(-1, g.GlyphId);
        Assert.Equal(0.6, g.Advance);
    }

    [Fact]
    public void NotEmbedded_SubstituteFollowsTheNameAndFlags()
    {
        // No standard name: the flags choose. Flags 4 (symbolic, no serif, not fixed pitch) give Helvetica.
        var g = Read(NotEmbedded(null, "SomeSans"), 0, 1)[0];
        Assert.Equal(SubstituteGlyph("Helvetica", 'A'), g.GlyphId);
    }

    [Fact]
    public void NotEmbedded_CharacterTheSubstituteLacks_ComesFromTheReserve()
    {
        // TeX Gyre has no Cyrillic: Zhe comes from Liberation Sans Bold, as Arial,Bold is bold. A Chinese character
        // is in neither and draws nothing. 'A' still comes from TeX Gyre, the same glyph as before.
        var font = NotEmbedded(null);
        Assert.True(SubstituteGlyph("Helvetica-Bold", 0x0416) <= 0);
        var runs = Read(font, 0, 5, 0, 7, 0, 1);
        Assert.True(runs[0].GlyphId >= 1 << 24);
        var path = new PdfPath();
        font.WriteOutline(runs[0].GlyphId, path);
        Assert.False(path.IsEmpty);
        Assert.Equal(-1, runs[1].GlyphId);
        Assert.Equal(SubstituteGlyph("Helvetica-Bold", 'A'), runs[2].GlyphId);
        Assert.Equal([0.7, 0.7, 0.6], runs.Select(r => r.Advance));   // the widths stay the font's own
    }

    [Fact]
    public void NotEmbedded_NoToUnicode_ReadsTheCidAsAGlyphOfTheStandardOrder()
    {
        // Verdana left out of the file, Identity-H, no ToUnicode, no CIDToGIDMap: CID 57 is V and CID 3 the space
        // in the standard Macintosh order. CID 1 (.null) and CID 300 (past the 258 names) draw nothing.
        var font = Factory.Create(Type0(N("Identity-H"), cidEntries: [("BaseFont", N("Verdana")), ("DW", Int(500)), ("W", Arr(Int(57), Arr(Int(682))))]), R);
        var runs = Read(font, 0, 57, 0, 3, 0, 1, 1, 44);
        Assert.Equal(SubstituteGlyph("Helvetica", 'V'), runs[0].GlyphId);
        Assert.True(runs[0].GlyphId > 0);
        Assert.Equal(SubstituteGlyph("Helvetica", ' '), runs[1].GlyphId);
        Assert.Equal(-1, runs[2].GlyphId);
        Assert.Equal(-1, runs[3].GlyphId);
        Assert.Equal([0.682, 0.5, 0.5, 0.5], runs.Select(r => r.Advance));   // the widths stay the font's own
        Assert.Equal("V", font.ToUnicode(57));
    }

    [Fact]
    public void NotEmbedded_NoToUnicodeWithCidToGidMapOrCff_StaysUndrawn()
    {
        // With a CIDToGIDMap the CIDs are not the glyph numbers, and a CIDFontType0 has no glyph order to guess.
        var map = new PdfStream(PdfDictionary.Empty, new byte[] { 0, 0, 0, 57 });
        var mapped = Factory.Create(Type0(N("Identity-H"), cidEntries: [("BaseFont", N("Verdana")), ("CIDToGIDMap", map)]), R);
        Assert.Equal(-1, Read(mapped, 0, 1)[0].GlyphId);
        var cff = Factory.Create(Type0(N("Identity-H"), "CIDFontType0", cidEntries: [("BaseFont", N("Verdana"))]), R);
        Assert.Equal(-1, Read(cff, 0, 57)[0].GlyphId);
    }

    public static TheoryData<string> CidCMapsAsToUnicode => ["name", "stream"];

    [Theory]
    [MemberData(nameof(CidCMapsAsToUnicode))]
    public void NotEmbedded_CidCMapAsToUnicode_TakesTheCidAsTheCharacter(string form)
    {
        // The name Identity-H, or a stream with CIDs and no text: the CID of a code is its UCS-2 character.
        PdfObject toUnicode = form == "name" ? N("Identity-H")
            : Stream("1 begincodespacerange <0000> <FFFF> endcodespacerange 1 begincidrange <0000> <FFFF> 0 endcidrange");
        var dict = Type0(N("Identity-H"), cidEntries: [("BaseFont", N("Arial")), ("DW", Int(500))]);
        var font = Factory.Create(Dict([.. dict.Entries.Select(e => (e.Key.Value, e.Value)), ("ToUnicode", toUnicode)]), R);
        var runs = Read(font, 0x00, 0x41, 0x01, 0x1B, 0x00, 0x00);
        Assert.Equal(SubstituteGlyph("Helvetica", 'A'), runs[0].GlyphId);
        Assert.Equal(SubstituteGlyph("Helvetica", 0x11B), runs[1].GlyphId);   // e with caron
        Assert.True(runs[1].GlyphId > 0);
        Assert.Equal(-1, runs[2].GlyphId);                                    // CID 0 is no character
        Assert.Equal("A", font.ToUnicode(0x41));
        Assert.Equal("ě", font.ToUnicode(0x11B));
    }

    [Fact]
    public void HostileInput_NeverThrowsAndAlwaysMovesOn()
    {
        PdfDictionary[] fonts =
        [
            Dict(("Subtype", N("Type0"))),
            Dict(("Subtype", N("Type0")), ("Encoding", Int(3)), ("DescendantFonts", N("x"))),
            Dict(("Subtype", N("Type0")), ("DescendantFonts", Arr(Int(1)))),
            Type0(Stream("garbage <<>> [ ] ( begincodespacerange")),
            Type0(N("Identity-H"), cidEntries: [("W", Arr(Int(-5), Arr(Int(1)), Int(0), Int(int.MaxValue), Int(9), N("q"), Int(1), Int(2)))]),
            Type0(N("Identity-H"), cidEntries: [("W", Arr(Int(int.MaxValue), Arr(Int(1), Int(2), Int(3))))]),
            Type0(N("Identity-V"), cidEntries: [("W2", Arr(Int(0), Int(10), Int(1))), ("DW2", Arr(N("a"), N("b")))]),
            Type0(N("Identity-H"), program: TrueTypeProgram(), cidEntries: [("CIDToGIDMap", new PdfStream(PdfDictionary.Empty, new byte[] { 1 }))]),
        ];
        foreach (var dict in fonts)
        {
            var font = Factory.Create(dict, R);
            Assert.Equal(2, Read(font, 0, 1, 7).Count);   // a two-byte code, then the lone byte at the end
            int pos = 3;
            font.ReadGlyph([1, 2], ref pos);
            Assert.Equal(4, pos);
        }
    }

    [Fact]
    public void BigWidthRange_StaysARange()
    {
        var font = Factory.Create(Type0(N("Identity-H"), cidEntries: [("W", Arr(Int(0), Int(60000), Int(321)))]), R);
        Assert.Equal(0.321, Read(font, 0xEA, 0x60)[0].Advance);
    }

    [Fact]
    public void CidFontType2_GlyphIsPlacedByItsLeftSideBearing()
    {
        // As in a simple TrueType font: the square starts at x = 400 font units, its bearing is 0, so it moves left.
        var shifted = TrueTypeBuilder.SimpleGlyph([(400, 0, true), (1000, 0, true), (1000, 1400, true), (400, 1400, true)]);
        var program = TrueTypeBuilder.Build([[], shifted], [1000, 1200], [0, 0], 2, TrueTypeBuilder.Cmap('A', 'A', 1, 1));
        var font = Factory.Create(Type0(N("Identity-H"), program: program), R);
        var path = new PdfPath();
        font.WriteOutline(Read(font, 0, 1)[0].GlyphId, path);
        Assert.Equal([0.0, 0, 300, 0, 300, 700, 0, 700], path.Points);
    }
}
