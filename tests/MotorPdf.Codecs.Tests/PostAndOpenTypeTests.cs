using System.Text;
using MotorPdf.Codecs.Fonts;
using static MotorPdf.Codecs.Tests.TestResolver;

namespace MotorPdf.Codecs.Tests;

/// <summary>Glyph names from the TrueType post table, CID-keyed CFF, and OpenType programs under FontFile3.</summary>
public class PostAndOpenTypeTests
{
    private static readonly PdfFontFactory Factory = new();
    private static readonly TestResolver R = new();

    private static readonly byte[] Square = TrueTypeBuilder.SimpleGlyph([(0, 0, true), (1000, 0, true), (1000, 1400, true), (0, 1400, true)]);
    private static readonly byte[] NoCmap = new Bytes().U16(0).U16(0).ToArray();

    // ---------------- post table builders ----------------

    private static Bytes PostHeader(uint version) =>
        new Bytes().U32(version).U32(0).I16(-100).I16(50).U32(0).U32(0).U32(0).U32(0).U32(0);

    private static byte[] PostV2(int declared, int[] indices, params string[] strings)
    {
        var b = PostHeader(0x00020000).U16(declared);
        foreach (int i in indices) b.U16(i);
        foreach (var s in strings) b.U8(s.Length).Raw(Encoding.Latin1.GetBytes(s));
        return b.ToArray();
    }

    // Glyph 0 .notdef, 1 "Alpha.alt" (first string), 2 "A" (Mac index 36), 3 "uni00E9" (second string).
    private static byte[] NamedPost() => PostV2(4, [0, 258, 36, 259], "Alpha.alt", "uni00E9");

    private static byte[] FourGlyphs(byte[] cmap, byte[]? post) => TrueTypeBuilder.Build(
        [[], Square, Square, Square], [1000, 1200, 1400, 1600], cmap, post is null ? [] : [("post", post)]);

    private static TrueTypeFont Parse(byte[] post) => TrueTypeFont.Parse(FourGlyphs(NoCmap, post), DecodeLimits.Default);

    // ---------------- post ----------------

    [Fact]
    public void PostVersion2_StandardAndCustomNames()
    {
        var f = Parse(NamedPost());
        Assert.Equal([".notdef", "Alpha.alt", "A", "uni00E9"], Enumerable.Range(0, 4).Select(f.GlyphName));
        Assert.Null(f.GlyphName(4));
        Assert.Null(f.GlyphName(-1));
        Assert.Equal(2, f.GlyphIdForName("A"));
        Assert.Equal(3, f.GlyphIdForName("uni00E9"));
        Assert.Equal(-1, f.GlyphIdForName("B"));
    }

    [Fact]
    public void PostVersion1_IsTheMacStandardOrder()
    {
        var f = Parse(PostHeader(0x00010000).ToArray());
        Assert.Equal([".notdef", ".null", "nonmarkingreturn", "space"], Enumerable.Range(0, 4).Select(f.GlyphName));
        Assert.Null(f.GlyphName(4));             // only as many names as the font has glyphs
        Assert.Equal(3, f.GlyphIdForName("space"));
        Assert.Equal(-1, f.GlyphIdForName("A")); // glyph 36 is past the font
    }

    [Fact]
    public void PostVersion25_OffsetsIntoTheStandardOrder()
    {
        // Glyph g is standard name g + offset: .notdef, then A, B (36, 37) and an offset that falls outside.
        var post = PostHeader(0x00025000).U16(4).U8(0).U8(35).U8(35).U8(unchecked((byte)-100)).ToArray();
        var f = Parse(post);
        Assert.Equal([".notdef", "A", "B", null], Enumerable.Range(0, 4).Select(f.GlyphName));
    }

    [Fact]
    public void PostVersion3_HasNoNames()
    {
        var f = Parse(PostHeader(0x00030000).ToArray());
        Assert.Null(f.GlyphName(1));
        Assert.Equal(-1, f.GlyphIdForName(".notdef"));
    }

    [Theory]
    [InlineData(1000)]   // more glyphs declared than the table holds
    [InlineData(3)]
    public void DamagedPost_GivesWhatIsThere(int declared)
    {
        // The second string says 200 bytes but the table ends first.
        var post = PostV2(declared, [0, 258, 259], "x");
        post = [.. post, 200, (byte)'y'];
        var f = Parse(post);
        Assert.Equal(".notdef", f.GlyphName(0));
        if (declared == 3) Assert.Equal("x", f.GlyphName(1));
        Assert.Null(f.GlyphName(2));             // its string is cut off
        Assert.Null(Parse([1, 2, 3]).GlyphName(0));
        Assert.Null(Parse(PostHeader(0x00020000).ToArray()).GlyphName(0)); // no count at all
    }

