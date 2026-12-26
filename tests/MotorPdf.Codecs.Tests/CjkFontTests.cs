using System.Buffers.Binary;
using System.Text;
using MotorPdf.Codecs.Fonts;
using static MotorPdf.Codecs.Tests.TestResolver;

namespace MotorPdf.Codecs.Tests;

/// <summary>
/// Adobe CJK fonts left out of the file, drawn with the CJK font given in the open options (CjkFonts). Small OpenType
/// fonts with CID-keyed CFF outlines, as Noto Sans CJK has, stand in for the real one. The tests at the end use the
/// real Noto Sans CJK when MOTORPDF_FUENTES_CJK names it, and are skipped otherwise.
/// </summary>
public class CjkFontTests
{
    private static readonly PdfFontFactory Factory = new();

    // ---------------- small fonts ----------------

    /// <summary>A name table with the PostScript name (ID 6) in a Windows record, or a Macintosh one.</summary>
    private static byte[] NameTable(string postScriptName, bool mac = false)
    {
        byte[] text = mac ? Encoding.Latin1.GetBytes(postScriptName) : Encoding.BigEndianUnicode.GetBytes(postScriptName);
        byte[] family = Encoding.BigEndianUnicode.GetBytes("Family");
        return new Bytes().U16(0).U16(2).U16(6 + 2 * 12)
            .U16(3).U16(1).U16(0x409).U16(1).U16(family.Length).U16(0)
            .U16(mac ? 1 : 3).U16(mac ? 0 : 1).U16(mac ? 0 : 0x409).U16(6).U16(text.Length).U16(family.Length)
            .Raw(family).Raw(text).ToArray();
    }

    /// <summary>
    /// OpenType with a CID-keyed CFF: 'A' is glyph 1 and 'B' glyph 2 (the cmap), each a stroke whose length tells the
    /// face apart.
    /// </summary>
    private static byte[] Face(string postScriptName, int stroke, bool mac = false)
    {
        var line = CffBuilder.Cs(0, 0, "rmoveto", stroke, 0, "rlineto", "endchar");
        var cff = CffBuilder.BuildCid([CffBuilder.Cs("endchar"), line, line], [1, 2], [0, 0, 0], [1000]);
        var font = TrueTypeBuilder.Build([[], [], []], [0, 0, 0], TrueTypeBuilder.Cmap('A', 'B', 0x1F600, 2),
            ("CFF ", cff), ("name", NameTable(postScriptName, mac)));
        "OTTO"u8.CopyTo(font);
        return font;
    }

