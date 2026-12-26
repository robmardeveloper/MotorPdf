using System.Text;
using MotorPdf.Codecs.Fonts;
using static MotorPdf.Codecs.Tests.TestResolver;

namespace MotorPdf.Codecs.Tests;

public class Type3FontTests
{
    private static readonly PdfFontFactory Factory = new();
    private static readonly TestResolver R = new();

    private static PdfName N(string s) => PdfName.Get(s);
    private static PdfArray Arr(params PdfObject[] items) => new(items);
    private static PdfStream Proc(string ops) => new(PdfDictionary.Empty, Encoding.ASCII.GetBytes(ops));

    private static readonly PdfStream Square = Proc("500 0 d0 0 0 500 500 re f");
    private static readonly PdfStream Triangle = Proc("300 0 d0 0 0 m 300 0 l 150 300 l f");
    private static readonly PdfDictionary Resources = Dict(("ProcSet", Arr(N("PDF"))));

    private static PdfDictionary Type3(PdfArray? fontMatrix = null, params (string, PdfObject)[] extra)
    {
        var entries = new List<(string, PdfObject)>
        {
            ("Type", N("Font")), ("Subtype", N("Type3")),
            ("FontMatrix", fontMatrix ?? Arr(new PdfReal(0.001), Int(0), Int(0), new PdfReal(0.001), Int(0), Int(0))),
            ("CharProcs", Dict(("square", Square), ("triangle", Triangle))),
            ("Encoding", Dict(("Differences", Arr(Int(65), N("square"), N("triangle"), N("missing"))))),
            ("FirstChar", Int(65)), ("Widths", Arr(Int(500), Int(300), Int(700))),
            ("Resources", Resources),
        };
        entries.AddRange(extra);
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
    public void ProceduresWidthsAndResources()
    {
        var font = Factory.Create(Type3(), R);
        Assert.Same(Square, font.GetType3Procedure('A'));
        Assert.Same(Triangle, font.GetType3Procedure('B'));
        Assert.Null(font.GetType3Procedure('C'));   // named in the encoding but not in CharProcs
        Assert.Null(font.GetType3Procedure('Z'));
        Assert.Null(font.GetType3Procedure(-1));
        Assert.Same(Resources, font.Type3Resources);

        var runs = Read(font, "AB Z");
        Assert.Equal([65, 66, 32, 90], runs.Select(g => g.GlyphId));   // the glyph id is the code
        Assert.Equal([0.5, 0.3, 0, 0], runs.Select(g => g.Advance));
        Assert.Equal([false, false, true, false], runs.Select(g => g.IsSingleByteSpace));
        Assert.False(font.IsVertical);
        Assert.Equal(new Matrix(0.001, 0, 0, 0.001, 0, 0), font.FontMatrix);
    }

    [Fact]
    public void AdvanceGoesThroughTheFontMatrix()
    {
        // A glyph space of 1/100 with a skew: the advance is the x of (w, 0) through the matrix, w times A.
        var font = Factory.Create(Type3(Arr(new PdfReal(0.01), Int(0), new PdfReal(0.002), new PdfReal(0.01), Int(5), Int(7))), R);
        Assert.Equal(new Matrix(0.01, 0, 0.002, 0.01, 5, 7), font.FontMatrix);
        Assert.Equal(5.0, Read(font, "A")[0].Advance, 12);
    }

    [Fact]
    public void BadFontMatrix_UsesTheDefault()
    {
        foreach (var matrix in new[] { Arr(Int(0), Int(0), Int(0), Int(0), Int(0), Int(0)), Arr(Int(1), Int(0)), Arr(N("a"), Int(0), Int(0), Int(1), Int(0), Int(0)) })
            Assert.Equal(new Matrix(0.001, 0, 0, 0.001, 0, 0), Factory.Create(Type3(matrix), R).FontMatrix);
    }

    [Fact]
    public void ToUnicode_FromNamesAndCMap()
    {
        var font = Factory.Create(Type3(), R);
        Assert.Null(font.ToUnicode('A'));   // "square" is not a known glyph name
        var cmap = new PdfStream(PdfDictionary.Empty, Encoding.ASCII.GetBytes("1 beginbfchar <41> <25A0> endbfchar"));
        Assert.Equal("■", Factory.Create(Type3(null, ("ToUnicode", cmap)), R).ToUnicode('A'));
    }

    [Fact]
    public void HostileDictionaries_NeverThrow()
    {
        PdfDictionary[] fonts =
        [
            Dict(("Subtype", N("Type3"))),
            Dict(("Subtype", N("Type3")), ("CharProcs", Int(1)), ("Encoding", N("WinAnsiEncoding")), ("Widths", Arr(new PdfReal(double.NaN)))),
            Dict(("Subtype", N("Type3")), ("CharProcs", Dict(("A", Int(3)))), ("Encoding", Dict(("Differences", Arr(Int(65), N("A"))))),
                ("FontMatrix", Arr(new PdfReal(1e308), Int(0), Int(0), new PdfReal(1e308), Int(0), Int(0))), ("Widths", Arr(new PdfReal(1e308))), ("FirstChar", Int(65))),
        ];
        foreach (var dict in fonts)
        {
            var font = Factory.Create(dict, R);
            var g = Read(font, "A")[0];
            Assert.True(double.IsFinite(g.Advance));
            Assert.Null(font.GetType3Procedure('A'));
        }
    }
}