    // ---------------- post in fonts ----------------

    private static PdfStream Stream(byte[] data, params (string, PdfObject)[] entries) => new(Dict(entries), data);
    private static PdfName N(string s) => PdfName.Get(s);
    private static PdfArray Arr(params PdfObject[] items) => new(items);

    private static PdfDictionary Simple(string subtype, string fileKey, PdfStream program, int flags, PdfObject? encoding = null)
    {
        var descriptor = Dict(("Type", N("FontDescriptor")), ("Flags", Int(flags)), (fileKey, program));
        var entries = new List<(string, PdfObject)> { ("Type", N("Font")), ("Subtype", N(subtype)), ("FontDescriptor", descriptor) };
        if (encoding is not null) entries.Add(("Encoding", encoding));
        return Dict([.. entries]);
    }

    private static PdfDictionary Type0(string cidSubtype, string fileKey, PdfStream program, params (string, PdfObject)[] cidEntries)
    {
        var descriptor = Dict(("Type", N("FontDescriptor")), ("Flags", Int(4)), (fileKey, program));
        var cid = new List<(string, PdfObject)> { ("Type", N("Font")), ("Subtype", N(cidSubtype)), ("FontDescriptor", descriptor) };
        cid.AddRange(cidEntries);
        return Dict(("Type", N("Font")), ("Subtype", N("Type0")), ("Encoding", N("Identity-H")), ("DescendantFonts", Arr(Dict([.. cid]))));
    }

    private static List<int> Glyphs(IPdfFont font, params byte[] bytes)
    {
        var glyphs = new List<int>();
        int pos = 0;
        while (pos < bytes.Length) glyphs.Add(font.ReadGlyph(bytes, ref pos).GlyphId);
        return glyphs;
    }

    [Fact]
    public void NonsymbolicTrueTypeWithoutCmap_FindsTheGlyphByItsPostName()
    {
        var font = Factory.Create(Simple("TrueType", "FontFile2", Stream(FourGlyphs(NoCmap, NamedPost())), 32, N("WinAnsiEncoding")), R);
        Assert.Equal([2, 0], Glyphs(font, (byte)'A', (byte)'B'));   // B has no post name and code 66 is past the font
        Assert.Equal("A", font.ToUnicode('A'));
    }

    [Fact]
    public void SymbolicTrueType_TextFromThePostNames()
    {
        var font = Factory.Create(Simple("TrueType", "FontFile2", Stream(FourGlyphs(NoCmap, NamedPost())), 4), R);
        Assert.Equal([1, 3], Glyphs(font, 1, 3));
        Assert.Equal("Α", font.ToUnicode(1));   // Alpha.alt: the suffix is dropped
        Assert.Equal("é", font.ToUnicode(3));
        Assert.Null(font.ToUnicode(0));
    }

    [Fact]
    public void CidFontType2WithoutCmap_TextFromThePostNames()
    {
        var font = Factory.Create(Type0("CIDFontType2", "FontFile2", Stream(FourGlyphs(NoCmap, NamedPost()))), R);
        Assert.Equal("é", font.ToUnicode(3));
        Assert.Equal("A", font.ToUnicode(2));
        Assert.Null(font.ToUnicode(0));
    }

    // ---------------- CID-keyed CFF ----------------

    private static readonly byte[] Stroke = CffBuilder.Cs(0, 0, "rmoveto", 10, 0, "rlineto", "endchar");

    // Glyph 1 is CID 5 in font DICT 0 (default width 300), glyph 2 is CID 9 in font DICT 1 (default width 700).
    private static byte[] CidCff() => CffBuilder.BuildCid([CffBuilder.Cs("endchar"), Stroke, Stroke], [5, 9], [0, 0, 1], [300, 700]);

    [Fact]
    public void CidCff_CharsetAndFdSelect()
    {
        var cff = CffFont.Parse(CidCff(), DecodeLimits.Default);
        Assert.True(cff.IsCidFont);
        Assert.Equal(3, cff.NumGlyphs);
        Assert.Equal([0, 1, 2, 0, 0], new[] { 0, 5, 9, 7, 100000 }.Select(cff.GlyphIdForCid));
        Assert.Equal(300, cff.GetAdvance(1));
        Assert.Equal(700, cff.GetAdvance(2));
        Assert.Null(cff.GlyphName(1));                 // CID fonts have no glyph names
        var path = new PdfPath();
        Assert.True(cff.WriteOutline(2, path));
        Assert.Equal([0.0, 0, 10, 0], path.Points);
    }

