namespace MotorPdf.Tests;

/// <summary>
/// A tiling pattern's cell is a content stream of its own (8.7.3.1): a pending clip (W, W*) and the fill rule of the
/// path it fills stay outside it. The pending clip still applies after the fill, as with any other paint (8.5.4).
/// </summary>
public sealed class PatternPendingStateTests
{
    private const string Page = "/MediaBox [0 0 10 10] /Resources << /Pattern << /P 5 0 R >> /ExtGState << /H << /ca 0.99 >> >> >>";

    private static string Pattern(string cell) =>
        "<< /Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 " +
        $"/Resources << >> /Length {cell.Length} >>\nstream\n{cell}\nendstream";

    private static RenderedPage Render(string content, string cell) =>
        PdfDocument.Open(Pdf.Pages([Page], [content], Pattern(cell)).AsMemory()).RenderPage(0);

    private static void Is(string name, bool red, bool green, bool blue, byte[] p) =>
        Assert.True((p[0] > 240) == red && (p[1] > 240) == green && (p[2] > 240) == blue,
            $"expected {name}, got {string.Join(",", p[..3])}");

    [Theory]
    [InlineData("")]
    [InlineData("/H gs ")] // with transparency the page is painted another way
    public void A_pending_clip_set_with_a_pattern_fill_clips_what_comes_after(string state)
    {
        var page = Render($"q {state}/Pattern cs /P scn 2 2 6 6 re W f 0 0 1 rg 0 0 10 10 re f Q", "1 0 0 rg 0 0 10 10 re f");
        Is("white", true, true, true, PdfDocumentTests.Pixel(page, 1, 1));
        Is("blue", false, false, true, PdfDocumentTests.Pixel(page, 5, 5));
    }

    [Fact]
    public void A_pending_clip_does_not_clip_the_fills_inside_the_pattern_cell()
    {
        // Leaked into the cell, the clip would apply after its first fill, the red band, and hide the green one.
        var page = Render("/Pattern cs /P scn 1 1 8 8 re W f", "1 0 0 rg 0 5 10 5 re f 0 1 0 rg 0 0 10 5 re f");
        Is("red", true, false, false, PdfDocumentTests.Pixel(page, 5, 2));
        Is("green", false, true, false, PdfDocumentTests.Pixel(page, 5, 7));
    }

    [Fact]
    public void An_even_odd_fill_with_a_pattern_does_not_change_the_rule_inside_the_cell()
    {
        // The cell fills two nested squares with the nonzero rule, so the inner one is filled. Even-odd would empty it.
        var page = Render("/Pattern cs /P scn 0 0 10 10 re f*", "1 0 0 rg 0 0 10 10 re 3 3 4 4 re f");
        Is("red", true, false, false, PdfDocumentTests.Pixel(page, 5, 5));
        Is("red", true, false, false, PdfDocumentTests.Pixel(page, 1, 1));
    }
}
