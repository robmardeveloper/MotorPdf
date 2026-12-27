using MotorPdf.Codecs.Fonts;
using static MotorPdf.Codecs.Tests.CffBuilder;

namespace MotorPdf.Codecs.Tests;

public class CffFontTests
{
    // With fewer than 1240 subroutines the bias is 107: subroutine 0 is called with -107.
    private static readonly byte[][] Globals =
    [
        Cs(0, 100, "rlineto", "return"),                     // g0: a line up
    ];

    private static readonly byte[][] Locals =
    [
        Cs(100, 0, "rlineto", -107, "callgsubr", "return"),  // l0: right, then g0
        Cs(-106, "callsubr", "return"),                     // l1: calls itself for ever
    ];

    private static readonly byte[][] Glyphs =
    [
        Cs("endchar"),                                                       // 0 .notdef, default width
        Cs(50, 10, 20, "rmoveto", 100, 0, 0, 100, -100, 0, "rlineto", "endchar"), // 1 width 600+50, a square
        Cs(0, 0, "rmoveto", -107, "callsubr", "endchar"),                   // 2 subroutines
        Cs(0, 0, "rmoveto", -106, "callsubr", "endchar"),                   // 3 endless recursion
        Cs(10, 20, 30, 40, "hstemhm", 5, 6, "hintmask", (byte)0xFF, 0, 0, "rmoveto", 10, 10, "rlineto", "endchar"), // 4 hints
        Cs(0, 0, "rmoveto", 10, 20, 30, 40, 50, 60, "rrcurveto", 10, 10, "rcurveline", "endchar"),            // 5 curves
        Cs(0, 0, "rmoveto", 10, 10, 10, 10, 10, 0, 10, 0, 10, -10, 10, -10, 50, "flex", "endchar"),          // 6 flex
        Cs(0, 0, "rmoveto", 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, "flex1", "endchar"),                          // 7 flex1
        Cs(0, 0, "rmoveto", 10, 20, 30, 40, 50, 60, 70, 80, 90, "hflex1", "endchar"),                        // 8 hflex1
        Cs(0, 0, "rmoveto", 2, 3, "add", 4, "mul", 0, "rlineto", "endchar"),                                 // 9 arithmetic
        Cs(0, 0, "rmoveto", 10, 20, "rlineto"),                                                              // 10 no endchar
        Cs("rmoveto", "endchar"),                                                                            // 11 no operands
    ];

    private static CffFont Font(byte[][]? glyphs = null, byte[][]? locals = null) =>
        CffFont.Parse(Build(glyphs ?? Glyphs, locals ?? Locals, Globals), DecodeLimits.Default);

    private static PdfPath Outline(int glyph, CffFont? font = null)
    {
        var path = new PdfPath();
        (font ?? Font()).WriteOutline(glyph, path);
        return path;
    }

    [Fact]
    public void Header()
    {
        var f = Font();
        Assert.Equal("Test", f.Name);
        Assert.False(f.IsCidFont);
        Assert.Equal(Glyphs.Length, f.NumGlyphs);
        Assert.Equal(0.001, f.FontMatrix.A);
    }

    [Fact]
    public void Widths_DefaultAndNominalPlusOperand()
    {
        var f = Font();
        Assert.Equal(500, f.GetAdvance(0)!.Value, 9);
        Assert.Equal(650, f.GetAdvance(1)!.Value, 9);
        Assert.Equal(500, f.GetAdvance(4)!.Value, 9);
    }

    [Fact]
    public void Square()
    {
        var p = Outline(1);
        Assert.Equal([PathVerb.MoveTo, PathVerb.LineTo, PathVerb.LineTo, PathVerb.LineTo, PathVerb.Close], p.Verbs);
        Assert.Equal([10.0, 20, 110, 20, 110, 120, 10, 120], p.Points);
    }

    [Fact]
    public void LocalAndGlobalSubroutines()
    {
        var p = Outline(2);
        Assert.Equal([0.0, 0, 100, 0, 100, 100], p.Points);
    }

    [Fact]
    public void EndlessRecursion_HitsTheLimit() =>
        Assert.Throws<PdfLimitException>(() => Font().WriteOutline(3, new PdfPath()));

    [Fact]
    public void Hintmask_SkipsTheMaskBytes()
    {
        // Three stems (two from hstemhm, one implicit before hintmask) need one mask byte.
        var p = Outline(4);
        Assert.Equal([0.0, 0, 10, 10], p.Points);
    }

    [Fact]
    public void CurveOperators()
    {
        var p = Outline(5);
        Assert.Equal([PathVerb.MoveTo, PathVerb.CubicTo, PathVerb.LineTo, PathVerb.Close], p.Verbs);
        Assert.Equal([0.0, 0, 10, 20, 40, 60, 90, 120, 100, 130], p.Points);
    }