    [Fact]
    public void CidCffInCidFontType0_GlyphByCid()
    {
        var font = Factory.Create(Type0("CIDFontType0", "FontFile3", Stream(CidCff(), ("Subtype", N("CIDFontType0C"))),
            ("W", Arr(Int(5), Arr(Int(450))))), R);
        Assert.Equal([1, 2, 0], Glyphs(font, 0, 5, 0, 9, 0, 7));
        var path = new PdfPath();
        font.WriteOutline(1, path);
        Assert.False(path.IsEmpty);
    }

    [Fact]
    public void EmbeddedCMap_NotdefMappingsAndInvalidCodes()
    {
        // 9.7.6.3. Codes 00 to 7F are valid. 01 is CID 5 (glyph 1). 02 is CID 7, which has no glyph, so its notdef
        // mapping CID 9 (glyph 2) is drawn. 03 has only a notdef mapping. 04 has nothing and takes CID 0.
        // 83 is invalid: its own cidchar is not used, its notdef mapping is.
        var cmap = System.Text.Encoding.ASCII.GetBytes("""
            1 begincodespacerange <00> <7F> endcodespacerange
            3 begincidchar <01> 5 <02> 7 <83> 5 endcidchar
            3 beginnotdefchar <02> 9 <03> 9 <83> 9 endnotdefchar
            """);
        var descriptor = Dict(("Type", N("FontDescriptor")), ("Flags", Int(4)), ("FontFile3", Stream(CidCff(), ("Subtype", N("CIDFontType0C")))));
        var cid = Dict(("Type", N("Font")), ("Subtype", N("CIDFontType0")), ("FontDescriptor", descriptor));
        var font = Factory.Create(Dict(("Type", N("Font")), ("Subtype", N("Type0")), ("Encoding", Stream(cmap)),
            ("DescendantFonts", Arr(cid))), R);
        Assert.Equal([1, 2, 2, 0, 2], Glyphs(font, 1, 2, 3, 4, 0x83));
    }

    // ---------------- OpenType ----------------

    private static byte[] Otto(byte[] sfnt)
    {
        "OTTO"u8.CopyTo(sfnt);
        return sfnt;
    }