    /// <summary>A "ttcf" collection of whole fonts: each table directory moved, its offsets counted from the start.</summary>
    private static byte[] Collection(params byte[][] fonts)
    {
        int at = 12 + 4 * fonts.Length;
        var c = new Bytes().Tag("ttcf").U32(0x00010000).U32(fonts.Length);
        var starts = new List<int>();
        foreach (var f in fonts) { starts.Add(at); at += (f.Length + 3) & ~3; }
        foreach (int s in starts) c.U32(s);
        for (int i = 0; i < fonts.Length; i++)
        {
            var f = (byte[])fonts[i].Clone();
            int n = BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(4));
            for (int t = 0; t < n; t++)
            {
                var offset = f.AsSpan(12 + t * 16 + 8);
                BinaryPrimitives.WriteUInt32BigEndian(offset, BinaryPrimitives.ReadUInt32BigEndian(offset) + (uint)starts[i]);
            }
            c.Raw(f).Pad4();
        }
        return c.ToArray();
    }

    private static readonly byte[] Noto = Collection(Face("NotoSansCJKkr-Regular", 7), Face("NotoSansCJKjp-Regular", 10),
        Face("NotoSansCJKjp-Bold", 20));

    private static double StrokeOf(FontProgram program, int glyph)
    {
        var path = new PdfPath();
        Assert.True(program.WriteOutline(glyph, path));
        return path.Points[2];
    }

    private static string TempFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "motorpdf-cjk-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    // ---------------- reading the faces ----------------

    [Fact]
    public void Collection_PicksTheFaceByItsPostScriptName()
    {
        foreach (var (name, stroke) in new[] { ("NotoSansCJKkr-Regular", 7), ("NotoSansCJKjp-Regular", 10), ("NotoSansCJKjp-Bold", 20) })
        {
            var face = CjkFonts.ReadFace(new MemoryStream(Noto), name);
            Assert.NotNull(face);
            Assert.Equal("OTTO"u8.ToArray(), face![..4]);
            var program = FontProgram.Open(face, DecodeLimits.Default);
            Assert.True(program.Cff!.IsCidFont);                       // the CFF table of that face, not of the first
            Assert.Equal(stroke, StrokeOf(program, 1));
            Assert.Equal(1, program.TrueType!.MapCharacter(3, 1, 'A'));
        }
        Assert.Null(CjkFonts.ReadFace(new MemoryStream(Noto), "NotoSansCJKsc-Regular"));
    }

    [Fact]
    public void Collection_AsAnEmbeddedProgram_ReadsTheCffOfTheFirstFace()
    {
        // A "ttcf" embedded in a PDF opens its first face, CFF outlines included.
        var program = FontProgram.Open(Noto, DecodeLimits.Default);
        Assert.True(program.Cff!.IsCidFont);
        Assert.Equal(7, StrokeOf(program, 1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SingleFont_IsTakenOnlyWithItsName(bool macName)
    {
        var font = Face("NotoSansCJKjp-Regular", 10, macName);
        var face = CjkFonts.ReadFace(new MemoryStream(font), "NotoSansCJKjp-Regular");
        Assert.NotNull(face);
        Assert.Equal(10, StrokeOf(FontProgram.Open(face!, DecodeLimits.Default), 2));
        Assert.Null(CjkFonts.ReadFace(new MemoryStream(font), "NotoSansCJKjp-Bold"));
    }

    [Fact]
    public void NotAFont_GivesNothing()
    {
        Assert.Null(CjkFonts.ReadFace(new MemoryStream(new byte[3]), "NotoSansCJKjp-Regular"));
        Assert.Null(CjkFonts.ReadFace(new MemoryStream(Encoding.ASCII.GetBytes("%PDF-1.7 not a font at all")), "NotoSansCJKjp-Regular"));
        var huge = new Bytes().Tag("ttcf").U32(0x00010000).U32(0x7FFFFFFF).ToArray();      // a count no collection has
        Assert.Null(CjkFonts.ReadFace(new MemoryStream(huge), "NotoSansCJKjp-Regular"));
        var cut = Noto[..(Noto.Length / 2)];                                               // tables past the end
        Assert.Null(CjkFonts.ReadFace(new MemoryStream(cut), "NotoSansCJKjp-Bold"));
        Assert.Null(CjkFonts.Face(Path.Combine(TempFolder(), "missing.ttc"), "NotoSansCJKjp-Regular"));
    }

    [Theory]
    [InlineData("Japan1", false, "NotoSansCJKjp-Regular")]
    [InlineData("GB1", false, "NotoSansCJKsc-Regular")]
    [InlineData("CNS1", true, "NotoSansCJKtc-Bold")]
    [InlineData("Korea1", false, "NotoSansCJKkr-Regular")]
    [InlineData("KR", true, "NotoSansCJKkr-Bold")]
    [InlineData("Identity", false, null)]
    [InlineData("Manga1", false, null)]
    public void FaceName_ByCollection(string ordering, bool bold, string? name)
    {
        Assert.Equal(name, CjkFonts.FaceName("Adobe", ordering, bold));
        Assert.Null(CjkFonts.FaceName("Other", ordering, bold));
    }

    // ---------------- drawing a Type0 font ----------------

    private static PdfDictionary Type0(string ordering, string baseFont = "HeiseiKakuGo-W5", double? fontWeight = null)
    {
        var info = Dict(("Registry", new PdfString("Adobe"u8.ToArray())), ("Ordering", new PdfString(Encoding.ASCII.GetBytes(ordering))),
            ("Supplement", Int(6)));
        var descriptor = new List<(string, PdfObject)> { ("Type", PdfName.Get("FontDescriptor")), ("Flags", Int(4)) };
        if (fontWeight is { } w) descriptor.Add(("FontWeight", new PdfReal(w)));
        var cid = Dict(("Type", PdfName.Get("Font")), ("Subtype", PdfName.Get("CIDFontType0")), ("BaseFont", PdfName.Get(baseFont)),
            ("CIDSystemInfo", info), ("FontDescriptor", Dict([.. descriptor])));
        return Dict(("Type", PdfName.Get("Font")), ("Subtype", PdfName.Get("Type0")), ("BaseFont", PdfName.Get(baseFont)),
            ("Encoding", PdfName.Get("Identity-H")), ("DescendantFonts", new PdfArray([cid])));
    }

    private static int GlyphOf(IPdfFont font, int cid)
    {
        int pos = 0;
        return font.ReadGlyph([(byte)(cid >> 8), (byte)cid], ref pos).GlyphId;
    }

    private static double StrokeOf(IPdfFont font, int glyph)
    {
        var path = new PdfPath();
        font.WriteOutline(glyph, path);
        Assert.False(path.IsEmpty);
        return path.Points[2];
    }

    [Fact]
    public void LeftOutJapaneseFont_IsDrawnWithTheGivenCollection()
    {
        string file = Path.Combine(TempFolder(), "NotoSansCJK.ttc");
        File.WriteAllBytes(file, Noto);
        var r = new TestResolver { CjkFontPath = file };

        // Japan1 CID 34 is 'A' and CID 35 is 'B' (the UniJIS-UTF16-H CMap read backwards). CID 843 is あ, which this
        // small font lacks, and CID 0 has no character: both draw nothing. The advance stays the PDF's own.
        var font = Factory.Create(Type0("Japan1"), r);
        Assert.Equal([1, 2, -1, -1], new[] { 34, 35, 843, 0 }.Select(cid => GlyphOf(font, cid)));
        Assert.Equal(10, StrokeOf(font, 1));                 // the Japanese regular face
        Assert.Equal("A", font.ToUnicode(34));

        var bold = Factory.Create(Type0("Japan1", fontWeight: 700), r);
        Assert.Equal(20, StrokeOf(bold, GlyphOf(bold, 34))); // the Japanese bold face
        var boldByName = Factory.Create(Type0("Japan1", baseFont: "HeiseiKakuGo-Bold"), r);
        Assert.Equal(20, StrokeOf(boldByName, GlyphOf(boldByName, 34)));

        var korean = Factory.Create(Type0("Korea1"), r);     // Korea1 CID 34 is 'A' too
        Assert.Equal(7, StrokeOf(korean, GlyphOf(korean, 34)));

        var chinese = Factory.Create(Type0("GB1"), r);       // the collection has no Simplified Chinese face
        Assert.Equal(-1, GlyphOf(chinese, 34));
    }

    [Fact]
    public void LeftOutJapaneseFont_IsDrawnFromAFolderOfSingleFaces()
    {
        string folder = TempFolder();
        File.WriteAllBytes(Path.Combine(folder, "NotoSansCJKjp-Bold.otf"), Face("NotoSansCJKjp-Bold", 20));
        File.WriteAllBytes(Path.Combine(folder, "NotoSansCJKjp-Regular.otf"), Face("NotoSansCJKjp-Regular", 10));
        File.WriteAllBytes(Path.Combine(folder, "readme.txt"), "not a font"u8.ToArray());
        var r = new TestResolver { CjkFontPath = folder };

        var font = Factory.Create(Type0("Japan1"), r);
        Assert.Equal(10, StrokeOf(font, GlyphOf(font, 34)));
        var bold = Factory.Create(Type0("Japan1", fontWeight: 700), r);
        Assert.Equal(20, StrokeOf(bold, GlyphOf(bold, 34)));
    }

    [Fact]
    public void WithoutTheOption_NothingChanges()
    {
        // As before CjkFontPath existed: an Adobe CJK font left out of the file draws nothing, and keeps its text.
        var font = Factory.Create(Type0("Japan1"), new TestResolver());
        Assert.Equal(-1, GlyphOf(font, 34));
        Assert.Equal("A", font.ToUnicode(34));
        var path = new PdfPath();
        font.WriteOutline(1, path);
        Assert.True(path.IsEmpty);

        // a path with no font in it is the same
        var missing = Factory.Create(Type0("Japan1"), new TestResolver { CjkFontPath = Path.Combine(TempFolder(), "none.ttc") });
        Assert.Equal(-1, GlyphOf(missing, 34));
    }

    // ---------------- the real Noto Sans CJK ----------------

    private const string Variable = "MOTORPDF_FUENTES_CJK";

    private static string NotoPath()
    {
        string? path = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrEmpty(path) || !(File.Exists(path) || Directory.Exists(path)))
            Assert.Skip($"Skipped: Noto Sans CJK is not there. Set {Variable} to NotoSansCJK.ttc (see DESCARGAS.md).");
        return path;
    }

    [Theory]
    [InlineData("NotoSansCJKjp-Regular")]
    [InlineData("NotoSansCJKjp-Bold")]
    [InlineData("NotoSansCJKsc-Regular")]
    [InlineData("NotoSansCJKsc-Bold")]
    [InlineData("NotoSansCJKtc-Regular")]
    [InlineData("NotoSansCJKtc-Bold")]
    [InlineData("NotoSansCJKkr-Regular")]
    [InlineData("NotoSansCJKkr-Bold")]
    public void Noto_EachFaceOpensWithCffOutlines(string name)
    {
        var program = CjkFonts.Open(NotoPath(), name, DecodeLimits.Default);
        Assert.NotNull(program);
        Assert.True(program!.Cff!.IsCidFont);
        int glyph = program.TrueType!.MapCharacter(3, 10, '永');
        Assert.True(glyph > 0);
        var path = new PdfPath();
        Assert.True(program.WriteOutline(glyph, path));
        Assert.False(path.IsEmpty);
    }

    [Fact]
    public void Noto_EachCollectionDrawsItsCharacters()
    {
        var r = new TestResolver { CjkFontPath = NotoPath() };
        // One CID per collection with its character (CidToUnicodeTests checks the same CIDs).
        foreach (var (ordering, cid, text) in new[] { ("Japan1", 843, "あ"), ("GB1", 4162, "一"), ("CNS1", 595, "一"), ("Korea1", 1086, "가") })
        {
            var font = Factory.Create(Type0(ordering), r);
            Assert.Equal(text, font.ToUnicode(cid));
            int glyph = GlyphOf(font, cid);
            Assert.True(glyph > 0, ordering);
            var path = new PdfPath();
            font.WriteOutline(glyph, path);
            Assert.False(path.IsEmpty);
        }
    }

    [Fact]
    public void Noto_AFolderOfSingleFacesGivesTheSameFace()
    {
        string path = NotoPath();
        if (!File.Exists(path)) Assert.Skip("Skipped: needs the collection file.");
        var face = CjkFonts.Face(path, "NotoSansCJKjp-Regular");
        Assert.NotNull(face);
        string folder = TempFolder();
        File.WriteAllBytes(Path.Combine(folder, "NotoSansCJKjp-Regular.otf"), face!);
        Assert.Equal(face, CjkFonts.Face(folder, "NotoSansCJKjp-Regular"));
    }
}