    [Fact]
    public void Flex_TwoCurves()
    {
        var p = Outline(6);
        Assert.Equal([PathVerb.MoveTo, PathVerb.CubicTo, PathVerb.CubicTo, PathVerb.Close], p.Verbs);
        Assert.Equal(60, p.Points[^2], 9);
        Assert.Equal(0, p.Points[^1], 9);
    }

    [Fact]
    public void Flex1_LastPointReturnsOnTheShorterAxis()
    {
        // dx total 1+3+5+7+9 = 25, dy total 2+4+6+8+10 = 30: vertical wins, so x returns to the start
        // and y moves by the last operand.
        var p = Outline(7);
        Assert.Equal(0, p.Points[^2], 9);
        Assert.Equal(30 + 11, p.Points[^1], 9);
    }

    [Fact]
    public void Hflex1_EndsAtTheStartingHeight()
    {
        var p = Outline(8);
        Assert.Equal(10 + 30 + 50 + 60 + 70 + 90, p.Points[^2], 9);
        Assert.Equal(0, p.Points[^1], 9);
    }

    [Fact]
    public void Arithmetic()
    {
        var p = Outline(9);
        Assert.Equal([0.0, 0, 20, 0], p.Points);
    }

    [Fact]
    public void MissingEndchar_StillClosesThePath()
    {
        var p = Outline(10);
        Assert.Equal([PathVerb.MoveTo, PathVerb.LineTo, PathVerb.Close], p.Verbs);
    }

    [Fact]
    public void MovetoWithExtraOperands_TakesTheLastOnes()
    {
        // Broken on purpose: each moveto carries one operand too many after the width, as in some fonts in the
        // wild. FreeType and pdf.js move by the last operands, the ones the operator pops.
        var font = Font(
        [
            Cs(50, 3, 10, 20, "rmoveto", 10, 0, "rlineto",   // width 50, then 3 is extra: move to (10, 20)
               70, -142, 255, "rmoveto", 10, 0, "rlineto",   // 70 is extra: move by (-142, 255)
               5, 7, "hmoveto", 0, 10, "rlineto",            // 5 is extra: move right by 7
               6, 8, "vmoveto", 10, 0, "rlineto", "endchar"), // 6 is extra: move up by 8
        ]);
        Assert.Equal(650, font.GetAdvance(0)!.Value, 9);
        var p = Outline(0, font);
        Assert.Equal([10.0, 20, 20, 20, -122, 275, -112, 275, -105, 275, -105, 285, -105, 293, -95, 293], p.Points);
    }

    [Fact]
    public void BrokenGlyph_WritesNothing()
    {
        var p = Outline(11);
        Assert.True(p.IsEmpty);
        Assert.False(Font().WriteOutline(99, new PdfPath()));
    }

    [Fact]
    public void ExponentialSubroutines_HitTheOperatorLimit()
    {
        // Nine levels that each call the next one 20 times: 20^9 calls without the limit.
        var locals = new byte[9][];
        for (int level = 0; level < 8; level++)
        {
            var calls = new List<object>();
            for (int k = 0; k < 20; k++) { calls.Add(level + 1 - 107); calls.Add("callsubr"); }
            calls.Add("return");
            locals[level] = Cs([.. calls]);
        }
        locals[8] = Cs(1, 1, "rlineto", "return");
        var font = Font([Cs(0, 0, "rmoveto", -107, "callsubr", "endchar")], locals);
        Assert.Throws<PdfLimitException>(() => font.WriteOutline(0, new PdfPath()));
    }

    [Fact]
    public void Garbage_ThrowsFormatErrorOrOpens()
    {
        var rng = new Random(5);
        var good = Build(Glyphs, Locals, Globals);
        for (int i = 0; i < 300; i++)
        {
            var bad = (byte[])good.Clone();
            for (int k = 0; k < 6; k++) bad[rng.Next(bad.Length)] = (byte)rng.Next(256);
            try
            {
                var f = CffFont.Parse(bad, DecodeLimits.Default);
                for (int g = 0; g < f.NumGlyphs && g < 20; g++) { f.WriteOutline(g, new PdfPath()); f.GetAdvance(g); }
            }
            catch (PdfFormatException) { }
            catch (PdfLimitException) { }
        }
    }

    [Fact]
    public void Truncated_ThrowsFormatErrorOrOpens()
    {
        var good = Build(Glyphs, Locals, Globals);
        for (int n = 0; n < good.Length; n += 7)
        {
            try
            {
                var f = CffFont.Parse(good.AsMemory(0, n), DecodeLimits.Default);
                for (int g = 0; g < f.NumGlyphs; g++) f.WriteOutline(g, new PdfPath());
            }
            catch (PdfFormatException) { }
            catch (PdfLimitException) { }
        }
    }
}