    [Fact]
    public void OpenTypeWithCidCff_InCidFontType0()
    {
        // OTTO with a CID-keyed CFF table: outlines and CIDs from the CFF, text from the sfnt cmap.
        var program = Otto(TrueTypeBuilder.Build([[], [], []], [0, 0, 0], TrueTypeBuilder.Cmap('A', 'B', 0x1F600, 2), ("CFF ", CidCff())));
        var opened = FontProgram.Open(program, DecodeLimits.Default);
        Assert.NotNull(opened.Cff);
        Assert.True(opened.Cff!.IsCidFont);

        var font = Factory.Create(Type0("CIDFontType0", "FontFile3", Stream(program, ("Subtype", N("OpenType"))),
            ("DW", Int(1000))), R);
        Assert.Equal([1, 2], Glyphs(font, 0, 5, 0, 9));
        Assert.Equal("A", font.ToUnicode(5));   // CID 5 is glyph 1, which the cmap gives to 'A'
        var path = new PdfPath();
        font.WriteOutline(2, path);
        Assert.Equal([0.0, 0, 10, 0], path.Points);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OpenTypeWithNameKeyedCff_InCidFontType0_TakesTheGlyphFromTheTextWhenTheCidsDisagree(bool ownNumbering)
    {
        // A CFF that is not CID-keyed has no charset for CIDs: the CID is the glyph, unless the ToUnicode text and the
        // sfnt cmap ('A' is glyph 1, 'B' glyph 2) show that the writer numbered the CIDs its own way.
        var glyphs = new byte[4][];
        for (int g = 0; g < glyphs.Length; g++) glyphs[g] = CffBuilder.Cs("endchar");
        var program = Otto(TrueTypeBuilder.Build([[], [], [], []], [0, 0, 0, 0], TrueTypeBuilder.Cmap('A', 'B', 0x1F600, 2),
            ("CFF ", CffBuilder.Build(glyphs, [], []))));
        string pairs = ownNumbering ? "<0003> <0041>\n<0001> <0042>" : "<0001> <0041>\n<0002> <0042>";
        var toUnicode = Encoding.ASCII.GetBytes(
            $"begincmap\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n2 beginbfchar\n{pairs}\nendbfchar\nendcmap");
        // A CIDToGIDMap belongs to CIDFontType2 only (9.7.4.2): here it is ignored.
        var cidToGid = new byte[] { 0, 3, 0, 3, 0, 3, 0, 3 };
        var descriptor = Dict(("Type", N("FontDescriptor")), ("Flags", Int(4)), ("FontFile3", Stream(program, ("Subtype", N("OpenType")))));
        var cid = Dict(("Type", N("Font")), ("Subtype", N("CIDFontType0")), ("FontDescriptor", descriptor),
            ("CIDToGIDMap", Stream(cidToGid)));
        var font = Factory.Create(Dict(("Type", N("Font")), ("Subtype", N("Type0")), ("Encoding", N("Identity-H")),
            ("DescendantFonts", Arr(cid)), ("ToUnicode", Stream(toUnicode))), R);
        Assert.Equal(ownNumbering ? [1, 2, 2] : [3, 1, 2], Glyphs(font, 0, 3, 0, 1, 0, 2));
    }

    [Fact]
    public void OpenTypeWithNameKeyedCff_InASimpleFont()
    {
        // ISOAdobe charset: glyph 34 is "A". The sfnt has its own cmap too, but the CFF names come first.
        var glyphs = new byte[35][];
        for (int g = 0; g < glyphs.Length; g++) glyphs[g] = g == 34 ? Stroke : CffBuilder.Cs("endchar");
        var program = Otto(TrueTypeBuilder.Build([[], [], []], [0, 0, 0], TrueTypeBuilder.Cmap('A', 'B', 0x1F600, 2),
            ("CFF ", CffBuilder.Build(glyphs, [], []))));
        var font = Factory.Create(Simple("Type1", "FontFile3", Stream(program, ("Subtype", N("OpenType"))), 32, N("WinAnsiEncoding")), R);
        Assert.Equal([34, 2], Glyphs(font, (byte)'A', (byte)'B'));   // B is not in the CFF: found through the cmap
        var path = new PdfPath();
        font.WriteOutline(34, path);
        Assert.Equal([0.0, 0, 10, 0], path.Points);
    }

    /// <summary>
    /// The cmap of a symbolic subset as word processors write it: (1,0) gives codes 'A', 'B' and 0x96 (the en dash in
    /// WinAnsi) to glyphs 1, 2 and 3, and (3,0) gives 0xF041 to 0xF043 to glyphs 1, 2 and 3, so code 'C' is glyph 3 there.
    /// </summary>
    private static byte[] SymbolicSubsetCmap()
    {
        var f0 = new Bytes().U16(0).U16(262).U16(0);
        for (int i = 0; i < 256; i++) f0.U8(i switch { 'A' => 1, 'B' => 2, 0x96 => 3, _ => 0 });
        var f4 = new Bytes().U16(4).U16(32).U16(0).U16(4).U16(4).U16(1).U16(0)
            .U16(0xF043).U16(0xFFFF)        // end codes
            .U16(0)                         // reserved pad
            .U16(0xF041).U16(0xFFFF)        // start codes
            .I16(unchecked((short)(1 - 0xF041))).I16(1)
            .U16(0).U16(0);                 // range offsets
        var subtables = new (int P, int E, byte[] D)[] { (1, 0, f0.ToArray()), (3, 0, f4.ToArray()) };
        var cmap = new Bytes().U16(0).U16(subtables.Length);
        int offset = 4 + subtables.Length * 8;
        foreach (var (p, e, d) in subtables) { cmap.U16(p).U16(e).U32(offset); offset += d.Length; }
        foreach (var (_, _, d) in subtables) cmap.Raw(d);
        return cmap.ToArray();
    }

    [Fact]
    public void SymbolicTrueTypeWithNoNames_TextFromTheCodesOfTheMacCmap()
    {
        // No encoding, no ToUnicode and a version 3 post table (no names): the (1,0) cmap is the only clue.
        var font = Factory.Create(Simple("TrueType", "FontFile2",
            Stream(FourGlyphs(SymbolicSubsetCmap(), PostHeader(0x00030000).ToArray())), 4), R);
        Assert.Equal([1, 2, 3, 3], Glyphs(font, (byte)'A', (byte)'B', 0x96, (byte)'C'));
        Assert.Equal("A", font.ToUnicode('A'));
        Assert.Equal("B", font.ToUnicode('B'));
        Assert.Equal("–", font.ToUnicode(0x96));   // the en dash of WinAnsi, not the ñ of Mac Roman
        // 'C' is glyph 3 through (3,0), but (1,0) does not give 'C' that glyph, so the code says nothing about it.
        Assert.Null(font.ToUnicode('C'));
    }

    [Fact]
    public void OpenTypeWithGlyf_UnderFontFile3()
    {
        var program = FourGlyphs(TrueTypeBuilder.Cmap('A', 'C', 0x1F600, 2), null);
        var font = Factory.Create(Simple("TrueType", "FontFile3", Stream(program, ("Subtype", N("OpenType"))), 32, N("WinAnsiEncoding")), R);
        Assert.Equal([1, 2, 3], Glyphs(font, (byte)'A', (byte)'B', (byte)'C'));
        var path = new PdfPath();
        font.WriteOutline(1, path);
        Assert.False(path.IsEmpty);
    }
}
